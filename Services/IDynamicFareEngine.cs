using SmartRide.Models;

namespace SmartRide.Services
{
    /// <summary>
    /// Input for a two-passenger shared fare calculation.
    /// All GPS coordinates are WGS-84 decimal degrees.
    /// </summary>
    public sealed class DynamicFareInput
    {
        // ── Passenger A ───────────────────────────────────────────────────────

        /// <summary>Passenger A's Trip_ID — used to load OriginalFare from DB.</summary>
        public int TripIdA { get; init; }

        public double APickLat { get; init; }
        public double APickLng { get; init; }
        public double ADropLat { get; init; }
        public double ADropLng { get; init; }

        // ── Passenger B ───────────────────────────────────────────────────────

        /// <summary>Passenger B's Trip_ID — used to load OriginalFare from DB.</summary>
        public int TripIdB { get; init; }

        public double BPickLat { get; init; }
        public double BPickLng { get; init; }
        public double BDropLat { get; init; }
        public double BDropLng { get; init; }

        // ── Cab pricing ───────────────────────────────────────────────────────

        /// <summary>Cab base fare (₹), e.g. 50 for Mini.</summary>
        public decimal BaseFare { get; init; }

        /// <summary>Rate per kilometre (₹/km), e.g. 10 for Mini.</summary>
        public decimal PerKmFare { get; init; }
    }

    /// <summary>
    /// Per-passenger output from the dynamic fare engine.
    /// </summary>
    public sealed class PassengerFareBreakdown
    {
        // ── Distance breakdown ────────────────────────────────────────────────

        /// <summary>Kilometres this passenger travels alone (no co-passenger on board).</summary>
        public double PrivateDistanceKm { get; init; }

        /// <summary>Kilometres shared with the co-passenger simultaneously.</summary>
        public double SharedDistanceKm { get; init; }

        /// <summary>Total journey distance = PrivateDistanceKm + SharedDistanceKm.</summary>
        public double TotalDistanceKm { get; init; }

        // ── Fare breakdown ────────────────────────────────────────────────────

        /// <summary>
        /// Solo fare this passenger would pay without sharing.
        /// Computed once and never overwritten — audit trail.
        /// Formula: BaseFare + TotalDistanceKm × PerKmFare
        /// </summary>
        public decimal OriginalFare { get; init; }

        /// <summary>
        /// Shared fare after the overlap-split discount.
        /// This is the amount charged for payment.
        /// Formula: (BaseFare / 2) + PrivateDistanceKm × PerKmFare
        ///                         + SharedDistanceKm  × PerKmFare / 2
        /// </summary>
        public decimal CurrentFare { get; init; }

        /// <summary>OriginalFare − CurrentFare.  Always ≥ 0.</summary>
        public decimal Savings { get; init; }

        /// <summary>Savings as a percentage of OriginalFare [0, 100], rounded to 1 dp.</summary>
        public double SavingsPercent { get; init; }
    }

    /// <summary>
    /// Full result returned by <see cref="IDynamicFareEngine.Calculate"/>.
    /// </summary>
    public sealed class DynamicFareResult
    {
        /// <summary>Fare breakdown for Passenger A.</summary>
        public PassengerFareBreakdown PassengerA { get; init; } = null!;

        /// <summary>Fare breakdown for Passenger B.</summary>
        public PassengerFareBreakdown PassengerB { get; init; } = null!;

        /// <summary>Shared distance used in the calculation (km).</summary>
        public double SharedDistanceKm { get; init; }

        /// <summary>
        /// Whether A was picked up before B.
        /// Drives which passenger incurs the "detour" in their private leg.
        /// </summary>
        public bool APickedUpFirst { get; init; }

        /// <summary>Extra kilometres the driver travels due to the shared pickup order.</summary>
        public double DetourKm { get; init; }

        /// <summary>Sum of both CurrentFares — total cash collected by driver.</summary>
        public decimal TotalCollected { get; init; }
    }

    /// <summary>
    /// Calculates exact per-passenger fares for a two-passenger dynamic shared ride.
    ///
    /// Guarantees
    /// ──────────
    /// • OriginalFare is NEVER overwritten — it is computed from GPS distances
    ///   at calculation time and stored as an immutable audit value.
    /// • CurrentFare is always ≤ OriginalFare.
    /// • Savings = OriginalFare − CurrentFare (always ≥ 0).
    /// • Uses <see cref="IRouteOverlapService"/> for actual route geometry —
    ///   no estimated shortcuts.
    ///
    /// Formula (matches specification exactly):
    ///   PassengerA_CurrentFare = (BaseFare / 2)
    ///                          + PrivateA × PerKmFare
    ///                          + SharedDistance / 2 × PerKmFare
    ///
    ///   PassengerB_CurrentFare = (BaseFare / 2)
    ///                          + PrivateB × PerKmFare
    ///                          + SharedDistance / 2 × PerKmFare
    /// </summary>
    public interface IDynamicFareEngine
    {
        /// <summary>
        /// Calculates fares for both passengers given their GPS routes and cab rates.
        /// Does not read from or write to the database.
        /// </summary>
        DynamicFareResult Calculate(DynamicFareInput input);

        /// <summary>
        /// Convenience overload that loads GPS coordinates and cab rates from the
        /// database by trip IDs, then delegates to <see cref="Calculate"/>.
        /// Throws <see cref="InvalidOperationException"/> if either trip or the
        /// cab type is not found.
        /// </summary>
        Task<DynamicFareResult> CalculateFromTripsAsync(
            int tripIdA,
            int tripIdB,
            CancellationToken ct = default);
    }
}
