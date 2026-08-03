using Microsoft.EntityFrameworkCore;
using SmartRide.Models;

namespace SmartRide.Services
{
    /// <summary>
    /// Production implementation of <see cref="IDynamicFareEngine"/>.
    ///
    /// Registration: Scoped (depends on ApplicationDbContext for the async overload).
    /// </summary>
    public sealed class DynamicFareEngine : IDynamicFareEngine
    {
        private readonly IRouteOverlapService  _overlap;
        private readonly ApplicationDbContext  _db;

        public DynamicFareEngine(
            IRouteOverlapService overlap,
            ApplicationDbContext db)
        {
            _overlap = overlap;
            _db      = db;
        }

        // ── IDynamicFareEngine.Calculate ──────────────────────────────────────

        /// <inheritdoc/>
        public DynamicFareResult Calculate(DynamicFareInput input)
        {
            // 1. Get actual route geometry (no estimation — uses Haversine × 1.3 road factor)
            var geo = _overlap.Compute(
                input.APickLat, input.APickLng, input.ADropLat, input.ADropLng,
                input.BPickLat, input.BPickLng, input.BDropLat, input.BDropLng);

            // 2. Build per-passenger breakdowns
            var a = BuildBreakdown(
                privateKm : geo.PrivateAKm,
                sharedKm  : geo.SharedKm,
                baseFare  : input.BaseFare,
                perKmFare : input.PerKmFare);

            var b = BuildBreakdown(
                privateKm : geo.PrivateBKm,
                sharedKm  : geo.SharedKm,
                baseFare  : input.BaseFare,
                perKmFare : input.PerKmFare);

            return new DynamicFareResult
            {
                PassengerA      = a,
                PassengerB      = b,
                SharedDistanceKm= geo.SharedKm,
                APickedUpFirst  = geo.APickedUpFirst,
                DetourKm        = geo.DetourKm,
                TotalCollected  = a.CurrentFare + b.CurrentFare
            };
        }

        // ── IDynamicFareEngine.CalculateFromTripsAsync ────────────────────────

        /// <inheritdoc/>
        public async Task<DynamicFareResult> CalculateFromTripsAsync(
            int tripIdA,
            int tripIdB,
            CancellationToken ct = default)
        {
            // Load trips
            var tripA = await _db.Trips.FindAsync(new object[] { tripIdA }, ct)
                ?? throw new InvalidOperationException($"Trip {tripIdA} not found.");
            var tripB = await _db.Trips.FindAsync(new object[] { tripIdB }, ct)
                ?? throw new InvalidOperationException($"Trip {tripIdB} not found.");

            // Both must have the same cab type — use A's
            var cab = await _db.CabTypes
                .FirstOrDefaultAsync(c => c.Name == tripA.CabType, ct)
                ?? throw new InvalidOperationException(
                    $"Cab type '{tripA.CabType}' not found.");

            // Validate coordinates
            EnsureCoordinates(tripA);
            EnsureCoordinates(tripB);

            var input = new DynamicFareInput
            {
                TripIdA   = tripIdA,
                APickLat  = tripA.PickupLat,
                APickLng  = tripA.PickupLng,
                ADropLat  = tripA.DropLat,
                ADropLng  = tripA.DropLng,
                TripIdB   = tripIdB,
                BPickLat  = tripB.PickupLat,
                BPickLng  = tripB.PickupLng,
                BDropLat  = tripB.DropLat,
                BDropLng  = tripB.DropLng,
                BaseFare  = cab.BaseFare,
                PerKmFare = cab.PerKmFare
            };

            return Calculate(input);
        }

        // ── Private helpers ───────────────────────────────────────────────────

        /// <summary>
        /// Builds a <see cref="PassengerFareBreakdown"/> for one passenger.
        ///
        /// Spec formula:
        ///   CurrentFare = (BaseFare / 2)
        ///               + privateKm × PerKmFare
        ///               + SharedKm  × PerKmFare / 2
        ///
        /// OriginalFare = BaseFare + (privateKm + sharedKm) × PerKmFare
        ///             (solo fare — BaseFare not split, full distance charged)
        /// </summary>
        private static PassengerFareBreakdown BuildBreakdown(
            double  privateKm,
            double  sharedKm,
            decimal baseFare,
            decimal perKmFare)
        {
            double totalKm = privateKm + sharedKm;

            // OriginalFare: solo fare — never overwritten
            decimal originalFare = Math.Round(
                baseFare + (decimal)totalKm * perKmFare, 2);

            // CurrentFare: exact spec formula
            decimal currentFare = Math.Round(
                (baseFare / 2m)
                + (decimal)privateKm * perKmFare
                + ((decimal)sharedKm * perKmFare / 2m), 2);

            // Guard: current fare must not exceed original (floating-point edge case protection)
            currentFare = Math.Min(currentFare, originalFare);

            decimal savings = Math.Max(0m, originalFare - currentFare);

            double savingsPercent = originalFare > 0
                ? Math.Round((double)(savings / originalFare) * 100.0, 1)
                : 0.0;

            return new PassengerFareBreakdown
            {
                PrivateDistanceKm = Math.Round(privateKm, 3),
                SharedDistanceKm  = Math.Round(sharedKm,  3),
                TotalDistanceKm   = Math.Round(totalKm,   3),
                OriginalFare      = originalFare,
                CurrentFare       = currentFare,
                Savings           = savings,
                SavingsPercent    = savingsPercent
            };
        }

        private static void EnsureCoordinates(TripModel trip)
        {
            if (trip.PickupLat == 0 && trip.PickupLng == 0)
                throw new InvalidOperationException(
                    $"Trip {trip.Trip_ID} has no pickup GPS coordinates.");
            if (trip.DropLat == 0 && trip.DropLng == 0)
                throw new InvalidOperationException(
                    $"Trip {trip.Trip_ID} has no drop GPS coordinates.");
        }
    }
}
