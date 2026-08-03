using Xunit;
using SmartRide.Services;
using SmartRide.Tests.Helpers;

namespace SmartRide.Tests
{
    /// <summary>
    /// Integration tests for DynamicFareEngine.CalculateFromTripsAsync.
    /// Uses the EF Core in-memory provider — no SQL Server required.
    /// </summary>
    public class DynamicFareEngineIntegrationTests
    {
        private const double South = 9.9300, North = 9.9900, Lng = 76.2600;

        private static IDynamicFareEngine MakeEngine(SmartRide.Models.ApplicationDbContext db)
            => new DynamicFareEngine(new RouteOverlapService(), db);

        // ── CalculateFromTripsAsync ──────────────────────────────────────────

        [Fact]
        public async Task CalculateFromTrips_ValidTrips_ReturnsResult()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var tripA = TestDbFactory.MakeTrip(db, userId: 1,
                South, Lng, North, Lng,
                status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "g1");

            var tripB = TestDbFactory.MakeTrip(db, userId: 2,
                9.9400, Lng, 9.9800, Lng,
                status: "Pending", rideMode: "Shared", driverId: null, groupKey: null);

            var engine = MakeEngine(db);
            var result = await engine.CalculateFromTripsAsync(tripA.Trip_ID, tripB.Trip_ID);

            Assert.NotNull(result);
            Assert.True(result.PassengerA.OriginalFare > 0);
            Assert.True(result.PassengerB.OriginalFare > 0);
        }

        [Fact]
        public async Task CalculateFromTrips_OriginalFareIsNeverOverwritten()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var tripA = TestDbFactory.MakeTrip(db, 1, South, Lng, North, Lng,
                "Confirmed", "Shared", 1, "g2");
            var tripB = TestDbFactory.MakeTrip(db, 2,
                9.9400, Lng, 9.9800, Lng, "Pending", "Shared", null, null);

            var engine  = MakeEngine(db);
            var result1 = await engine.CalculateFromTripsAsync(tripA.Trip_ID, tripB.Trip_ID);
            var result2 = await engine.CalculateFromTripsAsync(tripA.Trip_ID, tripB.Trip_ID);

            // OriginalFare must be identical across multiple calls (immutable audit value)
            Assert.Equal(result1.PassengerA.OriginalFare, result2.PassengerA.OriginalFare);
            Assert.Equal(result1.PassengerB.OriginalFare, result2.PassengerB.OriginalFare);
        }

        [Fact]
        public async Task CalculateFromTrips_MissingTripA_Throws()
        {
            var db    = TestDbFactory.Create();
            var engine = MakeEngine(db);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.CalculateFromTripsAsync(999, 998));
        }

        [Fact]
        public async Task CalculateFromTrips_MissingCabType_Throws()
        {
            var db = TestDbFactory.Create();
            // No cab type seeded
            TestDbFactory.SeedDriver(db);

            var tripA = TestDbFactory.MakeTrip(db, 1, South, Lng, North, Lng,
                "Confirmed", "Shared", 1, "g3");
            var tripB = TestDbFactory.MakeTrip(db, 2,
                9.9400, Lng, 9.9800, Lng, "Pending", "Shared", null, null);

            var engine = MakeEngine(db);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.CalculateFromTripsAsync(tripA.Trip_ID, tripB.Trip_ID));
        }

        [Fact]
        public async Task CalculateFromTrips_ZeroCoordinatesOnA_Throws()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            // Manually create a trip with zeroed coordinates
            var tripA = new SmartRide.Models.TripModel
            {
                User_ID  = 1, RideMode = "Shared", Status = "Confirmed",
                CabType  = "Mini", BookingDate = DateTime.Now,
                TotalFare = "100", OriginalFare = "100", Distance = "5",
                PickupLat = 0, PickupLng = 0, DropLat = 0, DropLng = 0,
                Driver_ID = 1
            };
            db.Trips.Add(tripA);
            db.SaveChanges();

            var tripB = TestDbFactory.MakeTrip(db, 2,
                9.9400, Lng, 9.9800, Lng, "Pending", "Shared", null, null);

            var engine = MakeEngine(db);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.CalculateFromTripsAsync(tripA.Trip_ID, tripB.Trip_ID));
        }

        [Fact]
        public async Task CalculateFromTrips_CurrentFareUsedForPayment_LessThanOriginal()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var tripA = TestDbFactory.MakeTrip(db, 1, South, Lng, North, Lng,
                "Confirmed", "Shared", 1, "g4");
            var tripB = TestDbFactory.MakeTrip(db, 2,
                9.9400, Lng, 9.9800, Lng, "Pending", "Shared", null, null);

            var result = await MakeEngine(db).CalculateFromTripsAsync(
                tripA.Trip_ID, tripB.Trip_ID);

            // CurrentFare is what gets charged — must be ≤ OriginalFare
            Assert.True(result.PassengerA.CurrentFare <= result.PassengerA.OriginalFare);
            Assert.True(result.PassengerB.CurrentFare <= result.PassengerB.OriginalFare);
        }
    }
}
