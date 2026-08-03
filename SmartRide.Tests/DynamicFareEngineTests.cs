using Xunit;
using SmartRide.Services;

namespace SmartRide.Tests
{
    /// <summary>
    /// Unit tests for DynamicFareEngine.Calculate (pure, no DB).
    ///
    /// Uses a stub ApplicationDbContext (null) since these tests call
    /// Calculate(DynamicFareInput) only — no DB access needed.
    /// The CalculateFromTripsAsync path is tested in DynamicFareEngineIntegrationTests.
    ///
    /// Reference numbers (MiniCab: BaseFare=50, PerKmFare=10):
    ///   Northbound 6 km trip (South→North, Kochi coordinates):
    ///     RoadKm ≈ HaversineKm(9.93,76.26, 9.99,76.26) × 1.3 ≈ 8.6 km
    ///
    ///   For an exact-overlap scenario where SharedKm = TotalKm:
    ///     OriginalFare = 50 + 8.6×10 = 136
    ///     CurrentFare  = (50/2) + 0×10 + 8.6×10/2 = 25 + 43 = 68
    ///     Savings      = 136 - 68 = 68
    ///     SavingsPct   = 68/136 × 100 = 50%
    /// </summary>
    public class DynamicFareEngineTests
    {
        // ── Fixture ─────────────────────────────────────────────────────────

        private readonly IDynamicFareEngine _engine;

        // Kochi: South → North ≈ 6 km straight-line, ~7.8 km road
        private const double South  = 9.9300, North  = 9.9900;
        private const double Lng    = 76.2600;
        private const decimal Base  = 50m, PerKm = 10m;

        public DynamicFareEngineTests()
        {
            _engine = new DynamicFareEngine(new RouteOverlapService(), null!);
        }

        private DynamicFareInput MakeInput(
            double aPickLat, double aPickLng, double aDropLat, double aDropLng,
            double bPickLat, double bPickLng, double bDropLat, double bDropLng,
            decimal baseFare = 50m, decimal perKm = 10m)
            => new()
            {
                TripIdA   = 1, APickLat = aPickLat, APickLng = aPickLng,
                                ADropLat = aDropLat, ADropLng = aDropLng,
                TripIdB   = 2, BPickLat = bPickLat, BPickLng = bPickLng,
                                BDropLat = bDropLat, BDropLng = bDropLng,
                BaseFare  = baseFare,
                PerKmFare = perKm
            };

        // ── OriginalFare invariant ───────────────────────────────────────────

        [Fact]
        public void OriginalFare_EqualsFullSoloFare()
        {
            // A: full northbound route
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                South, Lng, North, Lng));  // identical → same OriginalFare

            double totalKmA = r.PassengerA.TotalDistanceKm;
            decimal expected = Math.Round(Base + (decimal)totalKmA * PerKm, 2);

            Assert.Equal(expected, r.PassengerA.OriginalFare);
        }

        [Fact]
        public void OriginalFare_IsNeverLessThanCurrentFare()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            Assert.True(r.PassengerA.OriginalFare >= r.PassengerA.CurrentFare,
                "OriginalFare must never be less than CurrentFare for A");
            Assert.True(r.PassengerB.OriginalFare >= r.PassengerB.CurrentFare,
                "OriginalFare must never be less than CurrentFare for B");
        }

        // ── Formula correctness ──────────────────────────────────────────────

        [Fact]
        public void CurrentFare_MatchesSpecFormula_ForBothPassengers()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            // Spec formula: (BaseFare/2) + PrivateKm×PerKm + SharedKm×PerKm/2
            decimal expectedA = Math.Round(
                (Base / 2m)
                + (decimal)r.PassengerA.PrivateDistanceKm * PerKm
                + (decimal)r.PassengerA.SharedDistanceKm  * PerKm / 2m, 2);

            decimal expectedB = Math.Round(
                (Base / 2m)
                + (decimal)r.PassengerB.PrivateDistanceKm * PerKm
                + (decimal)r.PassengerB.SharedDistanceKm  * PerKm / 2m, 2);

            Assert.Equal(expectedA, r.PassengerA.CurrentFare);
            Assert.Equal(expectedB, r.PassengerB.CurrentFare);
        }

        [Fact]
        public void SharedDistanceIsTheSame_ForBothPassengers()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            // The engine exposes the shared km at the result level;
            // both passengers reference the same shared segment
            Assert.Equal(r.PassengerA.SharedDistanceKm, r.PassengerB.SharedDistanceKm);
        }

        // ── Savings ──────────────────────────────────────────────────────────

        [Fact]
        public void Savings_EqualsOriginalMinusCurrent()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            decimal expectedSavingsA = Math.Round(
                r.PassengerA.OriginalFare - r.PassengerA.CurrentFare, 2);
            decimal expectedSavingsB = Math.Round(
                r.PassengerB.OriginalFare - r.PassengerB.CurrentFare, 2);

            Assert.Equal(expectedSavingsA, r.PassengerA.Savings);
            Assert.Equal(expectedSavingsB, r.PassengerB.Savings);
        }

        [Fact]
        public void Savings_AreNonNegative()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            Assert.True(r.PassengerA.Savings >= 0m);
            Assert.True(r.PassengerB.Savings >= 0m);
        }

        [Fact]
        public void SavingsPercent_InRange0To100()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            Assert.InRange(r.PassengerA.SavingsPercent, 0.0, 100.0);
            Assert.InRange(r.PassengerB.SavingsPercent, 0.0, 100.0);
        }

        [Fact]
        public void SavingsPercent_MatchesSavingsOverOriginalFare()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            double pA = r.PassengerA.OriginalFare > 0
                ? Math.Round((double)(r.PassengerA.Savings / r.PassengerA.OriginalFare) * 100.0, 1)
                : 0;

            Assert.Equal(pA, r.PassengerA.SavingsPercent);
        }

        [Fact]
        public void SharedRide_ProducesSavings_ComparedToSoloFare()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            // At least one passenger must save money vs solo
            bool someOneSaves = r.PassengerA.Savings > 0 || r.PassengerB.Savings > 0;
            Assert.True(someOneSaves,
                "A shared ride must produce savings for at least one passenger");
        }

        // ── TotalCollected ────────────────────────────────────────────────────

        [Fact]
        public void TotalCollected_EqualsSumOfCurrentFares()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            decimal expected = r.PassengerA.CurrentFare + r.PassengerB.CurrentFare;
            Assert.Equal(expected, r.TotalCollected);
        }

        // ── Distance breakdown integrity ──────────────────────────────────────

        [Fact]
        public void TotalDistanceA_EqualsPrivateAPlusShared()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            double expected = r.PassengerA.PrivateDistanceKm + r.PassengerA.SharedDistanceKm;
            Assert.InRange(r.PassengerA.TotalDistanceKm, expected - 0.01, expected + 0.01);
        }

        [Fact]
        public void TotalDistanceB_EqualsPrivateBPlusShared()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            double expected = r.PassengerB.PrivateDistanceKm + r.PassengerB.SharedDistanceKm;
            Assert.InRange(r.PassengerB.TotalDistanceKm, expected - 0.01, expected + 0.01);
        }

        // ── Edge cases ────────────────────────────────────────────────────────

        [Fact]
        public void IdenticalRoutes_BothSavingsAreEqual()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                South, Lng, North, Lng));

            Assert.Equal(r.PassengerA.Savings, r.PassengerB.Savings);
            Assert.Equal(r.PassengerA.CurrentFare, r.PassengerB.CurrentFare);
        }

        [Fact]
        public void ZeroBaseFare_FormulaStillWorksCorrectly()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng,
                baseFare: 0m, perKm: 10m));

            // With zero base fare: CurrentFare = 0 + privateKm×10 + sharedKm×10/2
            decimal expectedA = Math.Round(
                (decimal)r.PassengerA.PrivateDistanceKm * 10m +
                (decimal)r.PassengerA.SharedDistanceKm  * 10m / 2m, 2);

            Assert.Equal(expectedA, r.PassengerA.CurrentFare);
            Assert.True(r.PassengerA.Savings >= 0m);
        }

        [Fact]
        public void AllResultFields_AreNonNegative()
        {
            var r = _engine.Calculate(MakeInput(
                South, Lng, North, Lng,
                9.9400, Lng, 9.9800, Lng));

            // PassengerA
            Assert.True(r.PassengerA.PrivateDistanceKm >= 0);
            Assert.True(r.PassengerA.SharedDistanceKm  >= 0);
            Assert.True(r.PassengerA.TotalDistanceKm   >= 0);
            Assert.True(r.PassengerA.OriginalFare      >= 0);
            Assert.True(r.PassengerA.CurrentFare       >= 0);
            Assert.True(r.PassengerA.Savings           >= 0);
            Assert.True(r.PassengerA.SavingsPercent    >= 0);

            // PassengerB
            Assert.True(r.PassengerB.PrivateDistanceKm >= 0);
            Assert.True(r.PassengerB.SharedDistanceKm  >= 0);
            Assert.True(r.PassengerB.TotalDistanceKm   >= 0);
            Assert.True(r.PassengerB.OriginalFare      >= 0);
            Assert.True(r.PassengerB.CurrentFare       >= 0);
            Assert.True(r.PassengerB.Savings           >= 0);
            Assert.True(r.PassengerB.SavingsPercent    >= 0);

            // Result level
            Assert.True(r.SharedDistanceKm  >= 0);
            Assert.True(r.DetourKm          >= 0);
            Assert.True(r.TotalCollected    >= 0);
        }

        // ── APickedUpFirst propagation ────────────────────────────────────────

        [Fact]
        public void APickedUpFirst_IsReflectedInResult()
        {
            // A starts south (closer to route start) → should be picked first
            var r = _engine.Calculate(MakeInput(
                South,  Lng, North, Lng,
                9.9600, Lng, North, Lng));

            Assert.True(r.APickedUpFirst);
        }

        [Fact]
        public void BPickedUpFirst_WhenBCloserToStart()
        {
            // A starts mid-route; B starts at south → B should be picked first
            var r = _engine.Calculate(MakeInput(
                9.9600, Lng, North, Lng,
                South,  Lng, North, Lng));

            Assert.False(r.APickedUpFirst);
        }
    }
}
