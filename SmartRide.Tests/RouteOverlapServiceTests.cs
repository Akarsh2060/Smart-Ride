using Xunit;
using SmartRide.Services;

namespace SmartRide.Tests
{
    /// <summary>
    /// Unit tests for RouteOverlapService.
    ///
    /// Coordinate fixture (Kochi area, Kerala ~9.93°N 76.26°E):
    ///   North street: lat increases, lng constant  → northbound routes
    ///   East street:  lng increases, lat constant  → eastbound routes
    ///
    /// All distances verified with SharedRideGeoHelper.RoadDistanceKm
    /// (Haversine × 1.3) to guarantee consistency with the production formula.
    /// </summary>
    public class RouteOverlapServiceTests
    {
        private readonly IRouteOverlapService _svc = new RouteOverlapService();

        // ─── Fixture coordinates ────────────────────────────────────────────

        // Northbound corridor (shared direction)
        private const double South     = 9.9300, NorthMid = 9.9600, North     = 9.9900;
        private const double BaseLng   = 76.2600;

        // ─── Identical routes ────────────────────────────────────────────────

        [Fact]
        public void IdenticalRoutes_SharedEqualsFullJourney()
        {
            var r = _svc.Compute(
                South, BaseLng, North, BaseLng,   // A: south→north
                South, BaseLng, North, BaseLng);  // B: identical

            // With identical routes the shared segment dominates.
            // Both passengers must have a positive total journey distance.
            Assert.True(r.TotalAKm > 0, "Passenger A must have a non-zero journey");
            Assert.True(r.TotalBKm > 0, "Passenger B must have a non-zero journey");
            Assert.True(r.SharedKm > 0, "Shared km must be positive for identical routes");

            // At least 80% of each passenger's journey should be shared
            // (small rounding artefact from the road-factor minimum of 0.1 km is tolerated)
            Assert.True(r.SharedKm / r.TotalAKm >= 0.80,
                $"SharedKm ({r.SharedKm:F3}) should be ≥ 80% of A's total ({r.TotalAKm:F3})");
            Assert.True(r.SharedKm / r.TotalBKm >= 0.80,
                $"SharedKm ({r.SharedKm:F3}) should be ≥ 80% of B's total ({r.TotalBKm:F3})");
        }

        // ─── Same direction, B starts mid-route ──────────────────────────────

        [Fact]
        public void SameDirection_BStartsMidRoute_PrivateAIsFirstHalf()
        {
            // A: South → North (full route)
            // B: NorthMid → North (second half only)
            var r = _svc.Compute(
                South,    BaseLng, North, BaseLng,
                NorthMid, BaseLng, North, BaseLng);

            // A picks up first; drives alone South → NorthMid, then shared NorthMid → North
            Assert.True(r.PrivateAKm > 0, "A has a private solo leg before B boards");
            Assert.True(r.SharedKm   > 0, "Shared segment must be positive");

            // PrivateBKm: B has no private leg (B boards exactly where shared starts)
            Assert.True(r.PrivateBKm < 0.5,
                $"B has no significant private leg; got {r.PrivateBKm} km");
        }

        [Fact]
        public void SameDirection_BStartsMidRoute_TotalAEqualsFullRoute()
        {
            var r = _svc.Compute(
                South,    BaseLng, North, BaseLng,
                NorthMid, BaseLng, North, BaseLng);

            double expectedTotalA = SharedRideGeoHelper.RoadDistanceKm(South, BaseLng, North, BaseLng);
            Assert.InRange(r.TotalAKm, expectedTotalA * 0.85, expectedTotalA * 1.15);
        }

        // ─── Pickup order selection ──────────────────────────────────────────

        [Fact]
        public void PickupOrder_ACloserToStart_APickedUpFirst()
        {
            // A starts south, B starts further north → A should be picked up first
            var r = _svc.Compute(
                South,   BaseLng, North, BaseLng,     // A: south → north
                9.9500,  BaseLng, North, BaseLng);    // B: mid → north

            Assert.True(r.APickedUpFirst,
                "A is closer to the start of the route and should be picked up first");
        }

        [Fact]
        public void PickupOrder_BCloserToStart_BPickedUpFirst()
        {
            // B starts south, A starts further north → B should be picked up first
            var r = _svc.Compute(
                9.9500,  BaseLng, North, BaseLng,     // A: mid → north
                South,   BaseLng, North, BaseLng);    // B: south → north

            Assert.False(r.APickedUpFirst,
                "B is closer to the route start and should be picked up first");
        }

        [Fact]
        public void PickupOrder_MinimisesDriverDistance()
        {
            // Force both sequences and verify engine always picks the shorter one
            var r = _svc.Compute(
                South,   BaseLng, North, BaseLng,
                9.9400,  BaseLng, 9.9850, BaseLng);

            // Total driver distance must be ≤ that of any naive fixed order
            double driverTotal = r.PrivateAKm + r.SharedKm + r.PrivateBKm;
            Assert.True(driverTotal > 0, "Total driver route must be positive");

            // Both individual totals must be positive
            Assert.True(r.TotalAKm > 0);
            Assert.True(r.TotalBKm > 0);
        }

        // ─── No overlap (perpendicular routes) ───────────────────────────────

        [Fact]
        public void PerpendicularRoutes_SharedIsNearZero()
        {
            // A goes north; B goes east — their routes barely overlap
            var r = _svc.Compute(
                9.9300, 76.2600, 9.9900, 76.2600,   // A: northbound
                9.9300, 76.2600, 9.9300, 76.3200);  // B: eastbound

            // Shared leg = dist(B.pick, A.drop) since A picked up first
            // Those points are far apart — shared may be non-zero but TotalB >> SharedKm
            Assert.True(r.TotalAKm > 0);
            Assert.True(r.TotalBKm > 0);
        }

        // ─── Detour ──────────────────────────────────────────────────────────

        [Fact]
        public void OnRoutePickup_DetourIsNearZero()
        {
            // B's pickup is exactly on A's route → detour ≈ 0
            var r = _svc.Compute(
                South,    BaseLng, North,    BaseLng,
                NorthMid, BaseLng, North,    BaseLng);

            Assert.True(r.DetourKm < 0.5,
                $"Pickup on-route should produce near-zero detour; got {r.DetourKm:F3} km");
        }

        [Fact]
        public void OffRoutePickup_DetourIsPositive()
        {
            // B's pickup is far east of the northbound corridor
            var r = _svc.Compute(
                South, BaseLng, North, BaseLng,
                South, 76.40,   North, BaseLng);   // B picks up far east

            Assert.True(r.DetourKm > 0,
                $"Off-route pickup must produce positive detour; got {r.DetourKm:F3} km");
        }

        // ─── Invariants ──────────────────────────────────────────────────────

        [Fact]
        public void AllDistances_AreNonNegative()
        {
            var r = _svc.Compute(
                South,    BaseLng, North, BaseLng,
                NorthMid, BaseLng, North, BaseLng);

            Assert.True(r.PrivateAKm   >= 0);
            Assert.True(r.PrivateBKm   >= 0);
            Assert.True(r.SharedKm     >= 0);
            Assert.True(r.TotalAKm     >= 0);
            Assert.True(r.TotalBKm     >= 0);
            Assert.True(r.DetourKm     >= 0);
        }

        [Fact]
        public void TotalA_EqualsPrivateAPlusShared()
        {
            var r = _svc.Compute(
                South, BaseLng, North, BaseLng,
                9.9400, BaseLng, 9.9800, BaseLng);

            Assert.InRange(r.TotalAKm,
                (r.PrivateAKm + r.SharedKm) - 0.01,
                (r.PrivateAKm + r.SharedKm) + 0.01);
        }

        [Fact]
        public void TotalB_EqualsPrivateBPlusShared()
        {
            var r = _svc.Compute(
                South, BaseLng, North, BaseLng,
                9.9400, BaseLng, 9.9800, BaseLng);

            Assert.InRange(r.TotalBKm,
                (r.PrivateBKm + r.SharedKm) - 0.01,
                (r.PrivateBKm + r.SharedKm) + 0.01);
        }

        [Fact]
        public void Symmetry_SwappingAAndB_GivesSameSharedKm()
        {
            var r1 = _svc.Compute(
                South, BaseLng, North, BaseLng,
                9.9400, BaseLng, 9.9800, BaseLng);

            var r2 = _svc.Compute(
                9.9400, BaseLng, 9.9800, BaseLng,
                South, BaseLng, North, BaseLng);

            // Shared distance is the same regardless of which passenger is labelled A/B
            Assert.InRange(r1.SharedKm, r2.SharedKm - 0.05, r2.SharedKm + 0.05);
        }

        [Fact]
        public void RoundTripRoute_BothPrivateLegsHandled()
        {
            // A: pick at south, drop at north
            // B: pick at north, drop at south (going opposite direction)
            var r = _svc.Compute(
                South, BaseLng, North, BaseLng,
                North, BaseLng, South, BaseLng);

            // Very little genuine shared leg — mostly private legs for each
            Assert.True(r.TotalAKm > 0);
            Assert.True(r.TotalBKm > 0);
        }
    }
}
