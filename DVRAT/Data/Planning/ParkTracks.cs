using System.Collections.Generic;
using System.Linq;

namespace DVRAT
{
    /// <summary>
    /// Persistent Jobs can end a job on the loading track it is served at. No job takes the cars away from there,
    /// so the plan parks them on another track of the station. No Unity types.
    /// </summary>
    public static class ParkTracks
    {
        private static readonly string[] AfterLoading = { "O", "S", "I" };
        private static readonly string[] AfterUnloading = { "S", "O", "I" };

        public class JobCar
        {
            public string Job;

            /// <summary>The car's last warehouse task loads it. False when it unloads it.</summary>
            public bool Loaded;

            public ShuntingPlanner.Car Car;

            /// <summary>Where the job that follows takes the car, e.g. "SM" and "SM-B3I". Null when unknown.</summary>
            public string NextStation, NextTrack;
        }

        private class Group
        {
            public string Job, From, NextStation, NextTrack;
            public bool Loaded;
            public List<JobCar> Cars;
            public float Needed;
        }

        /// <summary>Kind letters at the end of a track ID: "L" for "MF-C1L", "O" for "HB-E10O".</summary>
        public static string KindOf(string track)
        {
            if (track == null) return "";
            int start = track.Length;
            while (start > 0 && char.IsLetter(track[start - 1])) start--;
            return start > 0 && char.IsDigit(track[start - 1]) ? track.Substring(start) : "";
        }

        /// <summary>
        /// Moves the last delivery of cars that end on their loading track to a track with room. Each job's cars stay
        /// together, jobs whose next job goes to the same track share a track where they fit, then jobs going to the same
        /// station, and cars for different stations get tracks of their own where possible. Returns <see cref="ParkedNote"/>
        /// once when any cars are parked, plus a note per job without room.
        /// </summary>
        /// <param name="free">Meters free per track of the station, including tracks the plan doesn't use.</param>
        /// <param name="pickups">Tracks where planned cars wait. Cars parked there early would block them.</param>
        /// <param name="parkedJobs">Receives the jobs whose cars get parked.</param>
        public static List<string> Assign(IEnumerable<JobCar> cars, IReadOnlyDictionary<string, float> free, ICollection<string> pickups = null,
            ICollection<string> parkedJobs = null)
        {
            pickups = pickups ?? new string[0];
            var notes = new List<string>();
            var room = free.ToDictionary(p => p.Key, p => p.Value);
            var parked = new List<JobCar>();
            foreach (var car in cars)
            {
                var targets = car.Car.Targets;
                var last = targets.Count > 0 ? targets[targets.Count - 1] : default;
                if (EndsOnLoadingTrack(targets))
                    parked.Add(car);
                else if (last.Kind == ShuntingPlanner.TargetKind.Deliver && last.Track != null && room.ContainsKey(last.Track))
                    room[last.Track] -= car.Car.Length;
            }

            var jobs = parked.GroupBy(c => (c.Job, track: c.Car.Targets[c.Car.Targets.Count - 1].Track))
                .Select(g => new Group
                {
                    Job = g.Key.Job,
                    From = g.Key.track,
                    Loaded = g.First().Loaded,
                    NextStation = g.First().NextStation,
                    NextTrack = g.First().NextTrack,
                    Cars = g.ToList(),
                    Needed = g.Sum(c => c.Car.Length),
                })
                .ToList();
            // Jobs for one next track park as one, else each job alone. Stations with the most cars choose first.
            var stationSize = jobs.GroupBy(g => g.NextStation ?? "").ToDictionary(g => g.Key, g => g.Sum(j => j.Needed));
            var units = jobs.GroupBy(g => (g.From, next: g.NextTrack ?? g.NextStation ?? "job " + g.Job))
                .OrderByDescending(u => stationSize[u.First().NextStation ?? ""])
                .ThenBy(u => u.First().NextStation)
                .ThenByDescending(u => u.Sum(g => g.Needed));
            // Next stations of the cars parked on each track so far.
            var stations = new Dictionary<string, HashSet<string>>();

            foreach (var unit in units)
            {
                if (Park(unit.ToList())) continue;
                foreach (var job in unit.OrderByDescending(g => g.Needed))
                    if (!Park(new List<Group> { job }))
                        notes.Add($"{job.Job} ends on {job.From}, and no output, storage or input track has room to park its cars.");
            }
            return notes;

            bool Park(List<Group> groups)
            {
                var first = groups[0];
                float needed = groups.Sum(g => g.Needed);
                string park = Choose(first.From, needed, first.Loaded, room, pickups, first.NextStation, stations);
                if (park == null) return false;
                room[park] -= needed;
                if (!stations.TryGetValue(park, out var here))
                    stations[park] = here = new HashSet<string>();
                if (first.NextStation != null)
                    here.Add(first.NextStation);
                foreach (var group in groups)
                {
                    foreach (var car in group.Cars)
                        car.Car.Targets[car.Car.Targets.Count - 1] = new ShuntingPlanner.Target(ShuntingPlanner.TargetKind.Deliver, park);
                    if (parkedJobs != null && !parkedJobs.Contains(group.Job))
                        parkedJobs.Add(group.Job);
                }
                if (!notes.Contains(ParkedNote))
                    notes.Insert(0, ParkedNote);
                return true;
            }
        }

        public const string ParkedNote = "Jobs end on a loading track. They will be parked elsewhere.";

        private static bool EndsOnLoadingTrack(List<ShuntingPlanner.Target> targets)
        {
            if (targets.Count < 2) return false;
            var last = targets[targets.Count - 1];
            var served = targets[targets.Count - 2];
            return last.Kind == ShuntingPlanner.TargetKind.Deliver && served.Kind == ShuntingPlanner.TargetKind.Serve
                && served.Track == last.Track && KindOf(last.Track) == "L";
        }

        /// <summary>
        /// Best track of the station: one already holding cars for <paramref name="next"/>, then one holding none for
        /// other stations, then by kind, then one without waiting cars, then in the same yard, then with the most room.
        /// Null when none fits.
        /// </summary>
        /// <param name="parked">Next stations of the cars parked on each track so far.</param>
        private static string Choose(string from, float needed, bool loaded, Dictionary<string, float> room, ICollection<string> pickups,
            string next, Dictionary<string, HashSet<string>> parked)
        {
            var order = loaded ? AfterLoading : AfterUnloading;
            var (station, yard) = ShuntingPlanner.PlaceOf(from);
            int Mix(string track)
            {
                if (!parked.TryGetValue(track, out var here) || here.Count == 0) return 1;
                return next != null && here.Contains(next) && here.Count == 1 ? 0 : 2;
            }
            return room
                .Where(p => p.Value >= needed && System.Array.IndexOf(order, KindOf(p.Key)) >= 0
                    && ShuntingPlanner.PlaceOf(p.Key).station == station)
                .OrderBy(p => Mix(p.Key))
                .ThenBy(p => System.Array.IndexOf(order, KindOf(p.Key)))
                .ThenBy(p => pickups.Contains(p.Key) ? 1 : 0)
                .ThenBy(p => ShuntingPlanner.PlaceOf(p.Key).yard == yard ? 0 : 1)
                .ThenByDescending(p => p.Value)
                .ThenBy(p => p.Key)
                .Select(p => p.Key)
                .FirstOrDefault();
        }
    }
}
