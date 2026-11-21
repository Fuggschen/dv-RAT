using System.Collections.Generic;
using System.Linq;
using DVRAT;
using Xunit;
using static DVRAT.ShuntingPlanner;

public class ParkTracksTests
{
    private static ParkTracks.JobCar EndsAt(string id, string job, string track, bool loaded = true, float length = 20f) => new ParkTracks.JobCar
    {
        Job = job,
        Loaded = loaded,
        Car = new Car
        {
            Id = id,
            Length = length,
            Targets = { new Target(TargetKind.Serve, track, job), new Target(TargetKind.Deliver, track) },
        },
    };

    private static string LastTrack(ParkTracks.JobCar car) => car.Car.Targets[car.Car.Targets.Count - 1].Track;

    [Theory]
    [InlineData("MF-C1L", "L")]
    [InlineData("HB-E10O", "O")]
    [InlineData("#Y-#S-504-#T", "")]
    public void KindIsTheLetterAfterTheTrackNumber(string track, string kind) => Assert.Equal(kind, ParkTracks.KindOf(track));

    [Fact]
    public void LoadedCarsPreferAnOutputTrack()
    {
        var car = EndsAt("A1", "J1", "MF-C1L");

        var notes = ParkTracks.Assign(new[] { car }, new Dictionary<string, float> { ["MF-B1S"] = 500f, ["MF-B2O"] = 50f, ["MF-A1I"] = 500f });

        Assert.Equal("MF-B2O", LastTrack(car));
        Assert.Equal(new[] { ParkTracks.ParkedNote }, notes);
    }

    [Fact]
    public void StorageIsTheFallbackAndInputTheLastResort()
    {
        var first = EndsAt("A1", "J1", "MF-C1L", length: 100f);
        var second = EndsAt("B1", "J2", "MF-C1L", length: 100f);

        ParkTracks.Assign(new[] { first, second }, new Dictionary<string, float> { ["MF-B1S"] = 150f, ["MF-B2O"] = 50f, ["MF-A1I"] = 150f });

        Assert.Equal(new[] { "MF-A1I", "MF-B1S" }, new[] { LastTrack(first), LastTrack(second) }.OrderBy(t => t));
    }

    [Fact]
    public void UnloadedCarsPreferStorage()
    {
        var car = EndsAt("A1", "J1", "MF-C1L", loaded: false);

        ParkTracks.Assign(new[] { car }, new Dictionary<string, float> { ["MF-B1S"] = 50f, ["MF-B2O"] = 500f });

        Assert.Equal("MF-B1S", LastTrack(car));
    }

    [Fact]
    public void SameYardWinsOverMoreRoom()
    {
        var car = EndsAt("A1", "J1", "MF-C1L");

        ParkTracks.Assign(new[] { car }, new Dictionary<string, float> { ["MF-B2O"] = 500f, ["MF-C3O"] = 50f, ["HB-C3O"] = 900f });

        Assert.Equal("MF-C3O", LastTrack(car));
    }

    [Fact]
    public void TrackWithoutWaitingCarsWins()
    {
        var car = EndsAt("A1", "J1", "MF-C1L");

        ParkTracks.Assign(new[] { car }, new Dictionary<string, float> { ["MF-C2O"] = 500f, ["MF-B3O"] = 50f }, new[] { "MF-C2O" });

        Assert.Equal("MF-B3O", LastTrack(car));
    }

    [Fact]
    public void JobStaysTogetherAndOtherDeliveriesTakeRoom()
    {
        var cars = new[] { EndsAt("A1", "J1", "MF-C1L"), EndsAt("A2", "J1", "MF-C1L") };
        var other = new ParkTracks.JobCar { Job = "J2", Car = new Car { Id = "X", Length = 30f, Targets = { new Target(TargetKind.Deliver, "MF-B2O") } } };

        ParkTracks.Assign(cars.Append(other), new Dictionary<string, float> { ["MF-B2O"] = 60f, ["MF-B5O"] = 45f, ["MF-B1S"] = 100f });

        Assert.All(cars, c => Assert.Equal("MF-B5O", LastTrack(c)));
        Assert.Equal("MF-B2O", LastTrack(other));
    }

    private static ParkTracks.JobCar Next(ParkTracks.JobCar car, string track)
    {
        car.NextTrack = track;
        car.NextStation = ShuntingPlanner.PlaceOf(track).station;
        return car;
    }

    [Fact]
    public void JobsForTheSameNextTrackShareATrack()
    {
        var first = Next(EndsAt("A1", "J1", "MF-C1L"), "SM-B3I");
        var second = Next(EndsAt("B1", "J2", "MF-C1L"), "SM-B3I");

        // Each would get a track of its own by room alone.
        ParkTracks.Assign(new[] { first, second }, new Dictionary<string, float> { ["MF-B2O"] = 45f, ["MF-B5O"] = 45f });

        Assert.Equal(LastTrack(first), LastTrack(second));
    }

    [Fact]
    public void SameStationGoesTogetherOtherStationsApart()
    {
        var mill1 = Next(EndsAt("A1", "J1", "MF-C1L"), "SM-B3I");
        var mill2 = Next(EndsAt("B1", "J2", "MF-C1L"), "SM-A6I");
        var harbor = Next(EndsAt("C1", "J3", "MF-C1L"), "HB-D7L");

        ParkTracks.Assign(new[] { mill1, harbor, mill2 }, new Dictionary<string, float> { ["MF-B2O"] = 100f, ["MF-B5O"] = 100f });

        Assert.Equal(LastTrack(mill1), LastTrack(mill2));
        Assert.NotEqual(LastTrack(mill1), LastTrack(harbor));
    }

    [Fact]
    public void OtherStationsShareATrackOnlyWithoutAnother()
    {
        var mill = Next(EndsAt("A1", "J1", "MF-C1L"), "SM-B3I");
        var harbor = Next(EndsAt("C1", "J3", "MF-C1L"), "HB-D7L");

        ParkTracks.Assign(new[] { mill, harbor }, new Dictionary<string, float> { ["MF-B2O"] = 100f });

        Assert.Equal("MF-B2O", LastTrack(mill));
        Assert.Equal("MF-B2O", LastTrack(harbor));
    }

    [Fact]
    public void NoRoomLeavesTheCarsWithANote()
    {
        var car = EndsAt("A1", "J1", "MF-C1L");

        var notes = ParkTracks.Assign(new[] { car }, new Dictionary<string, float> { ["MF-B2O"] = 10f });

        Assert.Equal("MF-C1L", LastTrack(car));
        Assert.Single(notes);
    }

    [Fact]
    public void DeliveriesToOtherTracksAreLeftAlone()
    {
        var car = new ParkTracks.JobCar
        {
            Job = "J1",
            Car = new Car { Id = "A1", Targets = { new Target(TargetKind.Serve, "MF-C1L"), new Target(TargetKind.Deliver, "MF-B2O") } },
        };

        Assert.Empty(ParkTracks.Assign(new[] { car }, new Dictionary<string, float> { ["MF-B5O"] = 100f }));
        Assert.Equal("MF-B2O", LastTrack(car));
    }
}
