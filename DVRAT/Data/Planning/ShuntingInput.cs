using System;
using System.Collections.Generic;
using System.Linq;
using DV.Utils;
using UnityEngine;

namespace DVRAT
{
    /// <summary>Plain-data copy of the player's train and active jobs for <see cref="ShuntingPlanner"/>. Main thread only.</summary>
    public class ShuntingInput
    {
        /// <summary>Gap between coupled cars, from CarSpawner.</summary>
        private const float CouplingGap = 0.3f;

        /// <summary>Car IDs on the planned side of the loco, from the loco outwards.</summary>
        public List<string> Consist = new List<string>();

        /// <summary>Cars on the tracks the plan uses, nearest to the coupling end first, cars of no job included.</summary>
        public Dictionary<string, List<string>> Waiting = new Dictionary<string, List<string>>();

        /// <summary>Job cars, cars of no job in the train, and cars of no job on the tracks in <see cref="Waiting"/>.</summary>
        public List<ShuntingPlanner.Car> Cars = new List<ShuntingPlanner.Car>();

        /// <summary>Tracks the cars can't reach in front of the loco.</summary>
        public HashSet<string> Closed = new HashSet<string>();

        /// <summary>Tracks of the plan open at both ends, where the train can push cars out past the far end.</summary>
        public HashSet<string> Through = new HashSet<string>();

        /// <summary><see cref="Waiting"/> for coupling on the loco's other side. Used only with <see cref="OtherClosed"/>.</summary>
        public Dictionary<string, List<string>> OtherWaiting = new Dictionary<string, List<string>>();

        /// <summary>
        /// The same for coupling on the other side of the loco, which works every track from its other end. Null when cars
        /// are coupled already, so the side is fixed.
        /// </summary>
        public HashSet<string> OtherClosed;

        /// <summary>Tells the player which side of the loco to couple on, for each side. Null without a loco.</summary>
        public string SideNote, OtherSideNote;

        /// <summary>Meters each track has for the planned cars, see <see cref="ShuntingPlanner.Solve"/>.</summary>
        public Dictionary<string, float> TrackSpace = new Dictionary<string, float>();

        /// <summary>Places of the plan and the train start. The worker adds the distances.</summary>
        public ShuntingPlanner.RouteCosts Routes = new ShuntingPlanner.RouteCosts();

        /// <summary>Null when the network could not be read.</summary>
        public TrackGraph Graph;

        /// <summary>Track indices in <see cref="Graph"/> of each place in <see cref="Routes"/>.</summary>
        public Dictionary<string, List<int>> PlaceTracks = new Dictionary<string, List<int>>();

        /// <summary>Jobs that end on their loading track. The player hands them in before their cars are parked.</summary>
        public HashSet<string> ParkedJobs = new HashSet<string>();

        /// <summary>Things the plan leaves out, shown above the steps.</summary>
        public List<string> Notes = new List<string>();

        public string Error;

        /// <param name="network">Null leaves out the distances between stations.</param>
        public static ShuntingInput FromGame(IEnumerable<JobInfo> activeJobs, TrainCar trainCar, TrackNetwork network)
        {
            var input = new ShuntingInput();
            var jobOf = new Dictionary<JobCar, string>();
            foreach (var job in activeJobs)
                foreach (var car in job.Cars)
                    jobOf[car] = job.JobId;
            var jobCars = jobOf.Keys.Where(c => c.Legs.Count > 0).ToList();
            if (jobCars.Count == 0)
            {
                input.Error = "The active jobs have nothing left to move.";
                return input;
            }

            // Track of each planned car, so its length counts as free space there.
            var carTrack = new Dictionary<string, string>();
            var train = trainCar?.trainset?.cars;
            int loco = train?.FindIndex(c => c != null && c.IsLoco) ?? -1;
            var jobIds = new HashSet<string>(jobCars.Select(c => c.Id));
            var trainIds = new HashSet<string>(train?.Where(c => c != null).Select(c => c.ID) ?? Enumerable.Empty<string>());
            // The way the consist points from the loco. Its cars enter each track at the end this way leads into.
            var coupling = Vector3.forward;
            if (train != null && loco >= 0)
            {
                // trainset.cars runs end to end. Plan the side with job cars.
                var front = train.Take(loco).Reverse().ToList();
                var back = train.Skip(loco + 1).ToList();
                bool frontHasJobs = front.Any(c => jobIds.Contains(c.ID)), backHasJobs = back.Any(c => jobIds.Contains(c.ID));
                var side = frontHasJobs && !backHasJobs ? front : back;
                var other = side == front ? back : front;
                if (frontHasJobs && backHasJobs)
                    input.Notes.Add("Job cars on both sides of the loco; only the rear side is planned.");

                input.Consist = side.Select(c => c.ID).ToList();
                var otherIds = new HashSet<string>(other.Select(c => c.ID));
                jobCars.RemoveAll(c => otherIds.Contains(c.Id));
                jobIds.ExceptWith(otherIds);

                foreach (var car in side.Where(c => !jobIds.Contains(c.ID)))
                    input.Cars.Add(new ShuntingPlanner.Car { Id = car.ID, Length = car.logicCar.length + CouplingGap });
                foreach (var car in side)
                    carTrack[car.ID] = TrackNames.CurrentTrack(car.logicCar)?.ID.FullDisplayID;

                var locoCar = train[loco];
                if (side.Count > 0)
                    coupling = side[0].transform.position - locoCar.transform.position;
                else
                {
                    coupling = locoCar.transform.forward;
                    input.OtherClosed = new HashSet<string>();
                    input.SideNote = "Couple the cars at the front of the loco.";
                    input.OtherSideNote = "Couple the cars at the rear of the loco.";
                }
            }
            else if (jobCars.Any(c => c.IsCoupled))
            {
                input.Error = "No locomotive in the train.";
                return input;
            }
            else
            {
                // Without a loco the sides are named by compass. The map's north is +z.
                input.OtherClosed = new HashSet<string>();
                input.SideNote = "Work every track from its south end.";
                input.OtherSideNote = "Work every track from its north end.";
            }

            var jobWaiting = new Dictionary<string, List<string>>();
            var parkable = new List<ParkTracks.JobCar>();
            var nextTracks = NextJobTracks();
            var chainEnds = activeJobs.GroupBy(j => j.JobId).ToDictionary(g => g.Key, g => g.First().DestinationStation);
            var suspended = Suspended(jobCars);
            foreach (var car in jobCars)
            {
                bool coupled = input.Consist.Contains(car.Id);
                // Persistent Jobs takes far cars out of the world, and their logic car loses its track.
                string track = car.Track ?? (suspended.TryGetValue(car.Id, out var away) ? SuspendedTrack(away) : null);
                if (!coupled && track == null)
                {
                    input.Notes.Add($"{car.Id} is moving or on another train and is left out.");
                    continue;
                }
                var planned = new ShuntingPlanner.Car
                {
                    Id = car.Id,
                    Targets = ShuntingPlanner.TargetsFromLegs(car.Legs),
                    Length = car.Length + CouplingGap,
                    Job = jobOf[car],
                };
                input.Cars.Add(planned);
                var warehouse = car.Legs.LastOrDefault(l => l.Kind != JobLegKind.Transport);
                nextTracks.TryGetValue(jobOf[car], out string nextTrack);
                string nextStation = nextTrack != null ? ShuntingPlanner.PlaceOf(nextTrack).station : chainEnds[jobOf[car]];
                // A chain that ends where the car is says nothing about the next job.
                if (nextStation == ShuntingPlanner.PlaceOf(track ?? warehouse?.ToTrack).station)
                    nextStation = null;
                parkable.Add(new ParkTracks.JobCar
                {
                    Job = jobOf[car], Loaded = warehouse?.Kind == JobLegKind.Load, Car = planned, NextStation = nextStation, NextTrack = nextTrack,
                });
                if (coupled) continue;

                carTrack[car.Id] = track;
                if (!jobWaiting.TryGetValue(track, out var list))
                    jobWaiting[track] = list = new List<string>();
                list.Add(car.Id);
            }

            input.Park(parkable, carTrack, jobWaiting.Keys);
            // Which track ends the cars can reach, by the network. Null without it, then the coupling direction decides.
            HashSet<int> entries = null, otherEntries = null;
            var locoTrack = train != null && loco >= 0 ? TrackNames.CurrentTrack(train[loco]) : null;
            if (network != null && locoTrack != null && network.TrackIndex.TryGetValue(locoTrack, out int startTrack))
            {
                var points = locoTrack.GetKinkedPointSet();
                var direction = TrackGeometry.ToVector3(points.points[points.points.Length - 1].position) - TrackGeometry.ToVector3(points.points[0].position);
                int start = TrackGraph.Node(startTrack, Vector3.Dot(direction, coupling) >= 0f);
                var (areaOf, areas) = input.StationAreas(network, jobWaiting.Keys);
                entries = network.Graph.CarsFirstEntries(start, areaOf, areas);
                if (input.OtherClosed != null)
                    otherEntries = network.Graph.CarsFirstEntries(start ^ 1, areaOf, areas);
            }
            input.ReadTrackOrder(jobWaiting, carTrack, trainIds, coupling, suspended.Values, network, entries, otherEntries);
            input.AddTrackSpace(carTrack);
            input.AddPlaces(network, trainCar);
            return input;
        }

        /// <summary>
        /// Numbers the stations of the plan and gives each graph track the one whose job range holds its middle, or -1.
        /// Farther out a station drops its jobs and, without Persistent Jobs, their cars, so the train turns only within
        /// it while working there. Null when no station is known.
        /// </summary>
        private (Func<int, int>, int) StationAreas(TrackNetwork network, IEnumerable<string> pickups)
        {
            var stations = new HashSet<string>(pickups.Concat(Cars.SelectMany(c => c.Targets.Select(t => t.Track)))
                .Select(t => ShuntingPlanner.PlaceOf(t).station));
            var ranges = StationController.allStations
                .Where(s => s != null && s.stationInfo != null && stations.Contains(s.stationInfo.YardID))
                .Select(s => s.GetComponent<StationJobGenerationRange>())
                .Where(r => r != null && r.stationCenterAnchor != null)
                .Select(r => (center: r.stationCenterAnchor.position, sqr: r.destroyGeneratedJobsSqrDistanceAnyJobTaken))
                .ToList();
            if (ranges.Count == 0) return (null, 0);

            var areaOf = new Dictionary<int, int>();
            return (track =>
            {
                if (areaOf.TryGetValue(track, out int known)) return known;
                var rail = network.Tracks[track];
                var points = rail != null ? rail.GetKinkedPointSet() : null;
                if (points == null) return areaOf[track] = -1;
                // Point positions leave out the origin shift that the anchor's position has.
                var middle = TrackGeometry.ToVector3(points.points[points.points.Length / 2].position) + DV.OriginShift.OriginShift.currentMove;
                int area = -1;
                float nearest = float.PositiveInfinity;
                for (int i = 0; i < ranges.Count; i++)
                {
                    float sqr = (middle - ranges[i].center).sqrMagnitude;
                    if (sqr <= ranges[i].sqr && sqr < nearest)
                        (area, nearest) = (i, sqr);
                }
                return areaOf[track] = area;
            }, ranges.Count);
        }

        /// <summary>Cars Persistent Jobs suspended at the stations the jobs' cars come from or go to, by car ID.</summary>
        private static Dictionary<string, SuspendedCars.Car> Suspended(IEnumerable<JobCar> jobCars)
        {
            var cars = new Dictionary<string, SuspendedCars.Car>();
            if (!SuspendedCars.Active) return cars;
            var stations = jobCars.SelectMany(c => c.Legs.SelectMany(l => new[] { l.FromTrack, l.ToTrack }))
                .Where(t => t != null).Select(t => ShuntingPlanner.PlaceOf(t).station).Where(s => s != "").Distinct();
            foreach (string station in stations)
                foreach (var car in SuspendedCars.AtStation(station))
                    if (car.Id != null)
                        cars[car.Id] = car;
            return cars;
        }

        /// <summary>The track a suspended car stands on; with its bogies on two, the one with a station ID.</summary>
        private static string SuspendedTrack(SuspendedCars.Car car)
        {
            var first = car.Track1?.LogicTrack()?.ID;
            var second = car.Track2?.LogicTrack()?.ID;
            var track = first != null && !first.IsGeneric() ? first : second != null && !second.IsGeneric() ? second : first ?? second;
            return track?.FullDisplayID;
        }

        /// <summary>Destination track of the transport job the game creates when each job is done, by job ID.</summary>
        private static Dictionary<string, string> NextJobTracks()
        {
            var tracks = new Dictionary<string, string>();
            foreach (var definition in UnityEngine.Object.FindObjectsOfType<StaticJobDefinition>())
            {
                string id = definition != null ? definition.job?.ID : null;
                var next = definition?.JobsToGenerateWhenThisJobCompleted?.OfType<StaticTransportJobDefinition>().FirstOrDefault();
                string track = next?.destinationTrack?.ID.FullDisplayID;
                if (id != null && track != null)
                    tracks[id] = track;
            }
            return tracks;
        }

        /// <summary>Gives cars that end on their loading track a track to park on, see <see cref="ParkTracks"/>.</summary>
        private void Park(List<ParkTracks.JobCar> cars, Dictionary<string, string> carTrack, ICollection<string> pickups)
        {
            var stations = new HashSet<string>(cars
                .Where(c => c.Car.Targets.Count > 0 && ParkTracks.KindOf(c.Car.Targets[c.Car.Targets.Count - 1].Track) == "L")
                .Select(c => ShuntingPlanner.PlaceOf(c.Car.Targets[c.Car.Targets.Count - 1].Track).station));
            if (stations.Count == 0) return;
            var free = FreeSpace(carTrack, name => stations.Contains(ShuntingPlanner.PlaceOf(name).station));
            Notes.AddRange(ParkTracks.Assign(cars, free, pickups, ParkedJobs));
        }

        /// <summary>
        /// Fills <see cref="Waiting"/> with every car on the tracks the plan uses, in order from the coupling end, and
        /// adds the cars of no job among them. Cars Persistent Jobs suspended are placed by their saved bogies. Job cars
        /// found neither way go last because their place is unknown.
        /// </summary>
        /// <param name="coupling">The way the consist points from the loco. Decides the coupling end when the network can't.</param>
        /// <param name="entries">Track nodes the cars reach in front, see <see cref="TrackGraph.CarsFirstEntries"/>. Null without the network.</param>
        /// <param name="otherEntries">The same for the loco's other side, when both are planned.</param>
        private void ReadTrackOrder(Dictionary<string, List<string>> jobWaiting, Dictionary<string, string> carTrack,
            HashSet<string> trainIds, Vector3 coupling, IEnumerable<SuspendedCars.Car> suspended, TrackNetwork network,
            HashSet<int> entries, HashSet<int> otherEntries)
        {
            var used = new HashSet<string>(jobWaiting.Keys.Concat(Cars.SelectMany(c => c.Targets.Select(t => t.Track))));
            var rails = new Dictionary<RailTrack, string>();
            foreach (var railTrack in SingletonBehaviour<RailTrackRegistryBase>.Instance.AllTracks)
            {
                string name = railTrack != null ? railTrack.LogicTrack()?.ID.FullDisplayID : null;
                // A station track is one rail. Should one have more, the first is read.
                if (name != null && used.Contains(name) && !rails.ContainsValue(name))
                    rails[railTrack] = name;
            }

            var spans = rails.Keys.ToDictionary(r => r, r => new List<(string id, float length, float span)>());
            foreach (var car in SingletonBehaviour<CarSpawner>.Instance.AllCars)
            {
                if (car == null || car.Bogies == null || trainIds.Contains(car.ID)) continue;
                foreach (var bogies in car.Bogies.Where(b => b != null && b.track != null && b.traveller != null && !b.HasDerailed)
                    .GroupBy(b => b.track))
                {
                    if (spans.TryGetValue(bogies.Key, out var list))
                        list.Add((car.ID, car.logicCar.length, (float)bogies.Average(b => b.traveller.Span)));
                }
            }
            foreach (var car in suspended)
            {
                if (car.Track1 == car.Track2 && car.Track1 != null && spans.TryGetValue(car.Track1, out var both))
                {
                    both.Add((car.Id, car.Length, (car.Span1 + car.Span2) / 2f));
                    continue;
                }
                if (car.Track1 != null && spans.TryGetValue(car.Track1, out var first))
                    first.Add((car.Id, car.Length, car.Span1));
                if (car.Track2 != null && spans.TryGetValue(car.Track2, out var second))
                    second.Add((car.Id, car.Length, car.Span2));
            }

            var planned = new HashSet<string>(Cars.Select(c => c.Id));
            foreach (var pair in rails)
            {
                var (rail, name) = (pair.Key, pair.Value);

                // From the in end, as spans count.
                var order = new List<string>();
                foreach (var (id, length, _) in spans[rail].OrderBy(s => s.span))
                {
                    if (order.Contains(id)) continue;
                    if (planned.Contains(id))
                    {
                        // A job car across two tracks counts where its job data puts it.
                        if (carTrack.TryGetValue(id, out string own) && own == name)
                            order.Add(id);
                        continue;
                    }
                    order.Add(id);
                    planned.Add(id);
                    carTrack[id] = name;
                    Cars.Add(new ShuntingPlanner.Car { Id = id, Length = length + CouplingGap });
                }
                if (rail.inIsConnected && rail.outIsConnected)
                    Through.Add(name);

                // Job cars without a known place go last, seen from either end.
                var unknown = jobWaiting.TryGetValue(name, out var jobs) ? jobs.Where(id => !order.Contains(id)).ToList() : new List<string>();

                int index = -1;
                bool graph = network != null && entries != null && network.TrackIndex.TryGetValue(rail, out index);
                var (atIn, closed) = graph ? CouplingEnd(entries, index, order) : DirectionEnd(rail, coupling, true);
                Add(Waiting, Closed, atIn, closed);
                if (OtherClosed != null)
                {
                    var (otherIn, otherShut) = graph && otherEntries != null ? CouplingEnd(otherEntries, index, order)
                        : DirectionEnd(rail, coupling, false);
                    Add(OtherWaiting, OtherClosed, otherIn, otherShut);
                }

                void Add(Dictionary<string, List<string>> waiting, HashSet<string> closedTracks, bool inEnd, bool shut)
                {
                    var list = (inEnd ? order : Enumerable.Reverse(order)).Concat(unknown).ToList();
                    if (list.Count > 0)
                        waiting[name] = list;
                    if (shut)
                        closedTracks.Add(name);
                }
            }

            foreach (var pair in jobWaiting)
            {
                if (!Waiting.ContainsKey(pair.Key))
                    Waiting[pair.Key] = pair.Value;
                if (OtherClosed != null && !OtherWaiting.ContainsKey(pair.Key))
                    OtherWaiting[pair.Key] = pair.Value;
            }

            (bool, bool) CouplingEnd(HashSet<int> reach, int track, List<string> fromIn)
            {
                bool viaIn = reach.Contains(TrackGraph.Node(track, true)), viaOut = reach.Contains(TrackGraph.Node(track, false));
                if (viaIn && viaOut)
                    // Either end works: take the one with fewer cars of no job in front of the first job car.
                    return (InFront(fromIn) <= InFront(Enumerable.Reverse(fromIn)), false);
                return (viaIn || !viaOut, !viaIn && !viaOut);
            }

            int InFront(IEnumerable<string> ids) => ids.TakeWhile(id => Cars.First(c => c.Id == id).Targets.Count == 0).Count();

            (bool, bool) DirectionEnd(RailTrack track, Vector3 way, bool thisSide)
            {
                var line = track.GetKinkedPointSet();
                var along = TrackGeometry.ToVector3(line.points[line.points.Length - 1].position) - TrackGeometry.ToVector3(line.points[0].position);
                bool fromIn = (Vector3.Dot(along, way) >= 0f) == thisSide;
                return (fromIn, !(fromIn ? track.inIsConnected : track.outIsConnected));
            }
        }

        /// <summary>Maps each track the plan uses, and the train, to a place. A station is one place, a rural stop or other lone track is its own.</summary>
        private void AddPlaces(TrackNetwork network, TrainCar trainCar)
        {
            if (network == null) return;
            Graph = network.Graph;
            var byName = new Dictionary<string, int>();
            for (int i = 0; i < Graph.Tracks.Count; i++)
                if (Graph.Tracks[i].Name != null && !byName.ContainsKey(Graph.Tracks[i].Name))
                    byName[Graph.Tracks[i].Name] = i;
            var rural = new Dictionary<string, int>();
            foreach (var stop in RuralStations.All())
                if (stop.Track != null && network.TrackIndex.TryGetValue(stop.Track, out int index))
                    rural[stop.Id] = index;

            string PlaceFor(string track)
            {
                if (rural.TryGetValue(track, out int stop))
                    return Own(track, stop);
                // A Passenger Jobs stop inside a game station has that station's ID.
                if (network.StationTracks.TryGetValue(track, out var whole))
                {
                    Routes.Places[track] = track;
                    PlaceTracks[track] = whole;
                    return track;
                }
                string station = ShuntingPlanner.PlaceOf(track).station;
                if (network.StationTracks.TryGetValue(station, out var tracks))
                {
                    PlaceTracks[station] = tracks;
                    return station;
                }
                return byName.TryGetValue(track, out int index) ? Own(track, index) : null;
            }
            string Own(string track, int index)
            {
                Routes.Places[track] = track;
                PlaceTracks[track] = new List<int> { index };
                return track;
            }

            foreach (string track in Waiting.Keys.Concat(Cars.SelectMany(c => c.Targets.Select(t => t.Track))).Distinct().ToList())
                PlaceFor(track);
            var here = trainCar != null ? TrackNames.CurrentTrack(trainCar) : null;
            if (here != null && network.TrackIndex.TryGetValue(here, out int start))
                Routes.Start = PlaceFor(Graph.Tracks[start].Name);
        }

        /// <summary>Free length of each used track. Cars on it can be pushed together, so only the clear ends are lost.</summary>
        private void AddTrackSpace(Dictionary<string, string> carTrack)
        {
            var used = new HashSet<string>(Waiting.Keys);
            foreach (var car in Cars)
                foreach (var target in car.Targets)
                    used.Add(target.Track);
            TrackSpace = FreeSpace(carTrack, used.Contains);
        }

        // From the game's CarSpawner: cars stay this far from a junction at a track end, or from a buffer stop.
        private const float JunctionClearance = 15f, BufferClearance = 2.5f;

        private static float Clearance(bool connected) => connected ? JunctionClearance : BufferClearance;

        /// <summary>Free length of each track, short of the ends' clearances. Planned cars count as free because the plan moves them.</summary>
        private Dictionary<string, float> FreeSpace(Dictionary<string, string> carTrack, Func<string, bool> wanted)
        {
            var free = new Dictionary<string, float>();
            var lengths = Cars.ToDictionary(c => c.Id, c => c.Length);
            foreach (var railTrack in SingletonBehaviour<RailTrackRegistryBase>.Instance.AllTracks)
            {
                var track = railTrack != null ? railTrack.LogicTrack() : null;
                string name = track?.ID.FullDisplayID;
                if (name == null || !wanted(name) || free.ContainsKey(name)) continue;

                float planned = carTrack.Where(p => p.Value == name).Sum(p => lengths.TryGetValue(p.Key, out float l) ? l : 0f);
                float ends = Clearance(railTrack.inIsConnected) + Clearance(railTrack.outIsConnected);
                free[name] = (float)track.length - track.OccupiedLength + planned - ends;
            }
            return free;
        }

        /// <summary>One log line that reproduces the plan in a test.</summary>
        public string Describe()
        {
            string cars = string.Join("; ", Cars.Select(c =>
                $"{(c.Job != null ? $"{c.Id}@{c.Job}" : c.Id)} {c.Length:F1}m [{string.Join(" ", c.Targets.Select(t => t.Group != null ? $"{t.Kind}:{t.Track}:{t.Group}" : $"{t.Kind}:{t.Track}"))}]"));
            string waiting = string.Join("; ", Waiting.Select(w => $"{w.Key}: {string.Join(" ", w.Value)}"));
            string space = string.Join("; ", TrackSpace.Select(t => $"{t.Key} {t.Value:F0}m"));
            string places = string.Join("; ", Routes.Places.Keys);
            string other = OtherClosed != null
                ? $" otherclosed [{string.Join(" ", OtherClosed)}] otherwaiting [{string.Join("; ", OtherWaiting.Select(w => $"{w.Key}: {string.Join(" ", w.Value)}"))}]"
                : "";
            return $"consist [{string.Join(" ", Consist)}] waiting [{waiting}] cars [{cars}] space [{space}] " +
                $"closed [{string.Join(" ", Closed)}]{other} through [{string.Join(" ", Through)}] start [{Routes.Start}] own places [{places}]";
        }
    }
}
