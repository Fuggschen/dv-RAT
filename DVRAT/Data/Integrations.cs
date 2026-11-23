using System;
using System.Collections.Generic;
using System.Linq;

namespace DVRAT
{
    /// <summary>Every other mod the tablet reads, with its current state. Mods can be toggled at runtime, so states are read on each call.</summary>
    public static class Integrations
    {
        private static readonly (string Id, string Name, Func<IntegrationState> State)[] All =
        {
            (IntegrationIds.CatenaryWE3, "1500 V DC Catenary (2WE3)", () => CatenaryMods.WE3State),
            (IntegrationIds.CatenaryWire, "1500 V DC Catenary (wire)", () => CatenaryWires.State),
            (IntegrationIds.CatenaryCcl, "Catenary for CCL", () => CatenaryMods.CclState),
            (IntegrationIds.DVSeasons, "DVSeasons", () => DVSeasonsWeather.State),
            (IntegrationIds.JunctionMaintenance, "Junction Maintenance", () => JunctionDamage.State),
            (IntegrationIds.PassengerJobs, "Passenger Jobs", () => RuralStations.State),
            (IntegrationIds.PersistentJobs, "Persistent Jobs", () => SuspendedCars.State),
            (IntegrationIds.RealisticBrakes, "Realistic Brakes", () => RealisticBrakes.State),
            (IntegrationIds.RealisticFiring, "Realistic Firing", () => RealisticFiring.State),
            (IntegrationIds.SolarGadgets, "Solar Gadgets", () => SolarGadgetsPower.State),
            (IntegrationIds.TrackMaintenance, "Track Maintenance", () => TrackDamage.State),
            (IntegrationIds.WE4U, "WE-4U (traction battery)", () => WE4UBattery.State),
        };

        public static List<IntegrationStatus> Read() =>
            All.Select(i => new IntegrationStatus { Id = i.Id, Name = i.Name, State = i.State() }).ToList();

        /// <summary>Failed counts as not active: the mod runs, but the tablet cannot read it.</summary>
        public static bool IsActive(string id) =>
            All.Any(i => i.Id == id && i.State() == IntegrationState.Active);
    }
}
