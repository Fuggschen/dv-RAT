using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DVRAT
{
    /// <summary>
    /// Finds the shunting moves that complete the active jobs, fewest moves first. No Unity types.
    /// <para>
    /// The consist is the cars on one side of the loco, from the loco outwards. Each track is worked from one end, its
    /// coupling end. A move pushes the last k cars onto a track, pulls the first k cars off a track, or serves (load,
    /// unload, board or alight).
    /// </para>
    /// <para>
    /// Cars of no job that stand on a track block the cars behind them. When moved, they go back to that track.
    /// </para>
    /// <para>
    /// A move costs <see cref="MoveCost"/>, plus <see cref="HaulCostPerMeter"/> per meter of train driven to it, plus
    /// <see cref="YardChangeCost"/> in another yard, or a trip in another station: <see cref="StationChangeCost"/> plus
    /// <see cref="CostPerMeter"/> per meter when <see cref="RouteCosts"/> knows it.
    /// Yard and station come from track IDs like "HB-C3L" (station HB, yard C) or from <see cref="RouteCosts.Places"/>.
    /// Cars of no active job must be back in the train at the end. Within a station, tracks count as reachable in any order.
    /// Ties go to the plan that hauls the fewest cars.
    /// </para>
    /// </summary>
    public static class ShuntingPlanner
    {
        public const int MoveCost = 100;

        /// <summary>
        /// A 15 m car costs about 2 per move it rides along, so an extra move pays off once it saves about 50 such rides,
        /// e.g. putting finished cars away before fetching more.
        /// </summary>
        public const float HaulCostPerMeter = 0.15f;

        /// <summary>
        /// Hauling weighs this many times more for a car done at its warehouse, which only waits to be put away. Driving
        /// loaded cars back and forth is pointless, so they are put away before more cars are fetched.
        /// </summary>
        public const int DoneHaulFactor = 2;

        /// <summary>Extra cost of a move in another yard of the same station. A tenth of a move.</summary>
        public const int YardChangeCost = 10;

        /// <summary>Extra cost of a move in another station. Outweighs up to 100 moves.</summary>
        public const int StationChangeCost = 10000;

        /// <summary>Extra cost per meter of a trip between stations.</summary>
        public const float CostPerMeter = 1f;

        public class RouteCosts
        {
            /// <summary>Place of tracks whose ID names no station, e.g. the rural stops of Passenger Jobs.</summary>
            public Dictionary<string, string> Places = new Dictionary<string, string>();

            /// <summary>Meters by rail between two places, either way round. Missing pairs cost a trip without distance.</summary>
            public Dictionary<(string, string), float> Meters = new Dictionary<(string, string), float>();

            /// <summary>Place the train is at. When null, the first move is free wherever it is.</summary>
            public string Start;

            public float Distance(string from, string to) =>
                Meters.TryGetValue((from, to), out float m) || Meters.TryGetValue((to, from), out m) ? m : 0f;

            public (string station, string yard) PlaceOfTrack(string track) =>
                track != null && Places.TryGetValue(track, out string place) ? (place, place) : PlaceOf(track);
        }

        public enum TargetKind
        {
            /// <summary>Uncoupled on the track.</summary>
            Deliver,
            /// <summary>On the warehouse track, coupled or not.</summary>
            Serve,
            /// <summary>At a passenger stop, coupled to the train.</summary>
            Board,
            /// <summary>Uncoupled at the last stop of its passenger job.</summary>
            Leave,
        }

        public readonly struct Target
        {
            public Target(TargetKind kind, string track, string group = null)
            {
                Kind = kind;
                Track = track;
                Group = group;
            }

            public TargetKind Kind { get; }
            public string Track { get; }

            /// <summary>Serves with the same group happen in one go, with all their cars on the track. Null serves the car alone.</summary>
            public string Group { get; }
        }

        public class Car
        {
            public string Id;

            /// <summary>Remaining targets in order. Empty for cars of no active job.</summary>
            public List<Target> Targets = new List<Target>();

            /// <summary>Length in meters including the gap to the next car; 0 when unknown.</summary>
            public float Length;

            /// <summary>Cars of one job are planned in the same batch. Null plans a car with targets on its own.</summary>
            public string Job;
        }

        public enum MoveKind { Drop, PickUp, Serve }

        public class Move
        {
            public MoveKind Kind;
            public string Track;

            /// <summary>A serve or drop at a Passenger Jobs stop. A rural stop is a stretch of a main line track, not a track of its own.</summary>
            public bool Passengers;

            /// <summary>Car IDs the move handles, from the loco side outwards.</summary>
            public List<string> Cars = new List<string>();

            /// <summary>A serve on a through track with the end of the train pushed out past its far end.</summary>
            public bool PushThrough;
        }

        public class Plan
        {
            public List<Move> Moves = new List<Move>();

            /// <summary>True when the search finished, so no plan with fewer moves exists.</summary>
            public bool ProvenOptimal;

            /// <summary>Set when no plan exists.</summary>
            public string Error;

            /// <summary>Things that stop the plan from working as shown, e.g. a destination track too full.</summary>
            public List<string> Warnings = new List<string>();

            /// <summary>Move costs plus trips, for comparing plans.</summary>
            public int Cost;

            /// <summary>Set by <see cref="SolveEitherSide"/> when the plan works every track from its other end.</summary>
            public bool OtherSide;
        }

        /// <param name="waiting">
        /// Cars standing on tracks, by track, nearest to the coupling end first. Cars of no job block the cars behind them.
        /// </param>
        /// <param name="maxNodes">Search states to store before falling back to the greedy plan.</param>
        /// <param name="progress">Receives 0 to 1 while searching, from the worker thread.</param>
        /// <param name="trackSpace">Meters per track the cars in the plan may use. Missing tracks have no limit.</param>
        /// <param name="closed">Tracks whose coupling end has no way in.</param>
        /// <param name="bound">Cost of a plan known already. When the search proves none cheaper, the result is an error.</param>
        /// <param name="through">Tracks open at both ends, where a serve may push cars out past the far end.</param>
        public static Plan Solve(IReadOnlyList<string> consist, IReadOnlyDictionary<string, List<string>> waiting,
            IReadOnlyList<Car> cars, int maxNodes, Action<float> progress, CancellationToken cancel,
            IReadOnlyDictionary<string, float> trackSpace = null, RouteCosts routes = null, ICollection<string> closed = null,
            int bound = int.MaxValue, ICollection<string> through = null)
        {
            routes = routes ?? new RouteCosts();
            var problem = new Problem(consist, waiting, cars, trackSpace, routes, closed, through);
            if (problem.Error != null) return new Plan { Error = problem.Error };

            // The quick plan caps the search: states that already cost more are never stored. Equal ones stay, so ties
            // still go to the plan that hauls fewer cars. When the greedy plan gets stuck, the batched plan caps it instead.
            var known = problem.Greedy();
            bool batchedDone = false;
            if (known == null)
            {
                known = Batched(new Yard(consist, waiting), cars, maxNodes, null, cancel, trackSpace, routes, closed, through, out _);
                batchedDone = true;
            }
            int knownCost = known != null ? problem.Cost(known) : int.MaxValue;
            int cap = Math.Min(bound, knownCost == int.MaxValue ? int.MaxValue : knownCost + 1);
            var best = problem.Search(maxNodes, f => progress?.Invoke(f / 2), cancel, cap, out bool bounded);
            if (best != null)
                return new Plan { Moves = best, ProvenOptimal = true, Warnings = problem.Warnings, Cost = problem.Cost(best) };
            if (bounded)
                return knownCost < bound
                    ? new Plan { Moves = known, ProvenOptimal = true, Warnings = problem.Warnings, Cost = knownCost }
                    : new Plan { Error = "No plan cheaper than the known one." };

            if (!batchedDone)
            {
                var batched = Batched(new Yard(consist, waiting), cars, maxNodes, f => progress?.Invoke(0.5f + f / 2), cancel,
                    trackSpace, routes, closed, through, out _);
                if (batched != null && problem.Cost(batched) <= knownCost)
                    known = batched;
            }
            return known != null
                ? new Plan { Moves = known, Warnings = problem.Warnings, Cost = problem.Cost(known) }
                : new Plan { Error = "No plan found within the search limit.", Warnings = problem.Warnings };
        }

        /// <summary>
        /// Plans both ways to couple a train that has no cars yet, and keeps the cheaper plan. Seen from the other side,
        /// every track is worked from its other end. With <paramref name="otherClosed"/> null, plans the given side only.
        /// The second side's search stops once it can't beat the first side's plan.
        /// </summary>
        /// <param name="otherWaiting">The cars on the tracks as seen from the other side. Null takes every track from its other end.</param>
        /// <param name="through">Tracks open at both ends, where a serve may push cars out past the far end.</param>
        public static Plan SolveEitherSide(IReadOnlyList<string> consist, IReadOnlyDictionary<string, List<string>> waiting,
            IReadOnlyList<Car> cars, int maxNodes, Action<float> progress, CancellationToken cancel,
            IReadOnlyDictionary<string, float> trackSpace, RouteCosts routes, ICollection<string> closed, ICollection<string> otherClosed,
            IReadOnlyDictionary<string, List<string>> otherWaiting = null, ICollection<string> through = null)
        {
            // Behind a loop both sides can see every track alike, and then one plan does for both.
            bool same = otherClosed != null && otherWaiting != null && closed != null && otherClosed.Count == closed.Count
                && otherClosed.All(closed.Contains) && otherWaiting.Count == waiting.Count
                && otherWaiting.All(p => waiting.TryGetValue(p.Key, out var list) && list.SequenceEqual(p.Value));
            if (otherClosed == null || same)
                return Solve(consist, waiting, cars, maxNodes, progress, cancel, trackSpace, routes, closed, through: through);

            var first = Solve(consist, waiting, cars, maxNodes, f => progress?.Invoke(f / 2), cancel, trackSpace, routes, closed,
                through: through);
            var reversed = otherWaiting ?? waiting.ToDictionary(p => p.Key, p => Enumerable.Reverse(p.Value).ToList());
            var second = Solve(consist, reversed, cars, maxNodes, f => progress?.Invoke(0.5f + f / 2), cancel, trackSpace,
                routes, otherClosed, first.Error == null ? first.Cost : int.MaxValue, through);
            second.OtherSide = true;
            if (first.Error != null) return second.Error != null ? first : second;
            return second.Error == null && second.Cost < first.Cost ? second : first;
        }

        /// <summary>Where the planned cars stand between batches.</summary>
        private class Yard
        {
            public List<string> Consist;
            public Dictionary<string, List<string>> Tracks;

            /// <summary>Track of the last move, null at the start.</summary>
            public string Location;

            public Yard(IEnumerable<string> consist, IReadOnlyDictionary<string, List<string>> tracks)
            {
                Consist = consist.ToList();
                Tracks = tracks.ToDictionary(p => p.Key, p => p.Value.ToList());
            }

            public Yard After(IEnumerable<Move> moves)
            {
                var next = new Yard(Consist, Tracks) { Location = Location };
                foreach (var move in moves)
                {
                    if (!next.Tracks.TryGetValue(move.Track, out var track))
                        next.Tracks[move.Track] = track = new List<string>();
                    if (move.Kind == MoveKind.PickUp)
                    {
                        track.RemoveRange(0, move.Cars.Count);
                        next.Consist.AddRange(move.Cars);
                    }
                    else if (move.Kind == MoveKind.Drop)
                    {
                        next.Consist.RemoveRange(next.Consist.Count - move.Cars.Count, move.Cars.Count);
                        track.InsertRange(0, move.Cars);
                    }
                    next.Location = move.Track;
                }
                return next;
            }
        }

        /// <summary>
        /// Fallback for searches too big to finish. Every job starts as its own batch, each small enough to solve. Two
        /// batches merge when planning them together saves the most moves, until no merge saves any. The batches then
        /// run one after another. Null with fewer than two jobs or when a batch has no plan.
        /// </summary>
        private static List<Move> Batched(Yard start, IReadOnlyList<Car> cars, int maxNodes, Action<float> progress,
            CancellationToken cancel, IReadOnlyDictionary<string, float> trackSpace, RouteCosts routes, ICollection<string> closed,
            ICollection<string> through, out int total)
        {
            total = 0;
            var jobs = cars.Where(c => c.Targets.Count > 0).Select(JobOf).Distinct().ToList();
            if (jobs.Count < 2) return null;

            // Batches of one or two jobs finish well within this. Bigger ones fall back to the greedy plan, which a
            // larger limit rarely beats: on the Military Fields log, 30 times the limit gave the same 21 moves.
            int budget = Math.Max(1000, maxNodes / 30);
            // Both a batch alone and every pair get solved, so this many solves come before the first merge.
            int expected = jobs.Count * (jobs.Count + 1) / 2, solved = 0;
            var costs = new Dictionary<string, int>();
            int CostAlone(List<string> batch)
            {
                string key = string.Join("|", batch.OrderBy(j => j));
                if (costs.TryGetValue(key, out int known)) return known;
                cancel.ThrowIfCancellationRequested();
                var moves = SolveBatch(start, batch, cars, budget, cancel, trackSpace, routes, closed, through, out int cost);
                progress?.Invoke(Math.Min(1f, (float)++solved / expected));
                return costs[key] = moves != null ? cost : int.MaxValue / 4;
            }

            var batches = jobs.Select(j => new List<string> { j }).ToList();
            while (batches.Count > 1)
            {
                int bestSaving = 0, bestA = -1, bestB = -1;
                for (int a = 0; a < batches.Count; a++)
                    for (int b = a + 1; b < batches.Count; b++)
                    {
                        int saving = CostAlone(batches[a]) + CostAlone(batches[b]) - CostAlone(batches[a].Concat(batches[b]).ToList());
                        if (saving > bestSaving)
                            (bestSaving, bestA, bestB) = (saving, a, b);
                    }
                if (bestA < 0) break;
                batches[bestA].AddRange(batches[bestB]);
                batches.RemoveAt(bestB);
            }

            // Savings were measured from the start. The real plan runs each batch from where the one before left the cars.
            var plan = new List<Move>();
            var yard = start;
            foreach (var batch in RunOrder(batches, start, cars, jobs))
            {
                var moves = SolveBatch(yard, batch, cars, budget, cancel, trackSpace, routes, closed, through, out int cost);
                if (moves == null) return null;
                plan.AddRange(moves);
                total += cost;
                yard = yard.After(moves);
            }
            return plan;
        }

        private static string JobOf(Car car) => car.Job ?? car.Id;

        /// <summary>
        /// Batches in job order, except that a batch fetching cars from a track runs before one that delivers there, so
        /// delivered cars don't stand in the way. Where batches wait on each other both ways, job order decides.
        /// </summary>
        private static List<List<string>> RunOrder(List<List<string>> batches, Yard start, IReadOnlyList<Car> cars, List<string> jobs)
        {
            var jobOfCar = cars.ToDictionary(c => c.Id, JobOf);
            var fetches = batches.ToDictionary(b => b, b => new HashSet<string>(start.Tracks
                .Where(t => t.Value.Any(id => jobOfCar.TryGetValue(id, out string job) && b.Contains(job))).Select(t => t.Key)));
            var delivers = batches.ToDictionary(b => b, b => new HashSet<string>(cars.Where(c => b.Contains(JobOf(c)))
                .SelectMany(c => c.Targets.Where(t => t.Kind == TargetKind.Deliver).Select(t => t.Track))));

            var left = batches.OrderBy(b => b.Min(j => jobs.IndexOf(j))).ToList();
            var order = new List<List<string>>();
            while (left.Count > 0)
            {
                var next = left.FirstOrDefault(b => !left.Any(other => other != b && fetches[other].Overlaps(delivers[b]))) ?? left[0];
                order.Add(next);
                left.Remove(next);
            }
            return order;
        }

        /// <summary>
        /// Plans the jobs of one batch from <paramref name="yard"/>. Cars of other jobs count as cars of no job: those in
        /// the train ride along, and those on a track block it and go back there when moved.
        /// </summary>
        private static List<Move> SolveBatch(Yard yard, List<string> batch, IReadOnlyList<Car> cars, int maxNodes,
            CancellationToken cancel, IReadOnlyDictionary<string, float> trackSpace, RouteCosts routes, ICollection<string> closed,
            ICollection<string> through, out int cost)
        {
            cost = 0;
            var jobs = new HashSet<string>(batch);
            var planned = cars.Select(c => c.Targets.Count > 0 && jobs.Contains(JobOf(c)) ? c : new Car { Id = c.Id, Length = c.Length })
                .ToList();
            var here = routes;
            if (yard.Location != null)
                here = new RouteCosts { Places = routes.Places, Meters = routes.Meters, Start = routes.PlaceOfTrack(yard.Location).station };

            var problem = new Problem(yard.Consist, yard.Tracks, planned, trackSpace, here, closed, through);
            if (problem.Error != null) return null;
            var moves = problem.Search(maxNodes, null, cancel, int.MaxValue, out _) ?? problem.Greedy();
            if (moves != null)
                cost = problem.Cost(moves);
            return moves;
        }

        /// <summary>Cars as small integers, so states hash and copy cheaply.</summary>
        private class Problem
        {
            // Values of _home other than a track index.
            private const int AnyPlace = -1, InTrain = -2;

            private readonly string[] _carIds;
            // Car IDs each planned car stands for. A run of cars of no job on one track moves as one.
            private readonly string[][] _unitIds;
            // Track a car must end on, or AnyPlace, or InTrain for cars of no job that start in the train.
            private readonly int[] _home;
            private readonly bool[] _closed;
            // Tracks open at both ends, where the train can push cars out past the far end.
            private readonly bool[] _through;
            // Length per car ID, for costing moves of plans made by other problems.
            private readonly Dictionary<string, float> _idLength = new Dictionary<string, float>();
            // Hauling cost per planned car and move it rides along.
            private readonly int[] _haul;
            // Index of each car's last serve target, -1 for none. Past it the car hauls at DoneHaulFactor.
            private readonly int[] _lastServe;
            // Search keys need two bytes per value.
            private readonly bool _wide;
            private readonly Target[][] _targets;
            private readonly float[] _length;
            private readonly float[] _space;
            // Not lifted by AllowFullDestinations: a too-full destination still loads only what fits.
            private readonly float[] _serveSpace;
            // Group per car and target, -1 for targets reached by the car alone.
            private readonly int[][] _group;
            private readonly List<(int car, int target)>[] _members;
            private readonly string[] _tracks;
            private readonly Dictionary<string, int> _trackIndex = new Dictionary<string, int>();
            private readonly int[] _yardOf;
            private readonly int[] _stationOf;
            private readonly int[,] _trip;
            // For the lower bound.
            private readonly int[] _cheapestEntry;
            // -1 when unknown.
            private readonly int _startStation;
            // Passenger stops, where only cars of a job ending there are dropped.
            private readonly bool[] _stop;
            private readonly State _start;
            public readonly string Error;
            public readonly List<string> Warnings = new List<string>();

            public Problem(IReadOnlyList<string> consist, IReadOnlyDictionary<string, List<string>> waiting,
                IReadOnlyList<Car> cars, IReadOnlyDictionary<string, float> trackSpace, RouteCosts routes, ICollection<string> closed,
                ICollection<string> through)
            {
                foreach (var car in cars)
                    _idLength[car.Id] = car.Length;
                (cars, waiting, _unitIds) = MergeRuns(cars, waiting);
                _carIds = cars.Select(c => c.Id).ToArray();
                _targets = cars.Select(c => c.Targets.ToArray()).ToArray();
                _length = cars.Select(c => c.Length).ToArray();
                _haul = _unitIds.Select(ids => ids.Sum(id => Haul(_idLength[id]))).ToArray();
                _lastServe = _targets.Select(list => Array.FindLastIndex(list, t => t.Kind == TargetKind.Serve || t.Kind == TargetKind.Board))
                    .ToArray();
                var carIndex = new Dictionary<string, int>();
                for (int i = 0; i < _carIds.Length; i++)
                    carIndex[_carIds[i]] = i;

                var groups = new Dictionary<string, int>();
                var members = new List<List<(int, int)>>();
                _group = new int[_carIds.Length][];
                for (int car = 0; car < _carIds.Length; car++)
                {
                    _group[car] = new int[_targets[car].Length];
                    for (int p = 0; p < _targets[car].Length; p++)
                    {
                        string name = _targets[car][p].Kind == TargetKind.Serve ? _targets[car][p].Group : null;
                        if (name == null)
                        {
                            _group[car][p] = -1;
                            continue;
                        }
                        if (!groups.TryGetValue(name, out int id))
                        {
                            groups[name] = id = members.Count;
                            members.Add(new List<(int, int)>());
                        }
                        _group[car][p] = id;
                        members[id].Add((car, p));
                    }
                }
                _members = members.ToArray();

                var tracks = new List<string>();
                void AddTrack(string t)
                {
                    if (t != null && !_trackIndex.ContainsKey(t))
                    {
                        _trackIndex[t] = tracks.Count;
                        tracks.Add(t);
                    }
                }
                foreach (var car in cars)
                    foreach (var target in car.Targets)
                        AddTrack(target.Track);
                foreach (var track in waiting.Keys)
                    AddTrack(track);
                _tracks = tracks.ToArray();
                var yards = new Dictionary<string, int>();
                var stations = new Dictionary<string, int>();
                int Id(Dictionary<string, int> ids, string name) => ids.TryGetValue(name, out int id) ? id : ids[name] = ids.Count;
                _yardOf = _tracks.Select(t => Id(yards, routes.PlaceOfTrack(t).yard)).ToArray();
                _wide = _carIds.Length >= byte.MaxValue || _tracks.Length >= byte.MaxValue - 1 || _targets.Any(t => t.Length >= byte.MaxValue);
                _stationOf = _tracks.Select(t => Id(stations, routes.PlaceOfTrack(t).station)).ToArray();
                _startStation = routes.Start != null ? Id(stations, routes.Start) : -1;
                var names = stations.OrderBy(s => s.Value).Select(s => s.Key).ToArray();
                _trip = new int[names.Length, names.Length];
                _cheapestEntry = new int[names.Length];
                for (int to = 0; to < names.Length; to++)
                {
                    _cheapestEntry[to] = int.MaxValue;
                    for (int from = 0; from < names.Length; from++)
                    {
                        if (from == to) continue;
                        _trip[from, to] = StationChangeCost + (int)(routes.Distance(names[from], names[to]) * CostPerMeter);
                        _cheapestEntry[to] = Math.Min(_cheapestEntry[to], _trip[from, to]);
                    }
                    if (_cheapestEntry[to] == int.MaxValue)
                        _cheapestEntry[to] = StationChangeCost;
                }
                _space = _tracks.Select(t => trackSpace != null && trackSpace.TryGetValue(t, out float m) ? m : float.PositiveInfinity).ToArray();
                _serveSpace = (float[])_space.Clone();
                _stop = _tracks.Select(t => _targets.Any(list => list.Any(target =>
                    (target.Kind == TargetKind.Board || target.Kind == TargetKind.Leave) && target.Track == t))).ToArray();

                var start = new State
                {
                    Consist = consist.Where(carIndex.ContainsKey).Select(id => carIndex[id]).ToList(),
                    OnTrack = _tracks.Select(_ => new List<int>()).ToArray(),
                    Progress = new int[_carIds.Length],
                    Location = -1,
                };
                foreach (var pair in waiting)
                    foreach (string id in pair.Value)
                        start.OnTrack[_trackIndex[pair.Key]].Add(carIndex[id]);

                _home = new int[_carIds.Length];
                for (int car = 0; car < _carIds.Length; car++)
                {
                    var targets = _targets[car];
                    if (targets.Length > 0)
                    {
                        var last = targets[targets.Length - 1];
                        _home[car] = last.Kind == TargetKind.Deliver || last.Kind == TargetKind.Leave ? _trackIndex[last.Track] : AnyPlace;
                    }
                    else
                    {
                        int track = Array.FindIndex(start.OnTrack, list => list.Contains(car));
                        _home[car] = track >= 0 ? track : InTrain;
                    }
                }

                // Cars already on their destination track count as delivered.
                for (int t = 0; t < _tracks.Length; t++)
                    Settle(start, t);
                _start = start;

                _closed = _tracks.Select(t => closed != null && closed.Contains(t)).ToArray();
                _through = _tracks.Select(t => through != null && through.Contains(t)).ToArray();
                var unreachable = Enumerable.Range(0, _tracks.Length).Where(t => _closed[t]
                    && (start.OnTrack[t].Any(car => !Settled(start, car, t)) || _targets.Any(list => list.Any(x => x.Track == _tracks[t]))))
                    .Select(t => _tracks[t]).ToList();
                var stuck = Enumerable.Range(0, _carIds.Length).Where(c => !start.Consist.Contains(c) && _targets[c].Length > 0
                    && start.OnTrack.All(list => !list.Contains(c))).ToList();
                if (stuck.Count > 0)
                    Error = $"Cars not in the train and not on a known track: {string.Join(", ", stuck.Select(c => _carIds[c]))}";
                else if (unreachable.Count > 0)
                    Error = $"No way onto {string.Join(", ", unreachable)} from this side of the train.";
                else
                    AllowFullDestinations();
            }

            /// <summary>
            /// Replaces each run of cars of no job on a track with its first car, as long as the run. Pulling only part of a
            /// run never helps, and fewer cars keep the search small. Cars on a track but not in <paramref name="cars"/> are left out.
            /// </summary>
            private static (IReadOnlyList<Car>, IReadOnlyDictionary<string, List<string>>, string[][]) MergeRuns(IReadOnlyList<Car> cars,
                IReadOnlyDictionary<string, List<string>> waiting)
            {
                var known = new Dictionary<string, Car>();
                foreach (var car in cars)
                    if (!known.ContainsKey(car.Id))
                        known[car.Id] = car;

                var runs = new Dictionary<string, List<string>>();
                var merged = new HashSet<string>();
                var order = new Dictionary<string, List<string>>();
                foreach (var pair in waiting)
                {
                    var list = new List<string>();
                    string head = null;
                    foreach (string id in pair.Value)
                    {
                        if (!known.TryGetValue(id, out var car) || merged.Contains(id) || runs.ContainsKey(id)) continue;
                        if (car.Targets.Count > 0)
                        {
                            head = null;
                            list.Add(id);
                        }
                        else if (head != null)
                        {
                            runs[head].Add(id);
                            merged.Add(id);
                        }
                        else
                        {
                            head = id;
                            runs[id] = new List<string> { id };
                            list.Add(id);
                        }
                    }
                    order[pair.Key] = list;
                }

                var units = cars.Where(c => known[c.Id] == c && !merged.Contains(c.Id))
                    .Select(c => runs.TryGetValue(c.Id, out var run) && run.Count > 1
                        ? new Car { Id = c.Id, Length = run.Sum(id => known[id].Length) }
                        : c)
                    .ToList();
                var ids = units.Select(c => runs.TryGetValue(c.Id, out var run) ? run.ToArray() : new[] { c.Id }).ToArray();
                return (units, order, ids);
            }

            /// <summary>Lifts the length limit of destination tracks too full for their deliveries and warns about it.</summary>
            private void AllowFullDestinations()
            {
                var needed = new float[_tracks.Length];
                var delivered = new float[_tracks.Length];
                for (int car = 0; car < _carIds.Length; car++)
                {
                    var targets = _targets[car];
                    if (_home[car] < 0) continue;
                    needed[_home[car]] += _length[car];
                    if (targets.Length > 0 && targets[targets.Length - 1].Kind == TargetKind.Deliver)
                        delivered[_home[car]] += _length[car];
                }
                for (int t = 0; t < _tracks.Length; t++)
                {
                    if (needed[t] <= _space[t] || delivered[t] == 0f) continue;
                    // Cars of no job that stand on the track take room from the deliveries.
                    float room = _space[t] - (needed[t] - delivered[t]);
                    Warnings.Add($"{_tracks[t]} has {Math.Max(0f, room):F0}m free space. Space needed: {delivered[t]:F0}m.");
                    _space[t] = float.PositiveInfinity;
                }
            }

            /// <summary>A* over move sequences, or null at the node limit. Ties on cost go to fewer hauled cars.</summary>
            /// <remarks>
            /// A stored state is only its key bytes plus a few ints, and moves are rebuilt from their codes once the goal is
            /// found.
            /// </remarks>
            /// <param name="bound">States estimated to cost this much or more are not stored.</param>
            /// <param name="bounded">Set when every plan left costs at least <paramref name="bound"/>.</param>
            public List<Move> Search(int maxNodes, Action<float> progress, CancellationToken cancel, int bound, out bool bounded)
            {
                bounded = false;
                var keys = new List<byte[]>();
                var location = new List<int>();
                var cost = new List<int>();
                // Breaks ties on cost, lower first: cars driven around, then how late the serves come.
                var tie = new List<long>();
                var depth = new List<int>();
                var parent = new List<int>();
                var code = new List<int>();
                var open = new Heap();
                var seen = new Dictionary<byte[], int>(new KeyComparer());

                byte[] startKey = Encode(_start);
                keys.Add(startKey);
                location.Add(_start.Location);
                cost.Add(0);
                tie.Add(0);
                depth.Add(0);
                parent.Add(-1);
                code.Add(0);
                seen[startKey] = 0;
                open.Push(Heuristic(_start), 0, 0);

                while (open.Count > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (open.LowestEstimate >= bound)
                    {
                        bounded = true;
                        return null;
                    }
                    int id = open.Pop();
                    // A cheaper way to the same state came later.
                    if (seen[keys[id]] != id) continue;
                    var state = Decode(keys[id], location[id]);

                    if (IsGoal(state))
                    {
                        var codes = new List<int>();
                        for (int n = id; parent[n] >= 0; n = parent[n])
                            codes.Add(code[n]);
                        codes.Reverse();
                        return Replay(codes);
                    }

                    foreach (var (nextCode, next) in Successors(state))
                    {
                        // The train drives to the move with the cars it has before it. On the same track it doesn't drive.
                        bool drives = next.Location != state.Location;
                        int nextCost = cost[id] + MoveCost + (drives ? Haul(state) : 0) + ChangeCost(state.Location, next.Location);
                        int estimate = nextCost + Heuristic(next);
                        // No plan through this state beats the one known.
                        if (estimate >= bound) continue;
                        byte[] key = Encode(next);
                        int nextDepth = depth[id] + 1;
                        // Cars loaded as soon as they stand complete at their warehouse, not when the train comes back.
                        long nextTie = tie[id] + ((long)(drives ? state.Consist.Count : 0) << 20)
                            + ((MoveKind)(nextCode & 3) == MoveKind.Serve ? nextDepth : 0);
                        if (seen.TryGetValue(key, out int known)
                            && (cost[known] < nextCost || (cost[known] == nextCost && tie[known] <= nextTie)))
                            continue;

                        // The cap counts stored states, not expansions.
                        if (keys.Count >= maxNodes) return null;
                        int nextId = keys.Count;
                        keys.Add(key);
                        location.Add(next.Location);
                        cost.Add(nextCost);
                        tie.Add(nextTie);
                        depth.Add(nextDepth);
                        parent.Add(id);
                        code.Add(nextCode);
                        seen[key] = nextId;
                        open.Push(estimate, nextTie, nextId);
                    }
                    if (keys.Count % 2000 < 64) progress?.Invoke((float)keys.Count / maxNodes);
                }
                // Every plan left out cost at least the bound.
                bounded = bound < int.MaxValue;
                return null;
            }

            private List<Move> Replay(IEnumerable<int> codes)
            {
                var state = _start;
                var moves = new List<Move>();
                foreach (int c in codes)
                {
                    var (move, next) = Apply(state, c);
                    moves.Add(move);
                    state = next;
                }
                return moves;
            }

            // The separator ends the train and each track's list. Narrow keys hold values below it in one byte.
            private int Separator => _wide ? ushort.MaxValue : byte.MaxValue;

            private byte[] Encode(State state)
            {
                int values = 2 + state.Consist.Count + state.Progress.Length;
                foreach (var list in state.OnTrack)
                    values += list.Count + 1;
                var bytes = new byte[_wide ? values * 2 : values];
                int at = 0;
                void Put(int value)
                {
                    if (_wide)
                        bytes[at++] = (byte)(value >> 8);
                    bytes[at++] = (byte)value;
                }

                // The track, not just the yard: a move on the train's track hauls nothing.
                Put(state.Location + 1);
                foreach (int car in state.Consist)
                    Put(car);
                Put(Separator);
                foreach (var list in state.OnTrack)
                {
                    foreach (int car in list)
                        Put(car);
                    Put(Separator);
                }
                foreach (int p in state.Progress)
                    Put(p);
                return bytes;
            }

            private State Decode(byte[] bytes, int location)
            {
                int at = 0;
                int Get()
                {
                    int value = bytes[at++];
                    return _wide ? value << 8 | bytes[at++] : value;
                }

                var state = new State
                {
                    Consist = new List<int>(),
                    OnTrack = new List<int>[_tracks.Length],
                    Progress = new int[_carIds.Length],
                    Location = location,
                };
                Get();
                for (int v = Get(); v != Separator; v = Get())
                    state.Consist.Add(v);
                for (int t = 0; t < _tracks.Length; t++)
                {
                    state.OnTrack[t] = new List<int>();
                    for (int v = Get(); v != Separator; v = Get())
                        state.OnTrack[t].Add(v);
                }
                for (int car = 0; car < _carIds.Length; car++)
                    state.Progress[car] = Get();
                return state;
            }

            private class KeyComparer : IEqualityComparer<byte[]>
            {
                public bool Equals(byte[] a, byte[] b)
                {
                    if (a.Length != b.Length) return false;
                    for (int i = 0; i < a.Length; i++)
                        if (a[i] != b[i]) return false;
                    return true;
                }

                public int GetHashCode(byte[] key)
                {
                    // FNV-1a.
                    uint hash = 2166136261;
                    foreach (byte b in key)
                        hash = (hash ^ b) * 16777619;
                    return (int)hash;
                }
            }

            /// <summary>Open states, lowest estimate first, then lowest tie value, then oldest.</summary>
            private class Heap
            {
                private readonly List<(int f, long tie, int id)> _items = new List<(int, long, int)>();

                public int Count => _items.Count;

                public int LowestEstimate => _items[0].f;

                public void Push(int f, long tie, int id)
                {
                    _items.Add((f, tie, id));
                    for (int i = _items.Count - 1; i > 0;)
                    {
                        int up = (i - 1) / 2;
                        if (!Less(_items[i], _items[up])) break;
                        (_items[i], _items[up]) = (_items[up], _items[i]);
                        i = up;
                    }
                }

                public int Pop()
                {
                    int id = _items[0].id;
                    int last = _items.Count - 1;
                    _items[0] = _items[last];
                    _items.RemoveAt(last);
                    for (int i = 0; ;)
                    {
                        int left = 2 * i + 1, right = left + 1, least = i;
                        if (left < _items.Count && Less(_items[left], _items[least])) least = left;
                        if (right < _items.Count && Less(_items[right], _items[least])) least = right;
                        if (least == i) break;
                        (_items[i], _items[least]) = (_items[least], _items[i]);
                        i = least;
                    }
                    return id;
                }

                private static bool Less((int f, long tie, int id) a, (int f, long tie, int id) b) =>
                    a.f != b.f ? a.f < b.f : a.tie != b.tie ? a.tie < b.tie : a.id < b.id;
            }

            public int Cost(IEnumerable<Move> moves)
            {
                int cost = 0, at = -1;
                var unitOf = new Dictionary<string, int>();
                for (int car = 0; car < _unitIds.Length; car++)
                    foreach (string id in _unitIds[car])
                        unitOf[id] = car;
                // Serves each car has left, so it hauls at the done rate once they are over.
                var serves = Enumerable.Range(0, _carIds.Length).Select(car => _targets[car].Skip(_start.Progress[car])
                    .Count(t => t.Kind == TargetKind.Serve || t.Kind == TargetKind.Board)).ToArray();
                var train = new HashSet<int>(_start.Consist);
                int Rate(int car) => _lastServe[car] >= 0 && serves[car] == 0 ? DoneHaulFactor : 1;
                foreach (var move in moves)
                {
                    int track = _trackIndex[move.Track];
                    cost += MoveCost + (track == at ? 0 : train.Sum(car => _haul[car] * Rate(car))) + ChangeCost(at, track);
                    at = track;
                    var cars = new HashSet<int>(move.Cars.Where(unitOf.ContainsKey).Select(id => unitOf[id]));
                    if (move.Kind == MoveKind.PickUp) train.UnionWith(cars);
                    else if (move.Kind == MoveKind.Drop) train.ExceptWith(cars);
                    else
                        foreach (int car in cars)
                            if (serves[car] > 0) serves[car]--;
                }
                return cost;
            }

            // Whole numbers per car, so the lower bound can add them up exactly.
            private static int Haul(float meters) => (int)Math.Round(meters * HaulCostPerMeter);

            private bool DoneServing(State state, int car) => _lastServe[car] >= 0 && state.Progress[car] > _lastServe[car];

            private int Haul(State state)
            {
                int haul = 0;
                foreach (int car in state.Consist)
                    haul += _haul[car] * (DoneServing(state, car) ? DoneHaulFactor : 1);
                return haul;
            }

            /// <summary>Extra cost of moving from <paramref name="from"/> (-1 for the start) to <paramref name="to"/>.</summary>
            private int ChangeCost(int from, int to)
            {
                if (to < 0) return 0;
                int station = from >= 0 ? _stationOf[from] : _startStation;
                if (station < 0) return 0;
                if (station != _stationOf[to]) return _trip[station, _stationOf[to]];
                return from >= 0 && _yardOf[from] != _yardOf[to] ? YardChangeCost : 0;
            }

            /// <summary>
            /// Lower bound: each track with a remaining drop, serve or pick-up needs one move. Counting all remaining
            /// targets, not just the next, finishes the search far sooner. Each car also rides along at least once per
            /// target track left, see <see cref="Rides"/>.
            /// </summary>
            private int Heuristic(State state)
            {
                int moves = MoveBound(state, out int changes);
                if (moves == 0) return 0;
                int haul = 0;
                foreach (int car in state.Consist)
                    haul += HaulBound(state, car, state.Location);
                for (int t = 0; t < state.OnTrack.Length; t++)
                    foreach (int car in state.OnTrack[t])
                        if (!Settled(state, car, t))
                            haul += HaulBound(state, car, t);
                return moves * MoveCost + changes + haul;
            }

            /// <summary>
            /// Hauling the car still costs at least: one drive per run of its targets on one track, except those on
            /// <paramref name="track"/>, which it reaches without the train driving: the track it stands on, or for a car
            /// in the train the train's track. A done car away from where it must end rides once. Drives after its last
            /// serve count at <see cref="DoneHaulFactor"/>.
            /// </summary>
            private int HaulBound(State state, int car, int track)
            {
                var targets = _targets[car];
                int done = _haul[car] * (_lastServe[car] >= 0 ? DoneHaulFactor : 1);
                int p = state.Progress[car];
                if (p >= targets.Length)
                    return _home[car] >= 0 && _home[car] != track ? done : 0;
                while (p < targets.Length && _trackIndex[targets[p].Track] == track)
                    p++;
                int haul = 0;
                for (int last = -1; p < targets.Length; p++)
                {
                    int at = _trackIndex[targets[p].Track];
                    // The serve happens on arrival, so the drive there is still at the plain rate.
                    if (at != last) haul += p > _lastServe[car] && _lastServe[car] >= 0 ? done : _haul[car];
                    last = at;
                }
                return haul;
            }

            /// <summary>
            /// Moves still needed, and the least extra cost of reaching their tracks. A pull, a drop and a serve are
            /// separate moves, so a track can need up to all three. A serve takes no more cars than the track holds and a
            /// group whole, so a track needs as many serves as it takes to pack its groups, see <see cref="Serves"/>.
            /// </summary>
            private int MoveBound(State state, out int changes)
            {
                var pull = new bool[_tracks.Length];
                var drop = new bool[_tracks.Length];
                // Length to serve per track and group; -1 - car for a car served alone.
                var serve = new Dictionary<(int track, int item), float>();
                foreach (int car in state.Consist)
                    Needs(state, car, -1, pull, drop, serve);
                for (int t = 0; t < state.OnTrack.Length; t++)
                    foreach (int car in state.OnTrack[t])
                        if (!Settled(state, car, t))
                            Needs(state, car, t, pull, drop, serve);

                var serves = new int[_tracks.Length];
                foreach (var track in serve.GroupBy(p => p.Key.track))
                    serves[track.Key] = Serves(track.Select(p => p.Value).ToList(), _serveSpace[track.Key]);

                var tracks = new HashSet<int>();
                int moves = 0;
                for (int t = 0; t < _tracks.Length; t++)
                {
                    int here = (pull[t] ? 1 : 0) + (drop[t] ? 1 : 0) + serves[t];
                    if (here == 0) continue;
                    moves += here;
                    tracks.Add(t);
                }
                changes = Changes(state, tracks);
                return moves;
            }

            /// <summary>
            /// Marks what a car still needs: a pull where it stands (<paramref name="at"/>, -1 in the train) when it must
            /// leave, a drop where it must end up uncoupled, and its length at each track that serves it.
            /// </summary>
            private void Needs(State state, int car, int at, bool[] pull, bool[] drop, Dictionary<(int, int), float> serve)
            {
                var targets = _targets[car];
                int p = state.Progress[car];
                void Serve(int track, int target)
                {
                    var key = (track, _group[car][target] >= 0 ? _group[car][target] : -1 - car);
                    serve.TryGetValue(key, out float length);
                    serve[key] = length + _length[car];
                }

                // Targets on the track it stands on are reached without moving it.
                for (; p < targets.Length && _trackIndex[targets[p].Track] == at; p++)
                    if (targets[p].Kind == TargetKind.Serve || targets[p].Kind == TargetKind.Board)
                        Serve(at, p);
                bool leaves = p < targets.Length || (_home[car] >= 0 && _home[car] != at);
                if (at >= 0 && leaves)
                    pull[at] = true;
                for (; p < targets.Length; p++)
                {
                    int track = _trackIndex[targets[p].Track];
                    if (targets[p].Kind == TargetKind.Serve || targets[p].Kind == TargetKind.Board)
                        Serve(track, p);
                    else
                        drop[track] = true;
                }
                if (targets.Length == 0 && _home[car] >= 0 && _home[car] != at)
                    drop[_home[car]] = true;
            }

            // Serves needed per set of lengths to pack, as decimeters sorted and joined.
            private readonly Dictionary<string, int> _servesCache = new Dictionary<string, int>();

            /// <summary>Fewest serves that take <paramref name="items"/> whole when a serve holds <paramref name="room"/> meters.</summary>
            private int Serves(List<float> items, float room)
            {
                if (items.Count == 0) return 0;
                if (float.IsPositiveInfinity(room) || room <= 0f) return 1;
                float total = 0f;
                foreach (float item in items)
                    total += item;
                if (total <= room + 0.001f) return 1;
                items.Sort((a, b) => b.CompareTo(a));
                string key = room.ToString("F0") + ":" + string.Join(",", items.Select(i => ((int)(i * 10)).ToString()));
                if (_servesCache.TryGetValue(key, out int known)) return known;

                // An item longer than the track takes a serve of its own anyway.
                int alone = items.Count(i => i > room);
                var rest = items.Where(i => i <= room).ToList();
                int bins = rest.Count == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(rest.Sum() / room - 0.001f));
                // Packing is exact up to a size that stays quick; beyond it the length bound does.
                if (rest.Count <= 16)
                    while (!Packs(rest, new float[bins], 0, room))
                        bins++;
                return _servesCache[key] = alone + bins;
            }

            private static bool Packs(List<float> items, float[] bins, int next, float room)
            {
                if (next == items.Count) return true;
                for (int b = 0; b < bins.Length; b++)
                {
                    if (bins[b] + items[next] > room + 0.001f) continue;
                    // Bins with the same load are alike, so only the first of them is tried.
                    bool tried = false;
                    for (int earlier = 0; earlier < b && !tried; earlier++)
                        tried = Math.Abs(bins[earlier] - bins[b]) < 0.001f;
                    if (tried) continue;
                    bins[b] += items[next];
                    if (Packs(items, bins, next + 1, room)) return true;
                    bins[b] -= items[next];
                }
                return false;
            }

            private int Changes(State state, HashSet<int> tracks)
            {
                int here = state.Location;
                int hereStation = here >= 0 ? _stationOf[here] : _startStation;
                int changes = 0;
                foreach (var station in tracks.GroupBy(t => _stationOf[t]))
                {
                    int yards = station.Select(t => _yardOf[t]).Distinct().Count();
                    if (here >= 0 && station.Key == hereStation)
                        changes += YardChangeCost * (yards - (station.Any(t => _yardOf[t] == _yardOf[here]) ? 1 : 0));
                    else
                        changes += (hereStation >= 0 && station.Key != hereStation ? _cheapestEntry[station.Key] : 0)
                            + YardChangeCost * (yards - 1);
                }
                return changes;
            }

            private float Used(State state, int track) => state.OnTrack[track].Sum(car => _length[car]);

            private bool Fits(State state, int track, int count)
            {
                if (float.IsPositiveInfinity(_space[track])) return true;
                float block = 0f;
                for (int i = state.Consist.Count - count; i < state.Consist.Count; i++)
                    block += _length[state.Consist[i]];
                return Used(state, track) + block <= _space[track];
            }

            /// <summary>
            /// Cars served at <paramref name="track"/>. The end of the train is pushed onto the track as far as it fits, cars
            /// not due included. A group is served when all its cars are in that block or already stand on the track.
            /// </summary>
            /// <param name="beyond">
            /// Cars at the end of the train pushed out past the track's far end first, on a through track with no cars on it.
            /// </param>
            private List<int> Servable(State state, int track, int beyond = 0)
            {
                float room = _serveSpace[track] - Used(state, track);
                int end = state.Consist.Count - beyond;
                int first = end;
                while (first > 0 && _length[state.Consist[first - 1]] <= room)
                    room -= _length[state.Consist[--first]];

                var block = state.Consist.GetRange(first, end - first);
                var complete = new HashSet<int>();
                foreach (int car in block.Concat(state.OnTrack[track]))
                {
                    int g = DueGroup(state, car, track);
                    if (g >= 0 && !complete.Contains(g) && _members[g].All(m => state.Progress[m.car] == m.target
                        && (block.Contains(m.car) || state.OnTrack[track].Contains(m.car))))
                        complete.Add(g);
                }

                var served = block.Where(car => complete.Contains(DueGroup(state, car, track))
                    || NextIs(state, car, TargetKind.Board, track)
                    || (NextIs(state, car, TargetKind.Serve, track) && DueGroup(state, car, track) < 0)).ToList();
                served.AddRange(state.OnTrack[track].Where(car => complete.Contains(DueGroup(state, car, track))));
                return served;
            }

            /// <summary>Group of the car's next target when that is a group serve at <paramref name="track"/>, else -1.</summary>
            private int DueGroup(State state, int car, int track)
            {
                int p = state.Progress[car];
                return p < _targets[car].Length && _trackIndex[_targets[car][p].Track] == track ? _group[car][p] : -1;
            }

            /// <summary>
            /// Advances the cars standing on <paramref name="track"/> past the targets they reached there. A group serve
            /// stops them: it needs a Serve move, so the plan shows the player when to load.
            /// </summary>
            private void Settle(State state, int track)
            {
                foreach (int car in state.OnTrack[track])
                {
                    while (state.Progress[car] < _targets[car].Length
                        && _trackIndex[_targets[car][state.Progress[car]].Track] == track
                        && _group[car][state.Progress[car]] < 0)
                        state.Progress[car]++;
                }
            }

            /// <summary>
            /// Moves worth trying. A block is only dropped where its first car with somewhere to go (nearest the loco) or the car
            /// in front of the block is due.
            /// Other drops never shorten a plan in DV job layouts, and trying them all used gigabytes. A pull ends behind a car
            /// to move, and only where the next car goes somewhere else.
            /// </summary>
            private IEnumerable<(int code, State next)> Successors(State state)
            {
                int length = state.Consist.Count;
                for (int t = 0; t < _tracks.Length; t++)
                {
                    if (_closed[t]) continue;
                    if (_stop[t])
                    {
                        // At a passenger stop only cars whose job ends there are left.
                        int ending = 0;
                        while (ending < length && NextIs(state, state.Consist[length - 1 - ending], TargetKind.Leave, t))
                            ending++;
                        if (ending > 0 && Fits(state, t, ending))
                            yield return (Code(MoveKind.Drop, t, ending), DropState(state, t, ending));
                    }
                    else
                    {
                        for (int k = 1; k <= length; k++)
                        {
                            // Cars that may go anywhere ride in front of the first car with somewhere to go.
                            int i = length - k;
                            while (i < length - 1 && Destination(state, state.Consist[i]) < 0)
                                i++;
                            int before = k < length ? state.Consist[length - k - 1] : -1;
                            if ((Destination(state, state.Consist[i]) == t || (before >= 0 && Destination(state, before) == t)) && Fits(state, t, k))
                                yield return (Code(MoveKind.Drop, t, k), DropState(state, t, k));
                        }
                    }

                    var on = state.OnTrack[t];
                    for (int i = 0; i < on.Count; i++)
                    {
                        if (Settled(state, on[i], t)) continue;
                        if (i + 1 < on.Count && !Settled(state, on[i + 1], t) && Destination(state, on[i + 1]) == Destination(state, on[i])
                            && NextGroup(state, on[i + 1]) == NextGroup(state, on[i]))
                            continue;
                        yield return (Code(MoveKind.PickUp, t, i + 1), PickUpState(state, t, i + 1));
                    }

                    var served = Servable(state, t);
                    if (served.Count > 0)
                        yield return (Code(MoveKind.Serve, t, 0), ServeState(state, t, served));
                    // On an empty through track the train can push on, past the far end, to serve cars further in.
                    if (_through[t] && state.OnTrack[t].Count == 0)
                        for (int beyond = 1; beyond < length; beyond++)
                        {
                            // Only worth it when the car next to the pushed-out ones is served.
                            var further = Servable(state, t, beyond);
                            if (further.Contains(state.Consist[length - beyond - 1]))
                                yield return (Code(MoveKind.Serve, t, beyond), ServeState(state, t, further));
                        }
                }
            }

            /// <summary>Track of the car's next target, else the track it must end on; -1 when it may stay anywhere.</summary>
            private int Destination(State state, int car)
            {
                int p = state.Progress[car];
                if (p < _targets[car].Length) return _trackIndex[_targets[car][p].Track];
                return _home[car] >= 0 ? _home[car] : -1;
            }

            /// <summary>Group of the car's next target, or -1.</summary>
            private int NextGroup(State state, int car)
            {
                int p = state.Progress[car];
                return p < _targets[car].Length ? _group[car][p] : -1;
            }

            /// <summary>Done with its targets and where it must end. <paramref name="place"/> is a track or <see cref="InTrain"/>.</summary>
            private bool Settled(State state, int car, int place) =>
                state.Progress[car] >= _targets[car].Length && (_home[car] == AnyPlace || _home[car] == place);

            private bool IsGoal(State state)
            {
                foreach (int car in state.Consist)
                    if (!Settled(state, car, InTrain)) return false;
                for (int t = 0; t < state.OnTrack.Length; t++)
                    foreach (int car in state.OnTrack[t])
                        if (!Settled(state, car, t)) return false;
                return true;
            }

            /// <summary>The car is uncoupled for good at <paramref name="track"/>.</summary>
            private bool Leaves(State state, int car, int track) =>
                NextIs(state, car, TargetKind.Deliver, track) || NextIs(state, car, TargetKind.Leave, track)
                || (state.Progress[car] >= _targets[car].Length && _home[car] == track);

            private bool NextIs(State state, int car, TargetKind kind, int track)
            {
                int p = state.Progress[car];
                return p < _targets[car].Length && _targets[car][p].Kind == kind && _trackIndex[_targets[car][p].Track] == track;
            }

            // A move as one int for the search: kind in the low 2 bits, then the track, then the car count from bit 16.
            private static int Code(MoveKind kind, int track, int count) => (int)kind | track << 2 | count << 16;

            private (Move, State) Apply(State state, int code)
            {
                int track = (code >> 2) & 0x3FFF, count = code >> 16;
                switch ((MoveKind)(code & 3))
                {
                    case MoveKind.Drop: return Drop(state, track, count);
                    case MoveKind.PickUp: return PickUp(state, track, count);
                    default: return Serve(state, track, count);
                }
            }

            private State DropState(State state, int track, int count)
            {
                var next = state.Copy();
                var block = next.Consist.GetRange(next.Consist.Count - count, count);
                next.Consist.RemoveRange(next.Consist.Count - count, count);
                // The end car goes in first and ends up deepest.
                next.OnTrack[track].InsertRange(0, block);
                Settle(next, track);
                next.Location = track;
                return next;
            }

            private State PickUpState(State state, int track, int count)
            {
                var next = state.Copy();
                next.Consist.AddRange(next.OnTrack[track].GetRange(0, count));
                next.OnTrack[track].RemoveRange(0, count);
                next.Location = track;
                return next;
            }

            private State ServeState(State state, int track, List<int> served)
            {
                var next = state.Copy();
                foreach (int car in served)
                    next.Progress[car]++;
                // Served cars that stand on the track may have arrived there too.
                Settle(next, track);
                next.Location = track;
                return next;
            }

            private (Move, State) Drop(State state, int track, int count) =>
                (MakeMove(MoveKind.Drop, track, state.Consist.GetRange(state.Consist.Count - count, count)), DropState(state, track, count));

            private (Move, State) PickUp(State state, int track, int count) =>
                (MakeMove(MoveKind.PickUp, track, state.OnTrack[track].GetRange(0, count)), PickUpState(state, track, count));

            private (Move, State) Serve(State state, int track, int beyond = 0)
            {
                var served = Servable(state, track, beyond);
                var move = MakeMove(MoveKind.Serve, track, served);
                move.PushThrough = beyond > 0;
                return (move, ServeState(state, track, served));
            }

            private Move MakeMove(MoveKind kind, int track, List<int> cars) =>
                new Move
                {
                    Kind = kind,
                    Track = _tracks[track],
                    Cars = cars.SelectMany(c => _unitIds[c]).ToList(),
                    Passengers = kind != MoveKind.PickUp && _stop[track],
                };

            /// <summary>Fallback at the search limit. Collects every waiting car, then serves, drops, and sets aside end cars in the way.</summary>
            public List<Move> Greedy()
            {
                var state = _start.Copy();
                var moves = new List<Move>();
                for (int guard = 0; guard < 500 && !IsGoal(state); guard++)
                {
                    var step = NextGreedyStep(state);
                    if (step == null) return null;
                    moves.Add(step.Value.move);
                    state = step.Value.next;
                }
                return IsGoal(state) ? moves : null;
            }

            private (Move move, State next)? NextGreedyStep(State state)
            {
                // Nearest first.
                var byDistance = Enumerable.Range(0, _tracks.Length).Where(t => !_closed[t])
                    .OrderBy(t => ChangeCost(state.Location, t)).ToList();
                foreach (int t in byDistance)
                {
                    int last = state.OnTrack[t].FindLastIndex(car => !Settled(state, car, t));
                    if (last >= 0)
                        return PickUp(state, t, last + 1);
                }

                foreach (int t in byDistance)
                    if (Servable(state, t).Count > 0)
                        return Serve(state, t);

                if (state.Consist.Count == 0) return null;
                int length = state.Consist.Count;
                int tail = state.Consist[length - 1];
                int track = Destination(state, tail);
                if (track >= 0 && Leaves(state, tail, track))
                {
                    int count = 1;
                    while (count < length && Leaves(state, state.Consist[length - 1 - count], track))
                        count++;
                    while (count > 0 && !Fits(state, track, count))
                        count--;
                    if (count > 0)
                        return Drop(state, track, count);
                }

                // End cars are not due here. Set them aside where the car in front is due.
                int due = state.Consist.FindLastIndex(car => Destination(state, car) >= 0 && car != tail);
                if (due < 0) return null;
                int aside = length - 1 - due;
                int place = Destination(state, state.Consist[due]);
                return !_stop[place] && Fits(state, place, aside) ? Drop(state, place, aside) : ((Move, State)?)null;
            }
        }

        private class State
        {
            public List<int> Consist;
            public List<int>[] OnTrack;

            /// <summary>Index of the next target per car.</summary>
            public int[] Progress;

            /// <summary>-1 before the first move.</summary>
            public int Location;

            public State Copy() => new State
            {
                Consist = new List<int>(Consist),
                OnTrack = OnTrack.Select(l => new List<int>(l)).ToArray(),
                Progress = (int[])Progress.Clone(),
                Location = Location,
            };
        }

        /// <summary>Station and yard of a track ID: "HB-C3L" is station "HB", yard "HB-C". IDs without a station all count as one place.</summary>
        public static (string station, string yard) PlaceOf(string track)
        {
            int dash = track?.IndexOf('-') ?? -1;
            if (dash <= 0) return ("", "");
            string station = track.Substring(0, dash);
            int end = dash + 1;
            while (end < track.Length && char.IsLetter(track[end])) end++;
            return (station, track.Substring(0, end));
        }

        /// <summary>
        /// The stations a plan drives to, for the route planner. The start is null when the train is at none of <paramref name="stations"/>.
        /// Null when the plan stays at the start.
        /// </summary>
        public static (string start, List<string> stops, string destination)? RouteOf(IEnumerable<Move> moves, RouteCosts routes,
            ICollection<string> stations)
        {
            string start = routes?.Start != null && stations.Contains(routes.Start) ? routes.Start : null;
            var visits = new List<string>();
            foreach (var move in moves)
            {
                string station = (routes ?? new RouteCosts()).PlaceOfTrack(move.Track).station;
                if (!stations.Contains(station)) continue;
                if (visits.Count == 0 ? station == start || station == routes?.Start : visits[visits.Count - 1] == station) continue;
                visits.Add(station);
            }
            if (visits.Count == 0) return null;
            return (start, visits.Take(visits.Count - 1).ToList(), visits[visits.Count - 1]);
        }

        public static List<Target> TargetsFromLegs(IReadOnlyList<JobLeg> legs)
        {
            var targets = new List<Target>();
            for (int i = 0; i < legs.Count; i++)
            {
                var leg = legs[i];
                if (leg.Kind == JobLegKind.Transport)
                {
                    // A move to the warehouse is covered by being served there.
                    bool servedNext = i + 1 < legs.Count && legs[i + 1].Kind != JobLegKind.Transport && legs[i + 1].ToTrack == leg.ToTrack;
                    if (!servedNext)
                        targets.Add(new Target(TargetKind.Deliver, leg.ToTrack));
                }
                else if (leg.Passengers)
                {
                    // Passengers alight and board in one stop. The last stop ends the job and the cars are left there.
                    bool sameStop = targets.Count > 0 && targets[targets.Count - 1].Kind == TargetKind.Board
                        && targets[targets.Count - 1].Track == leg.ToTrack;
                    var kind = i == legs.Count - 1 ? TargetKind.Leave : TargetKind.Board;
                    if (sameStop)
                        targets[targets.Count - 1] = new Target(kind, leg.ToTrack);
                    else
                        targets.Add(new Target(kind, leg.ToTrack));
                }
                else
                {
                    targets.Add(new Target(TargetKind.Serve, leg.ToTrack, leg.Group));
                }
            }
            return targets;
        }
    }
}
