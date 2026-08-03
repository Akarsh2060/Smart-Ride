namespace SmartRide.Services
{
    /// <summary>
    /// Decomposed geometry result for a two-passenger shared trip.
    ///
    /// Definitions
    /// ───────────
    /// Given two passengers A and B with their own GPS pickup and drop points:
    ///
    ///   SharedKm      — kilometres driven while BOTH passengers are on board.
    ///   PrivateAKm    — kilometres driven with ONLY passenger A on board.
    ///   PrivateBKm    — kilometres driven with ONLY passenger B on board.
    ///
    /// The driver's total route distance equals:
    ///   PrivateAKm + SharedKm + PrivateBKm  (plus any detour between the two
    ///   pickups, which is accounted for in PrivateAKm or PrivateBKm depending
    ///   on pickup order).
    ///
    /// All values in kilometres, rounded to 3 decimal places.
    /// </summary>
    public sealed class RouteOverlapResult
    {
        /// <summary>Total distance driven for passenger A alone.</summary>
        public double PrivateAKm { get; init; }

        /// <summary>Total distance driven for passenger B alone.</summary>
        public double PrivateBKm { get; init; }

        /// <summary>Distance driven while both passengers share the vehicle.</summary>
        public double SharedKm { get; init; }

        /// <summary>Passenger A's total travel distance (PrivateAKm + SharedKm).</summary>
        public double TotalAKm { get; init; }

        /// <summary>Passenger B's total travel distance (PrivateBKm + SharedKm).</summary>
        public double TotalBKm { get; init; }

        /// <summary>
        /// The pickup order resolved by the engine.
        /// True  = driver picks A first, then B.
        /// False = driver picks B first, then A.
        /// </summary>
        public bool APickedUpFirst { get; init; }

        /// <summary>
        /// Estimated detour distance (km) added to the anchor passenger's private leg
        /// to pick up the second passenger.
        /// </summary>
        public double DetourKm { get; init; }
    }

    /// <summary>
    /// Computes the exact private / shared distance breakdown for two GPS-based
    /// routes without making any external HTTP calls.
    ///
    /// The implementation uses the Haversine great-circle formula with a 1.3
    /// road-factor correction — the same model used throughout the project in
    /// <see cref="SharedRideGeoHelper"/>.  This avoids any "estimated" flat-earth
    /// approximation while remaining deterministic for unit testing.
    ///
    /// Integration
    /// ───────────
    /// Consumed by <see cref="IDynamicFareEngine"/> and by
    /// <see cref="ISharedRideMatchingService.EnrollPassengerAsync"/> to store
    /// accurate distance breakdowns on <see cref="SmartRide.Models.SharedRidePassenger"/>.
    /// </summary>
    public interface IRouteOverlapService
    {
        /// <summary>
        /// Computes the private / shared distance breakdown for two passengers.
        ///
        /// Parameters
        /// ──────────
        /// aPickLat/Lng — Passenger A's pickup GPS.
        /// aDropLat/Lng — Passenger A's drop GPS.
        /// bPickLat/Lng — Passenger B's pickup GPS.
        /// bDropLat/Lng — Passenger B's drop GPS.
        ///
        /// The method automatically resolves the optimal pickup order (A first or
        /// B first) by choosing the sequence that minimises total driver distance.
        /// </summary>
        RouteOverlapResult Compute(
            double aPickLat, double aPickLng, double aDropLat, double aDropLng,
            double bPickLat, double bPickLng, double bDropLat, double bDropLng);
    }
}
