namespace DVRAT
{
    /// <summary>IDs of the other mods the tablet reads, as pages name them in <c>requires</c> and bindings in <c>integrations.&lt;id&gt;</c>.</summary>
    public static class IntegrationIds
    {
        public const string CatenaryWE3 = "catenaryWE3";
        public const string CatenaryWire = "catenaryWire";
        public const string CatenaryCcl = "catenaryCcl";
        public const string DVSeasons = "dvSeasons";
        public const string JunctionMaintenance = "junctionMaintenance";
        public const string PassengerJobs = "passengerJobs";
        public const string PersistentJobs = "persistentJobs";
        public const string RealisticBrakes = "realisticBrakes";
        public const string RealisticFiring = "realisticFiring";
        public const string SolarGadgets = "solarGadgets";
        public const string TrackMaintenance = "trackMaintenance";
        public const string WE4U = "we4u";

        public static readonly string[] All =
        {
            CatenaryWE3, CatenaryWire, CatenaryCcl, DVSeasons, JunctionMaintenance, PassengerJobs,
            PersistentJobs, RealisticBrakes, RealisticFiring, SolarGadgets, TrackMaintenance, WE4U,
        };
    }
}
