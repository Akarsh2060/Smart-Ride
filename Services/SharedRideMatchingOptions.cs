namespace SmartRide.Services
{
    /// <summary>
    /// Strongly-typed configuration for the Dynamic Shared Ride matching engine.
    /// Bind via: services.Configure&lt;SharedRideMatchingOptions&gt;(config.GetSection("SharedRideMatching"))
    ///
    /// All thresholds have safe production-grade defaults so the service works
    /// out-of-the-box even when the config section is absent.
    /// </summary>
    public sealed class SharedRideMatchingOptions
    {
        public const string SectionName = "SharedRideMatching";

        // ── Geometric compatibility gates ─────────────────────────────────────

        /// <summary>
        /// Maximum road-distance detour the driver may take to pick up a new
        /// passenger, expressed as a percentage of the anchor trip's total
        /// distance.  Default 25 % → a 20 km trip may have at most 5 km detour.
        /// </summary>
        public double MaxDetourPercent { get; set; } = 25.0;

        /// <summary>
        /// Maximum absolute detour in kilometres, applied as a hard cap after
        /// MaxDetourPercent.  Prevents large detours on long-haul trips.
        /// Default 6 km.
        /// </summary>
        public double MaxDetourKm { get; set; } = 6.0;

        /// <summary>
        /// Maximum extra minutes the anchor passenger may wait due to detour.
        /// Based on average urban speed of 30 km/h.  Default 8 minutes.
        /// </summary>
        public double MaxDetourMinutes { get; set; } = 8.0;

        /// <summary>
        /// Minimum route-overlap percentage between the two passengers' routes
        /// for a match to be considered at all.  Default 30 %.
        /// </summary>
        public double MinRouteOverlapPercent { get; set; } = 30.0;

        /// <summary>
        /// Maximum bearing difference (degrees) between the two passengers'
        /// direction-of-travel vectors.  Enforces "same travel direction".
        /// Default 60°.
        /// </summary>
        public double MaxBearingDifferenceDegrees { get; set; } = 60.0;

        /// <summary>
        /// Radius in kilometres within which a candidate pickup is considered
        /// "ahead of driver" rather than behind.  Pickups further than this
        /// behind the driver's current position are rejected.
        /// Default 0.5 km (driver may not have passed yet).
        /// </summary>
        public double DriverPassedPickupThresholdKm { get; set; } = 0.5;

        /// <summary>
        /// Maximum ETA in minutes to the candidate's pickup point, as seen from
        /// the driver's current position.  Assumes 30 km/h urban speed.
        /// Default 12 minutes.
        /// </summary>
        public double MaxPickupEtaMinutes { get; set; } = 12.0;

        // ── Weighted scoring ──────────────────────────────────────────────────
        // Weights must sum to 1.0.  Validated at startup.

        /// <summary>Weight for route-overlap component (default 0.50).</summary>
        public double WeightRouteOverlap { get; set; } = 0.50;

        /// <summary>Weight for detour-penalty component (default 0.20).</summary>
        public double WeightDetour { get; set; } = 0.20;

        /// <summary>Weight for ETA component (default 0.10).</summary>
        public double WeightEta { get; set; } = 0.10;

        /// <summary>Weight for shared-distance component (default 0.10).</summary>
        public double WeightSharedDistance { get; set; } = 0.10;

        /// <summary>Weight for passenger-savings component (default 0.10).</summary>
        public double WeightSavings { get; set; } = 0.10;

        /// <summary>
        /// Minimum composite score [0–100] for a candidate to be accepted.
        /// Default 40.  Raise to increase quality, lower to increase match rate.
        /// </summary>
        public double MinimumScore { get; set; } = 40.0;

        // ── Background workers ────────────────────────────────────────────────

        /// <summary>
        /// Interval in seconds between background matching scans
        /// (<see cref="SharedRideMatchingWorker"/>).  Default 15 s.  Must be ≥ 5.
        /// </summary>
        public int BackgroundScanIntervalSeconds { get; set; } = 15;

        /// <summary>
        /// Interval in seconds between ride-lock GPS checks
        /// (<see cref="RideLockWorker"/>).  Default 5 s.  Must be ≥ 2.
        /// </summary>
        public int RideLockIntervalSeconds { get; set; } = 5;

        /// <summary>
        /// Interval in seconds between fare-recalculation passes
        /// (<see cref="FareUpdateWorker"/>).  Default 10 s.  Must be ≥ 5.
        /// </summary>
        public int FareUpdateIntervalSeconds { get; set; } = 10;

        /// <summary>
        /// Max optimistic-concurrency retries for worker DB writes.
        /// Default 3 (matches EnrollPassengerAsync / BookingService).
        /// </summary>
        public int WorkerMaxRetries { get; set; } = 3;

        /// <summary>
        /// How long (minutes) a Shared trip stays matchable after booking.
        /// Trips older than this are skipped by the matching worker.
        /// Default 10 minutes.
        /// </summary>
        public int TripMatchWindowMinutes { get; set; } = 10;

        /// <summary>
        /// Default 10 seconds. Configurable timeout for driver accept and passenger confirm.
        /// </summary>
        public int SharedRideReservationTimeoutSeconds { get; set; } = 10;

        // ── Assumed speed ─────────────────────────────────────────────────────

        /// <summary>
        /// Average urban driving speed in km/h used for ETA estimates.
        /// Default 30 km/h.
        /// </summary>
        public double AverageSpeedKmh { get; set; } = 30.0;

        /// <summary>
        /// Maximum number of active passenger slots allowed in a shared group
        /// before further mid-ride matching is suppressed.
        /// Default 4 (e.g. 2 passengers × 1 pickup + 1 drop each).
        /// Reads from appsettings.json key "SharedRideMatching:StopLimit".
        /// </summary>
        public int StopLimit { get; set; } = 4;

        /// <summary>Validates that score weights sum to 1.0 (within float tolerance).</summary>
        public bool WeightsAreValid()
        {
            double sum = WeightRouteOverlap + WeightDetour + WeightEta
                       + WeightSharedDistance + WeightSavings;
            return Math.Abs(sum - 1.0) < 0.001;
        }
    }
}
