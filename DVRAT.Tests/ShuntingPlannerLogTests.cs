using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using DVRAT;
using Xunit;
using Xunit.Abstractions;

/// <summary>Replays "Shunting plan input:" lines from Player.log.</summary>
public class ShuntingPlannerLogTests
{
    private readonly ITestOutputHelper _output;

    public ShuntingPlannerLogTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // Four shunting jobs at the Harbor: two warehouses (HB-D7L, HB-C3L), 34 cars on four tracks.
    private const string HarborFourJobsInput =
        "consist [] waiting [HB-E9I: CFF872 CFF094 CFF361 CFF723 CFF252 CFF420 CFF519 CFF022 CFF547 CFF813 CFF977 CFF618 CFF551; HB-G2S: CCH573 CCH315 CCH092 CCH137 CFF708 CFF673 CFF943 CFF058; HB-G1S: COL320 COL494 COL809 COL927 COL586 COL164 COL256; HB-D4I: CFF416 CFF713 CFF790 CFF080 CFF070 CFF106] cars [CFF872 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF094 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF361 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF723 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF252 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF420 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF519 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF022 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF547 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF813 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF977 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF618 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CFF551 18.3m [Serve:HB-D7L Deliver:HB-C1S]; CCH573 14.8m [Serve:HB-C3L Deliver:HB-E3O]; CCH315 14.8m [Serve:HB-C3L Deliver:HB-E3O]; CCH092 14.8m [Serve:HB-C3L Deliver:HB-E3O]; CCH137 14.8m [Serve:HB-C3L Deliver:HB-E3O]; CFF708 18.3m [Serve:HB-C3L Deliver:HB-E3O]; CFF673 18.3m [Serve:HB-C3L Deliver:HB-E3O]; CFF943 18.3m [Serve:HB-C3L Deliver:HB-E3O]; CFF058 18.3m [Serve:HB-C3L Deliver:HB-E3O]; COL320 14.8m [Serve:HB-C3L Deliver:HB-E4O]; COL494 14.8m [Serve:HB-C3L Deliver:HB-E4O]; COL809 14.8m [Serve:HB-C3L Deliver:HB-E4O]; COL927 14.8m [Serve:HB-C3L Deliver:HB-E4O]; COL586 14.8m [Serve:HB-C3L Deliver:HB-E4O]; COL164 14.8m [Serve:HB-C3L Deliver:HB-E4O]; COL256 14.8m [Serve:HB-C3L Deliver:HB-E4O]; CFF416 18.3m [Serve:HB-D7L Deliver:HB-G6S]; CFF713 18.3m [Serve:HB-D7L Deliver:HB-G6S]; CFF790 18.3m [Serve:HB-D7L Deliver:HB-G6S]; CFF080 18.3m [Serve:HB-D7L Deliver:HB-G6S]; CFF070 18.3m [Serve:HB-D7L Deliver:HB-G6S]; CFF106 18.3m [Serve:HB-D7L Deliver:HB-G6S]] space [HB-G6S 150m; HB-D7L 629m; HB-C1S 304m; HB-G1S 262m; HB-D4I 254m; HB-C3L 466m; HB-E3O 209m; HB-E9I 445m; HB-E4O 328m; HB-G2S 261m]";

    [Fact]
    public void HarborFourJobs()
    {
        var (consist, waiting, cars, space) = Parse(HarborFourJobsInput);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = ShuntingPlanner.Solve(consist, waiting, cars, 150000, null, CancellationToken.None, space);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, error {plan.Error}");
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        // 4 pickups, one stop per warehouse, 4 drops.
        Assert.Null(plan.Error);
        Assert.True(plan.ProvenOptimal);
        Assert.Equal(10, plan.Moves.Count);
        Assert.Equal(2, plan.Moves.Count(m => m.Kind == ShuntingPlanner.MoveKind.Serve));
        // Each warehouse is finished before the next, so no car is carried along.
        Assert.Equal("PickUp PickUp Serve Drop Drop PickUp PickUp Serve Drop Drop",
            string.Join(" ", plan.Moves.Select(m => m.Kind)));
    }

    // Two freight hauls from the Harbor to Steel Mill; other cars leave SM-B3I 42 m for the 11 cars of one job.
    private const string FullDestinationInput =
        "consist [] waiting [HB-D6O: CFF502 CFF448 CFF971 CFF537 CFF155 CFF193 CFF167 CFF404 CFF753 CFF670 CFF785; HB-E10O: CFF683 CFF361 CFF444 CFF410 CFF216] cars [CFF502 18.3m [Deliver:SM-B3I]; CFF448 18.3m [Deliver:SM-B3I]; CFF971 18.3m [Deliver:SM-B3I]; CFF537 18.3m [Deliver:SM-B3I]; CFF155 18.3m [Deliver:SM-B3I]; CFF193 18.3m [Deliver:SM-B3I]; CFF167 18.3m [Deliver:SM-B3I]; CFF404 18.3m [Deliver:SM-B3I]; CFF753 18.3m [Deliver:SM-B3I]; CFF670 18.3m [Deliver:SM-B3I]; CFF785 18.3m [Deliver:SM-B3I]; CFF683 18.3m [Deliver:SM-A6I]; CFF361 18.3m [Deliver:SM-A6I]; CFF444 18.3m [Deliver:SM-A6I]; CFF410 18.3m [Deliver:SM-A6I]; CFF216 18.3m [Deliver:SM-A6I]] space [SM-A6I 136m; SM-B3I 42m; HB-D6O 554m; HB-E10O 375m]";

    [Fact]
    public void FullDestinationIsPlannedWithWarning()
    {
        var (consist, waiting, cars, space) = Parse(FullDestinationInput);

        var plan = ShuntingPlanner.Solve(consist, waiting, cars, 150000, null, CancellationToken.None, space);

        Assert.Null(plan.Error);
        Assert.Equal(new[] { "SM-B3I has 42m free space. Space needed: 201m." },
            plan.Warnings);
        // Both cuts picked up, each dropped on its own track.
        Assert.Equal("PickUp PickUp Drop Drop", string.Join(" ", plan.Moves.Select(m => m.Kind)));
    }

    // Shunting load jobs at Military Fields, all loaded at MF-C1L, 40 cars on seven tracks.
    private const string MilitaryLoadJobsInput =
        "consist [] waiting [MF-B1S: CFF165 CFF731 CBX897 CBX590 CBX874 CVT059 CVT859 CVT634 CVT946 CBX839 CBX480; MF-B2O: CFF097 CFF540 CFF109; MF-B5O: CFF921 CFF391 CFF055; MF-C1L: CFF218 CFF691 CFF550; MF-B4O: CFF806 CFF585 CFF488 CFF562 CFF140 CFF409 CFF045 CFF697 CFF582; MF-B6S: CFF805 CFF758 CFF240 CFF180 CFF285 CFF511; MF-C2S: CFF394 CBX646 CFF643 CFF022 CFF399] cars [CFF165 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF731 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CBX897 14.4m [Serve:MF-C1L Deliver:MF-C1L]; CBX590 14.4m [Serve:MF-C1L Deliver:MF-C1L]; CBX874 14.4m [Serve:MF-C1L Deliver:MF-C1L]; CVT059 18.4m [Serve:MF-C1L Deliver:MF-C1L]; CVT859 18.4m [Serve:MF-C1L Deliver:MF-C1L]; CVT634 18.4m [Serve:MF-C1L Deliver:MF-C1L]; CVT946 18.4m [Serve:MF-C1L Deliver:MF-C1L]; CFF097 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF540 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF109 18.3m [Serve:MF-C1L Deliver:MF-B1S]; CFF921 18.3m [Serve:MF-C1L Deliver:MF-B1S]; CFF391 18.3m [Serve:MF-C1L Deliver:MF-B1S]; CFF055 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF218 18.3m [Serve:MF-C1L Deliver:MF-B1S]; CFF691 18.3m [Serve:MF-C1L Deliver:MF-B1S]; CFF550 18.3m [Serve:MF-C1L Deliver:MF-B6S]; CFF806 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF585 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF488 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF562 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF140 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF409 18.3m [Serve:MF-C1L Deliver:MF-B6S]; CFF045 18.3m [Serve:MF-C1L Deliver:MF-B6S]; CFF697 18.3m [Serve:MF-C1L Deliver:MF-C2S]; CFF582 18.3m [Serve:MF-C1L Deliver:MF-B1S]; CFF805 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF758 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF240 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF180 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF285 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF511 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF394 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CBX646 14.4m [Serve:MF-C1L Deliver:MF-C1L]; CFF643 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF022 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CFF399 18.3m [Serve:MF-C1L Deliver:MF-C1L]; CBX839 14.4m [Serve:MF-C1L Deliver:MF-C1L]; CBX480 14.4m [Serve:MF-C1L Deliver:MF-C1L]] space [MF-B4O 229m; MF-B1S 230m; MF-B6S 161m; MF-B2O 173m; MF-C2S 264m; MF-C1L 295m; MF-B5O 160m] start [#Y-#S-504-#T] own places [#Y-#S-504-#T]";

    [Fact]
    public void MilitaryLoadJobs()
    {
        var (consist, waiting, cars, space) = Parse(MilitaryLoadJobsInput);
        // The line was logged before parking and without jobs, so park as the game input would, one job per pickup track.
        var trackOf = waiting.SelectMany(w => w.Value.Select(id => (id, track: w.Key))).ToDictionary(p => p.id, p => p.track);
        foreach (var car in cars)
            car.Job = trackOf[car.Id];
        var notes = ParkTracks.Assign(cars.Select(c => new ParkTracks.JobCar { Job = trackOf[c.Id], Loaded = true, Car = c }).ToList(), space,
            waiting.Keys);
        Assert.Equal(new[] { ParkTracks.ParkedNote }, notes);
        Assert.DoesNotContain(cars, c => c.Targets[c.Targets.Count - 1].Track == "MF-C1L");
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = ShuntingPlanner.Solve(consist, waiting, cars, 150000, null, CancellationToken.None, space);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        AssertPlanWorks(consist, waiting, cars, plan);
        // The line lists cars by job, read here as their order on the track, so only a working plan is checked.
    }

    /// <summary>
    /// Replays the plan: pulls take the cars nearest the coupling end, drops come off the train end, and every job car ends
    /// on its last target track.
    /// </summary>
    private static void AssertPlanWorks(List<string> consist, Dictionary<string, List<string>> waiting, List<ShuntingPlanner.Car> cars,
        ShuntingPlanner.Plan plan)
    {
        var train = consist.ToList();
        var tracks = waiting.ToDictionary(p => p.Key, p => p.Value.ToList());
        foreach (var move in plan.Moves)
        {
            if (!tracks.TryGetValue(move.Track, out var track))
                tracks[move.Track] = track = new List<string>();
            if (move.Kind == ShuntingPlanner.MoveKind.PickUp)
            {
                Assert.Equal(move.Cars, track.Take(move.Cars.Count));
                track.RemoveRange(0, move.Cars.Count);
                train.AddRange(move.Cars);
            }
            else if (move.Kind == ShuntingPlanner.MoveKind.Drop)
            {
                Assert.Equal(move.Cars, train.Skip(train.Count - move.Cars.Count));
                train.RemoveRange(train.Count - move.Cars.Count, move.Cars.Count);
                track.InsertRange(0, move.Cars);
            }
        }
        foreach (var car in cars.Where(c => c.Targets.Count > 0))
            Assert.Contains(car.Id, tracks[car.Targets[car.Targets.Count - 1].Track]);
        // Cars of no job are back where they stood.
        foreach (var pair in waiting)
            foreach (string id in pair.Value.Where(id => cars.Any(c => c.Id == id && c.Targets.Count == 0)))
                Assert.Contains(id, tracks[pair.Key]);
        Assert.All(train, id => Assert.Empty(cars.First(c => c.Id == id).Targets));
    }

    // The Farm again, logged with track order: cars of no job stand on FM-B6O and FM-B5O, and both loco sides are planned.
    private const string FarmOrderedInput =
        "consist [] waiting [FM-B6O: CBK303 CBK184 CBK191 CBK881 CBK503 CBK133 CBK222; FM-B3S: CBK767 CBK316 CBK656 CBK085 CBK770 CBK720 CBK254 CBK183 CBK573 CBK236 CBK709 CBK557 CBK022 CBK816 CBK109 CBK280 CBK809 CBK628 CBK565 CBK961 CBK063 CBK405; FM-B5O: CBK771 CRF149 CRF375 CFD443; FM-A2S: CBK519 CBK077 CBK546 CBK165 CBK802 CBK256 CBK685 CBK176 CBK880 CBK815 CBK062 CBK520 CBK912 CBX843 CRF366 CRF898 CRF253 CRF885 CBK675 CBK174 CBK637; FM-B1S: CBX640 CBX539 CBX835 CRF019 CRF998] cars [CBX640@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#1 Deliver:FM-A2S]; CBX539@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#1 Deliver:FM-A2S]; CBX835@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#2 Deliver:FM-A2S]; CRF019@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#3 Deliver:FM-A2S]; CRF998@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#3 Deliver:FM-A2S]; CRF885@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CRF253@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CRF898@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CRF366@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CBX843@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#2 Deliver:FM-B5O]; CBK637@FM-SL-25 15.4m [Serve:FM-A1L:FM-SL-25#1 Deliver:FM-A2S]; CBK174@FM-SL-25 15.4m [Serve:FM-A1L:FM-SL-25#1 Deliver:FM-A2S]; CBK675@FM-SL-25 15.4m [Serve:FM-A1L:FM-SL-25#1 Deliver:FM-A2S]; CBK519@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B6O]; CBK077@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B6O]; CBK546@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B6O]; CBK165@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B6O]; CBK802@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B6O]; CBK256@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B6O]; CBK685@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK176@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK880@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK815@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK062@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK520@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK912@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B6O]; CBK767@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK316@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK656@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK085@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK770@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK720@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK254@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK183@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK573@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK236@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK709@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK557@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK022@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK816@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-B5O]; CBK109@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK280@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK809@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK628@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK565@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK961@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK063@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK405@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-A2S]; CBK303 15.4m []; CBK184 15.4m []; CBK191 15.4m []; CBK881 15.4m []; CBK503 15.4m []; CBK133 15.4m []; CBK222 15.4m []; CBK771 15.4m []; CRF149 14.4m []; CRF375 14.4m []; CFD443 11.2m []] space [FM-B6O 311m; FM-B3S 383m; FM-B5O 377m; FM-A2S 378m; FM-A3L 635m; FM-A1L 379m; FM-B1S 311m] closed [] otherclosed [] start [#Y-#S-993-#T] own places [#Y-#S-993-#T]";

    [Fact]
    public void FarmOrdered()
    {
        var (consist, waiting, cars, _) = Parse(FarmOrderedInput);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = SolveLikeTheTablet(FarmOrderedInput, 1000000);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        if (plan.OtherSide)
            waiting = waiting.ToDictionary(p => p.Key, p => Enumerable.Reverse(p.Value).ToList());
        AssertPlanWorks(consist, waiting, cars, plan);
        Assert.True(plan.ProvenOptimal);
        Assert.Equal(10, plan.Moves.Count);
        // SL-06 goes to FM-B6O right after loading, before more cars are coupled.
        int stored = plan.Moves.FindIndex(m => m.Kind == ShuntingPlanner.MoveKind.Drop && m.Cars.Contains("CBK519"));
        int loaded = plan.Moves.FindIndex(m => m.Kind == ShuntingPlanner.MoveKind.Serve && m.Cars.Contains("CBK519"));
        Assert.DoesNotContain(plan.Moves.Skip(loaded).Take(stored - loaded), m => m.Kind == ShuntingPlanner.MoveKind.PickUp);
    }

    // The Farm with other follow-up jobs: cars go back onto FM-B3S and FM-A2S, the tracks they are fetched from.
    private const string FarmBackOntoPickupsInput =
        "consist [] waiting [FM-B6O: CBK303 CBK184 CBK191 CBK881 CBK503 CBK133 CBK222; FM-B3S: CBK767 CBK316 CBK656 CBK085 CBK770 CBK720 CBK254 CBK183 CBK573 CBK236 CBK709 CBK557 CBK022 CBK816 CBK109 CBK280 CBK809 CBK628 CBK565 CBK961 CBK063 CBK405; FM-B5O: CBK771 CRF149 CRF375 CFD443; FM-A2S: CBK519 CBK077 CBK546 CBK165 CBK802 CBK256 CBK685 CBK176 CBK880 CBK815 CBK062 CBK520 CBK912 CBX843 CRF366 CRF898 CRF253 CRF885 CBK675 CBK174 CBK637; FM-B1S: CBX640 CBX539 CBX835 CRF019 CRF998] cars [CBX640@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#1 Deliver:FM-B6O]; CBX539@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#1 Deliver:FM-B6O]; CBX835@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#2 Deliver:FM-B6O]; CRF019@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#3 Deliver:FM-B6O]; CRF998@FM-SL-59 14.4m [Serve:FM-A1L:FM-SL-59#3 Deliver:FM-B6O]; CRF885@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CRF253@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CRF898@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CRF366@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#1 Deliver:FM-B5O]; CBX843@FM-SL-38 14.4m [Serve:FM-A1L:FM-SL-38#2 Deliver:FM-B5O]; CBK637@FM-SL-25 15.4m [Serve:FM-A1L:FM-SL-25#1 Deliver:FM-B5O]; CBK174@FM-SL-25 15.4m [Serve:FM-A1L:FM-SL-25#1 Deliver:FM-B5O]; CBK675@FM-SL-25 15.4m [Serve:FM-A1L:FM-SL-25#1 Deliver:FM-B5O]; CBK519@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B3S]; CBK077@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B3S]; CBK546@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B3S]; CBK165@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B3S]; CBK802@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B3S]; CBK256@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#1 Deliver:FM-B3S]; CBK685@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK176@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK880@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK815@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK062@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK520@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK912@FM-SL-06 15.4m [Serve:FM-A1L:FM-SL-06#2 Deliver:FM-B3S]; CBK767@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK316@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK656@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK085@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK770@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK720@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK254@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK183@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK573@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK236@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK709@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK557@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK022@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK816@FM-SL-96 15.4m [Serve:FM-A3L:FM-SL-96#1 Deliver:FM-A2S]; CBK109@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK280@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK809@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK628@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK565@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK961@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK063@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK405@FM-SL-67 15.4m [Serve:FM-A1L:FM-SL-67#1 Deliver:FM-B5O]; CBK303 15.4m []; CBK184 15.4m []; CBK191 15.4m []; CBK881 15.4m []; CBK503 15.4m []; CBK133 15.4m []; CBK222 15.4m []; CBK771 15.4m []; CRF149 14.4m []; CRF375 14.4m []; CFD443 11.2m []] space [FM-B6O 281m; FM-B3S 353m; FM-B5O 347m; FM-A2S 332m; FM-A3L 605m; FM-A1L 349m; FM-B1S 281m] closed [] otherclosed [] start [FM] own places []";

    [Fact]
    public void FarmBackOntoPickups()
    {
        var (consist, waiting, cars, _) = Parse(FarmBackOntoPickupsInput);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = SolveLikeTheTablet(FarmBackOntoPickupsInput, 1000000);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        if (plan.OtherSide)
            waiting = waiting.ToDictionary(p => p.Key, p => Enumerable.Reverse(p.Value).ToList());
        AssertPlanWorks(consist, waiting, cars, plan);
        Assert.True(plan.ProvenOptimal);
        // SL-96 is loaded right after it is left on its warehouse track, not when the train comes back for it.
        int left = plan.Moves.FindIndex(m => m.Kind == ShuntingPlanner.MoveKind.Drop && m.Track == "FM-A3L");
        if (left >= 0)
            Assert.Equal(ShuntingPlanner.MoveKind.Serve, plan.Moves[left + 1].Kind);
    }

    // City West planned from the Farm: Persistent Jobs suspended the cars, and CW-A1S faces the other way.
    private const string CityWestRemoteInput =
        "consist [] waiting [CW-A3S: CFF730 CFF266 CFF513 CFF471 CFF080 CFF838 CFF244 CFF936 CFF133 CFF377 CFF844 CFF824 CFF037; CW-A1S: CFF313 CFF049; CW-C4S: CFF856 CFF419 CFF845 CFF072 CFF189 CFF967 CFF115 CFF343 CFF871] cars [CFF080@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF838@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF244@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF936@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF133@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF377@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF844@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF313@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF049@CW-SL-28 18.3m [Serve:CW-C6L:CW-SL-28#2 Deliver:CW-C4S]; CFF824@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF037@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF115@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF967@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF189@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF072@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF845@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF419@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF856@CW-SL-40 18.3m [Serve:CW-C6L:CW-SL-40#2 Deliver:CW-A3S]; CFF730@CW-SL-90 18.3m [Serve:CW-C6L:CW-SL-90#2 Deliver:CW-C3I]; CFF266@CW-SL-90 18.3m [Serve:CW-C6L:CW-SL-90#2 Deliver:CW-C3I]; CFF513@CW-SL-90 18.3m [Serve:CW-C6L:CW-SL-90#2 Deliver:CW-C3I]; CFF471@CW-SL-90 18.3m [Serve:CW-C6L:CW-SL-90#2 Deliver:CW-C3I]; CFF871@CW-SL-90 18.3m [Serve:CW-C6L:CW-SL-90#2 Deliver:CW-C3I]; CFF343@CW-SL-90 18.3m [Serve:CW-C6L:CW-SL-90#2 Deliver:CW-C3I]] space [CW-A3S 213m; CW-C3I 252m; CW-C6L 365m; CW-A1S 56m; CW-C4S 181m] closed [] otherclosed [] otherwaiting [CW-A3S: CFF730 CFF266 CFF513 CFF471 CFF080 CFF838 CFF244 CFF936 CFF133 CFF377 CFF844 CFF824 CFF037; CW-A1S: CFF313 CFF049; CW-C4S: CFF856 CFF419 CFF845 CFF072 CFF189 CFF967 CFF115 CFF343 CFF871] start [FM] own places []";

    [Fact]
    public void CityWestRemote()
    {
        var (consist, waiting, cars, _) = Parse(CityWestRemoteInput);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = SolveLikeTheTablet(CityWestRemoteInput, 1000000);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        if (plan.OtherSide)
            waiting = Tracks(CityWestRemoteInput, "otherwaiting");
        AssertPlanWorks(consist, waiting, cars, plan);
    }

    // Food Factory planned from the Farm with suspended cars, among them 24 cars of no job on FF-C5O and FF-C3O.
    private const string FoodFactoryRemoteInput =
        "consist [] waiting [FF-C5O: CRF121 CRF950 CFF019 CFF157 CFF169 CFF709 CFF310 CFF171 CFF437 CFF608 CBX240 CBX277 CBX253 CBX354 CBX169 CBX869 CBX700; FF-A1S: CFF904 CFF684 CFF054; FF-C9S: CFF222 CFF373 CGS267 CGS532; FF-C1S: CFF276 CGS276 CGS839 CGS360; FF-C3O: CBK327 CBK390 CBK357 CBK618 CBK498 CBK308 CBK182; FF-D4S: CFF861 CRF120 CRF468 CRF848; FF-C6I: CFF317 CFF905 CFF261 CFF001 CFF998 CFF235 CFF940 CFF789 CFF682 CFF823 CFF384 CFF480 CFF558 CFF362 CFF725 CFF114 CFF070 CFF790 CFF460 CFF965; FF-D3S: CGS683 CGS163 CGS346 CGS168 CGS410] cars [CGS360@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS839@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS276@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS532@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS267@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS410@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS168@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS346@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS163@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS683@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CRF848@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C5O]; CRF468@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C5O]; CRF120@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C5O]; CFF861@FF-SL-55 18.3m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C5O]; CFF904@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C9S]; CFF684@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C9S]; CFF054@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C9S]; CFF276@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C9S]; CFF373@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C9S]; CFF222@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C9S]; CFF965@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-C1S]; CFF460@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-C1S]; CFF790@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-C1S]; CFF070@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-C1S]; CFF114@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-C1S]; CFF725@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-C1S]; CFF362@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-C1S]; CFF558@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF480@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF384@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF823@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF682@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF789@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF940@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#1 Deliver:FF-C3O]; CFF235@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#1 Deliver:FF-C3O]; CFF998@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF001@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF261@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF905@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF317@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CRF121 14.4m []; CRF950 14.4m []; CFF019 18.3m []; CFF157 18.3m []; CFF169 18.3m []; CFF709 18.3m []; CFF310 18.3m []; CFF171 18.3m []; CFF437 18.3m []; CFF608 18.3m []; CBX240 14.4m []; CBX277 14.4m []; CBX253 14.4m []; CBX354 14.4m []; CBX169 14.4m []; CBX869 14.4m []; CBX700 14.4m []; CBK327 13.6m []; CBK390 13.6m []; CBK357 13.6m []; CBK618 13.6m []; CBK498 13.6m []; CBK308 13.6m []; CBK182 13.6m []] space [FF-C5O 100m; FF-A1S 78m; FF-D1L 234m; FF-C9S 156m; FF-C1S 160m; FF-C3O 189m; FF-D4S 104m; FF-C6I -23m; FF-D3S 90m; FF-C4I 350m] closed [] otherclosed [] otherwaiting [FF-C5O: CRF121 CRF950 CFF019 CFF157 CFF169 CFF709 CFF310 CFF171 CFF437 CFF608 CBX240 CBX277 CBX253 CBX354 CBX169 CBX869 CBX700; FF-A1S: CFF904 CFF684 CFF054; FF-C9S: CFF222 CFF373 CGS267 CGS532; FF-C1S: CFF276 CGS276 CGS839 CGS360; FF-C3O: CBK327 CBK390 CBK357 CBK618 CBK498 CBK308 CBK182; FF-D4S: CFF861 CRF120 CRF468 CRF848; FF-C6I: CFF317 CFF905 CFF261 CFF001 CFF998 CFF235 CFF940 CFF789 CFF682 CFF823 CFF384 CFF480 CFF558 CFF362 CFF725 CFF114 CFF070 CFF790 CFF460 CFF965; FF-D3S: CGS683 CGS163 CGS346 CGS168 CGS410] start [FM] own places []";

    [Fact]
    public void FoodFactoryRemote()
    {
        var (consist, waiting, cars, space) = Parse(FoodFactoryRemoteInput);
        // Logged when the space left out suspended cars as if they stayed. They are in the plan, so their room is free.
        var length = cars.ToDictionary(c => c.Id, c => c.Length);
        foreach (var pair in waiting)
            space[pair.Key] += pair.Value.Sum(id => length[id]);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = ShuntingPlanner.SolveEitherSide(consist, waiting, cars, 1000000, null, CancellationToken.None, space, null,
            new List<string>(), new List<string>(), Tracks(FoodFactoryRemoteInput, "otherwaiting"));

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        Assert.Empty(plan.Warnings);
        if (plan.OtherSide)
            waiting = Tracks(FoodFactoryRemoteInput, "otherwaiting");
        AssertPlanWorks(consist, waiting, cars, plan);
    }

    // Food Factory again, logged with the fixed space: 41 cars to load at FF-D1L, which holds 234 m.
    private const string FoodFactoryInput =
        "consist [] waiting [FF-C5O: CRF121 CRF950 CFF019 CFF157 CFF169 CFF709 CFF310 CFF171 CFF437 CFF608 CBX240 CBX277 CBX253 CBX354 CBX169 CBX869 CBX700; FF-A1S: CFF904 CFF684 CFF054; FF-C9S: CFF222 CFF373 CGS267 CGS532; FF-C1S: CFF276 CGS276 CGS839 CGS360; FF-C3O: CBK327 CBK390 CBK357 CBK618 CBK498 CBK308 CBK182; FF-D4S: CFF861 CRF120 CRF468 CRF848; FF-C6I: CFF317 CFF905 CFF261 CFF001 CFF998 CFF235 CFF940 CFF789 CFF682 CFF823 CFF384 CFF480 CFF558 CFF362 CFF725 CFF114 CFF070 CFF790 CFF460 CFF965; FF-D3S: CGS683 CGS163 CGS346 CGS168 CGS410] cars [CGS360@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS839@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS276@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS532@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS267@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS410@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS168@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS346@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS163@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS683@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CRF848@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CRF468@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CRF120@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CFF861@FF-SL-55 18.3m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CFF904@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF684@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF054@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF276@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF373@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF222@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF965@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-D4S]; CFF460@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-D4S]; CFF790@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-D4S]; CFF070@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D4S]; CFF114@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D4S]; CFF725@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D4S]; CFF362@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D4S]; CFF558@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF480@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF384@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF823@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF682@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF789@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF940@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#1 Deliver:FF-C3O]; CFF235@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#1 Deliver:FF-C3O]; CFF998@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF001@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF261@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF905@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF317@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CRF121 14.4m []; CRF950 14.4m []; CFF019 18.3m []; CFF157 18.3m []; CFF169 18.3m []; CFF709 18.3m []; CFF310 18.3m []; CFF171 18.3m []; CFF437 18.3m []; CFF608 18.3m []; CBX240 14.4m []; CBX277 14.4m []; CBX253 14.4m []; CBX354 14.4m []; CBX169 14.4m []; CBX869 14.4m []; CBX700 14.4m []; CBK327 13.6m []; CBK390 13.6m []; CBK357 13.6m []; CBK618 13.6m []; CBK498 13.6m []; CBK308 13.6m []; CBK182 13.6m []] space [FF-C5O 387m; FF-A1S 135m; FF-D1L 234m; FF-C9S 225m; FF-C1S 223m; FF-C3O 289m; FF-D4S 168m; FF-C6I 356m; FF-D3S 168m; FF-C4I 350m] closed [] otherclosed [] otherwaiting [FF-C5O: CRF121 CRF950 CFF019 CFF157 CFF169 CFF709 CFF310 CFF171 CFF437 CFF608 CBX240 CBX277 CBX253 CBX354 CBX169 CBX869 CBX700; FF-A1S: CFF904 CFF684 CFF054; FF-C9S: CFF222 CFF373 CGS267 CGS532; FF-C1S: CFF276 CGS276 CGS839 CGS360; FF-C3O: CBK327 CBK390 CBK357 CBK618 CBK498 CBK308 CBK182; FF-D4S: CFF861 CRF120 CRF468 CRF848; FF-C6I: CFF317 CFF905 CFF261 CFF001 CFF998 CFF235 CFF940 CFF789 CFF682 CFF823 CFF384 CFF480 CFF558 CFF362 CFF725 CFF114 CFF070 CFF790 CFF460 CFF965; FF-D3S: CGS683 CGS163 CGS346 CGS168 CGS410] start [FM] own places []";

    [Fact]
    public void FoodFactory()
    {
        var (consist, waiting, cars, _) = Parse(FoodFactoryInput);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var plan = SolveLikeTheTablet(FoodFactoryInput, 1000000);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        Assert.Empty(plan.Warnings);
        if (plan.OtherSide)
            waiting = Tracks(FoodFactoryInput, "otherwaiting");
        AssertPlanWorks(consist, waiting, cars, plan);
    }

    // Military Fields with five load jobs at MF-C1L, logged with track order.
    private const string MilitaryOrderedInput =
        "consist [] waiting [MF-B1S: CFF671 CFF765 CFF390 CFF544 CFF864 CFF504 CFF139 CFF800; MF-B6S: CFF426 CFF727 CFF314 CFF091; MF-B2O: CVT589 CVT955 CVT725; MF-C2S: CFF424 CFF737 CFF734 CFF888 CFF177 CFF311 CFF170 CFF569 CFF156 CFF348 CFF706] cars [CFF569@MF-SL-57 18.3m [Serve:MF-C1L:MF-SL-57#1 Deliver:MF-B1S]; CFF170@MF-SL-57 18.3m [Serve:MF-C1L:MF-SL-57#1 Deliver:MF-B1S]; CFF311@MF-SL-57 18.3m [Serve:MF-C1L:MF-SL-57#1 Deliver:MF-B1S]; CFF177@MF-SL-57 18.3m [Serve:MF-C1L:MF-SL-57#1 Deliver:MF-B1S]; CFF800@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#1 Deliver:MF-C2S]; CFF139@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#1 Deliver:MF-C2S]; CFF504@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#2 Deliver:MF-C2S]; CFF864@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#2 Deliver:MF-C2S]; CFF544@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#2 Deliver:MF-C2S]; CFF390@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#2 Deliver:MF-C2S]; CFF765@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#2 Deliver:MF-C2S]; CFF671@MF-SL-39 18.3m [Serve:MF-C1L:MF-SL-39#2 Deliver:MF-C2S]; CFF706@MF-SL-21 18.3m [Serve:MF-C1L:MF-SL-21#1 Deliver:MF-B2O]; CFF348@MF-SL-21 18.3m [Serve:MF-C1L:MF-SL-21#1 Deliver:MF-B2O]; CFF156@MF-SL-21 18.3m [Serve:MF-C1L:MF-SL-21#1 Deliver:MF-B2O]; CFF091@MF-SL-11 18.3m [Serve:MF-C1L:MF-SL-11#1 Deliver:MF-C2S]; CFF314@MF-SL-11 18.3m [Serve:MF-C1L:MF-SL-11#1 Deliver:MF-C2S]; CFF727@MF-SL-11 18.3m [Serve:MF-C1L:MF-SL-11#1 Deliver:MF-C2S]; CFF426@MF-SL-11 18.3m [Serve:MF-C1L:MF-SL-11#1 Deliver:MF-C2S]; CFF888@MF-SL-78 18.3m [Serve:MF-C1L:MF-SL-78#1 Deliver:MF-B2O]; CFF734@MF-SL-78 18.3m [Serve:MF-C1L:MF-SL-78#1 Deliver:MF-B2O]; CFF737@MF-SL-78 18.3m [Serve:MF-C1L:MF-SL-78#1 Deliver:MF-B2O]; CFF424@MF-SL-78 18.3m [Serve:MF-C1L:MF-SL-78#1 Deliver:MF-B2O]; CVT589 18.4m []; CVT955 18.4m []; CVT725 18.4m []] space [MF-B1S 194m; MF-B6S 128m; MF-B2O 195m; MF-C2S 229m; MF-C1L 264m] closed [] otherclosed [] otherwaiting [MF-B1S: CFF671 CFF765 CFF390 CFF544 CFF864 CFF504 CFF139 CFF800; MF-B6S: CFF426 CFF727 CFF314 CFF091; MF-B2O: CVT589 CVT955 CVT725; MF-C2S: CFF424 CFF737 CFF734 CFF888 CFF177 CFF311 CFF170 CFF569 CFF156 CFF348 CFF706] start [FM] own places []";

    [Fact]
    public void MilitaryOrdered()
    {
        var (consist, waiting, cars, _) = Parse(MilitaryOrderedInput);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // Logged before through tracks were; MF-C1L is open at both ends.
        var plan = SolveLikeTheTablet(MilitaryOrderedInput + " through [MF-C1L]", 1000000);

        _output.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s, optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        AssertPlanWorks(consist, waiting, cars, plan);
        // MF-C1L can't hold all 23 cars, but the train pushes on through it and loads the rest right away.
        int first = plan.Moves.FindIndex(m => m.Kind == ShuntingPlanner.MoveKind.Serve);
        Assert.Equal(ShuntingPlanner.MoveKind.Serve, plan.Moves[first + 1].Kind);
        Assert.True(plan.Moves[first + 1].PushThrough);
    }

    // Food Factory with seven load jobs at FF-D1L. FF-C9S and FF-C1S each hold cars of FF-SL-68 and FF-SL-71.
    private const string FoodFactorySevenInput =
        "consist [] waiting [FF-C5O: CRF121 CRF950 CFF019 CFF157 CFF169 CFF709 CFF310 CFF171 CFF437 CFF608 CBX240 CBX277 CBX253 CBX354 CBX169 CBX869 CBX700; FF-A1S: CFF904 CFF684 CFF054; FF-D2I: CBK771 CRF149 CRF375 CFD443; FF-C9S: CFF222 CFF373 CGS267 CGS532; FF-C1S: CFF276 CGS276 CGS839 CGS360; FF-C3O: CBK327 CBK390 CBK357 CBK618 CBK498 CBK308 CBK182; FF-D4S: CFF861 CRF120 CRF468 CRF848; FF-C6I: CFF317 CFF905 CFF261 CFF001 CFF998 CFF235 CFF940 CFF789 CFF682 CFF823 CFF384 CFF480 CFF558 CFF362 CFF725 CFF114 CFF070 CFF790 CFF460 CFF965; FF-D3S: CGS683 CGS163 CGS346 CGS168 CGS410] cars [CFF965@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-D3S]; CFF460@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-D3S]; CFF790@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#1 Deliver:FF-D3S]; CFF070@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D3S]; CFF114@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D3S]; CFF725@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D3S]; CFF362@FF-SL-35 18.3m [Serve:FF-D1L:FF-SL-35#2 Deliver:FF-D3S]; CBK771@FF-SU-70 15.4m [Serve:FF-D1L:FF-SU-70#1 Deliver:FF-D4S]; CRF149@FF-SU-70 14.4m [Serve:FF-D1L:FF-SU-70#2 Deliver:FF-D4S]; CRF375@FF-SU-70 14.4m [Serve:FF-D1L:FF-SU-70#2 Deliver:FF-D4S]; CFD443@FF-SU-70 11.2m [Serve:FF-D1L:FF-SU-70#3 Deliver:FF-D4S]; CGS360@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS839@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS276@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS532@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS267@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS410@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS168@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS346@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS163@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CGS683@FF-SL-68 14.8m [Serve:FF-D1L:FF-SL-68#3 Deliver:FF-C4I]; CFF940@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#1 Deliver:FF-C3O]; CFF235@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#1 Deliver:FF-C3O]; CFF998@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF001@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF261@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF905@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF317@FF-SL-43 18.3m [Serve:FF-D1L:FF-SL-43#2 Deliver:FF-C3O]; CFF904@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF684@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF054@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF276@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF373@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CFF222@FF-SL-71 18.3m [Serve:FF-D1L:FF-SL-71#3 Deliver:FF-C5O]; CRF848@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CRF468@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CRF120@FF-SL-55 14.4m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CFF861@FF-SL-55 18.3m [Serve:FF-D1L:FF-SL-55#1 Deliver:FF-C3O]; CFF558@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF480@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF384@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#1 Deliver:FF-C4I]; CFF823@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF682@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CFF789@FF-SL-27 18.3m [Serve:FF-D1L:FF-SL-27#2 Deliver:FF-C4I]; CRF121 14.4m []; CRF950 14.4m []; CFF019 18.3m []; CFF157 18.3m []; CFF169 18.3m []; CFF709 18.3m []; CFF310 18.3m []; CFF171 18.3m []; CFF437 18.3m []; CFF608 18.3m []; CBX240 14.4m []; CBX277 14.4m []; CBX253 14.4m []; CBX354 14.4m []; CBX169 14.4m []; CBX869 14.4m []; CBX700 14.4m []; CBK327 13.6m []; CBK390 13.6m []; CBK357 13.6m []; CBK618 13.6m []; CBK498 13.6m []; CBK308 13.6m []; CBK182 13.6m []] space [FF-C5O 387m; FF-A1S 135m; FF-D2I 187m; FF-D1L 234m; FF-C9S 225m; FF-C1S 225m; FF-C3O 289m; FF-D4S 168m; FF-C6I 356m; FF-D3S 168m; FF-C4I 350m] closed [] otherclosed [FF-A1S] otherwaiting [FF-C5O: CBX700 CBX869 CBX169 CBX354 CBX253 CBX277 CBX240 CFF608 CFF437 CFF171 CFF310 CFF709 CFF169 CFF157 CFF019 CRF950 CRF121; FF-A1S: CFF054 CFF684 CFF904; FF-D2I: CFD443 CRF375 CRF149 CBK771; FF-C9S: CGS532 CGS267 CFF373 CFF222; FF-C1S: CGS360 CGS839 CGS276 CFF276; FF-C3O: CBK182 CBK308 CBK498 CBK618 CBK357 CBK390 CBK327; FF-D4S: CRF848 CRF468 CRF120 CFF861; FF-C6I: CFF965 CFF460 CFF790 CFF070 CFF114 CFF725 CFF362 CFF558 CFF480 CFF384 CFF823 CFF682 CFF789 CFF940 CFF235 CFF998 CFF001 CFF261 CFF905 CFF317; FF-D3S: CGS410 CGS168 CGS346 CGS163 CGS683] through [FF-C5O FF-D2I FF-D1L FF-C9S FF-C1S FF-C3O FF-D4S FF-C6I FF-D3S FF-C4I] start [FF] own places []";

    [Fact]
    public void FoodFactorySeven()
    {
        var (consist, waiting, cars, _) = Parse(FoodFactorySevenInput);

        var plan = SolveLikeTheTablet(FoodFactorySevenInput, 1000000);

        _output.WriteLine($"optimal {plan.ProvenOptimal}, other side {plan.OtherSide}, error {plan.Error}");
        foreach (string warning in plan.Warnings)
            _output.WriteLine("warning: " + warning);
        for (int i = 0; i < plan.Moves.Count; i++)
            _output.WriteLine($"{i + 1}. {plan.Moves[i].Kind} {plan.Moves[i].Track} {plan.Moves[i].Cars.Count}: {string.Join(" ", plan.Moves[i].Cars)}");
        Assert.Null(plan.Error);
        if (plan.OtherSide)
            waiting = Tracks(FoodFactorySevenInput, "otherwaiting");
        AssertPlanWorks(consist, waiting, cars, plan);
        // The train takes only the FF-SL-71 cars off the front of FF-C9S and FF-C1S, so they stay together.
        var sl71 = new HashSet<string>(cars.Where(c => c.Job == "FF-SL-71").Select(c => c.Id));
        Assert.Single(plan.Moves, m => m.Kind == ShuntingPlanner.MoveKind.Drop && m.Cars.Any(sl71.Contains));
    }

    /// <summary>
    /// Plans the line as the tablet does. Lines from before the track order have no closed sections and plan one side;
    /// their cars are listed by job, not in track order.
    /// </summary>
    private static ShuntingPlanner.Plan SolveLikeTheTablet(string line, int maxNodes)
    {
        var (consist, waiting, cars, space) = Parse(line);
        var closed = Words(line, "closed");
        return ShuntingPlanner.SolveEitherSide(consist, waiting, cars, maxNodes, null, CancellationToken.None, space, null,
            closed ?? new List<string>(), Words(line, "otherclosed"), Tracks(line, "otherwaiting"), Words(line, "through"));
    }

    /// <summary>Cars per track of a section like "waiting [A: X Y; B: Z]". Null when the line has no such section.</summary>
    private static Dictionary<string, List<string>> Tracks(string line, string name)
    {
        var section = Regex.Match(line, @"(?<!\w)" + name + @" \[(.*?)\](?= \w+ \[|$)");
        if (!section.Success) return null;
        var tracks = new Dictionary<string, List<string>>();
        foreach (string part in section.Groups[1].Value.Split(';').Where(p => p.Contains(":")))
        {
            var pieces = part.Split(':');
            tracks[pieces[0].Trim()] = pieces[1].Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return tracks;
    }

    /// <summary>Null when the line has no such section.</summary>
    private static List<string> Words(string line, string name)
    {
        var match = Regex.Match(line, @"(?<!\w)" + name + @" \[(.*?)\]");
        return match.Success ? match.Groups[1].Value.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries).ToList() : null;
    }

    private static (List<string>, Dictionary<string, List<string>>, List<ShuntingPlanner.Car>, Dictionary<string, float>) Parse(string line)
    {
        string Section(string name) => Regex.Match(line, name + @" \[(.*?)\](?= \w+ \[|$)").Groups[1].Value;

        var consist = Section("consist").Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries).ToList();
        var waiting = new Dictionary<string, List<string>>();
        foreach (string part in Section("waiting").Split(';').Where(p => p.Contains(":")))
        {
            var pieces = part.Split(':');
            waiting[pieces[0].Trim()] = pieces[1].Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        var cars = new List<ShuntingPlanner.Car>();
        foreach (Match m in Regex.Matches(Regex.Match(line, @"cars \[(.*)\] space").Groups[1].Value, @"(\S+) ([\d.]+)m \[([^\]]*)\]"))
        {
            var name = m.Groups[1].Value.Split('@');
            var car = new ShuntingPlanner.Car
            {
                Id = name[0], Job = name.Length > 1 ? name[1] : null, Length = float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            };
            foreach (string target in m.Groups[3].Value.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = target.Split(':');
                car.Targets.Add(new ShuntingPlanner.Target(
                    kv[0] == "Serve" ? ShuntingPlanner.TargetKind.Serve : ShuntingPlanner.TargetKind.Deliver, kv[1], kv.Length > 2 ? kv[2] : null));
            }
            cars.Add(car);
        }

        return (consist, waiting, cars, Space(line, "space"));
    }

    /// <summary>Null when the line has no such section.</summary>
    private static Dictionary<string, float> Space(string line, string name)
    {
        var section = Regex.Match(line, @"(?<!\w)" + name + @" \[(.*?)\]");
        if (!section.Success) return null;
        var space = new Dictionary<string, float>();
        foreach (Match m in Regex.Matches(section.Groups[1].Value, @"(\S+) (-?\d+)m"))
            space[m.Groups[1].Value] = float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return space;
    }
}
