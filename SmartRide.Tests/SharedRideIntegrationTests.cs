using Microsoft.Extensions.Logging.Abstractions;
using SmartRide.Models;
using SmartRide.Services;
using SmartRide.Tests.Helpers;
using Xunit;

namespace SmartRide.Tests
{
    /// <summary>
    /// Cancellation, navigation plan, and payment-field integration tests
    /// for Dynamic Shared Ride (Phase 6+).
    /// </summary>
    public class SharedRideIntegrationTests
    {
        private const double APickLat = 9.9300, APickLng = 76.2600;
        private const double ADropLat = 9.9900, ADropLng = 76.2600;
        private const double BPickLat = 9.9400, BPickLng = 76.2650;
        private const double BDropLat = 9.9800, BDropLng = 76.2650;

        private static SharedRideMatchingService Svc(ApplicationDbContext db) =>
            new(db, OptionsFactory.Default(), NullLogger<SharedRideMatchingService>.Instance);

        private static (SharedRideGroup group, TripModel a, TripModel b) SeedTwoPassengerGroup(
            ApplicationDbContext db)
        {
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var group = new SharedRideGroup
            {
                GroupKey = "int001", GroupStatus = "Open", CabType = "Mini", DriverId = 1
            };
            db.SharedRideGroups.Add(group);
            db.SaveChanges();

            var a = TestDbFactory.MakeTrip(db, 1, APickLat, APickLng, ADropLat, ADropLng,
                status: "Confirmed", groupKey: "int001");
            var b = TestDbFactory.MakeTrip(db, 2, BPickLat, BPickLng, BDropLat, BDropLng,
                status: "Confirmed", groupKey: "int001");

            db.SharedRidePassengers.AddRange(
                new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = a.Trip_ID, UserId = 1,
                    OriginalFare = 150m, CurrentFare = 100m, Savings = 50m,
                    SavingsPercentage = 33.33m,
                    PrivateDistanceKm = 3m, SharedDistanceKm = 5m, SlotStatus = "Active",
                    JoinedAt = DateTime.UtcNow.AddMinutes(-5),
                    PickupLat = APickLat, PickupLng = APickLng,
                    DropLat = ADropLat, DropLng = ADropLng
                },
                new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = b.Trip_ID, UserId = 2,
                    OriginalFare = 140m, CurrentFare = 95m, Savings = 45m,
                    SavingsPercentage = 32.14m,
                    PrivateDistanceKm = 2m, SharedDistanceKm = 5m, SlotStatus = "Active",
                    JoinedAt = DateTime.UtcNow.AddMinutes(-1),
                    PickupLat = BPickLat, PickupLng = BPickLng,
                    DropLat = BDropLat, DropLng = BDropLng
                });
            db.SaveChanges();
            return (group, a, b);
        }

        [Fact]
        public async Task CancelPassengerB_RestoresPassengerA_Fare()
        {
            var db = TestDbFactory.Create();
            var (group, a, b) = SeedTwoPassengerGroup(db);
            var svc = Svc(db);

            var result = await svc.CancelSharedPassengerAsync(b.Trip_ID, userId: 2);

            Assert.True(result.Success);
            Assert.True(result.PassengerRemoved);
            Assert.False(result.GroupDissolved);

            var tripB = await db.Trips.FindAsync(b.Trip_ID);
            Assert.Equal("Cancelled", tripB!.Status);

            var slotA = db.SharedRidePassengers
                .First(p => p.TripId == a.Trip_ID);
            Assert.Equal("Active", slotA.SlotStatus);
            // Solo restored when only one remains
            Assert.Equal(slotA.OriginalFare, slotA.CurrentFare);
            Assert.Equal(0m, slotA.Savings);
        }

        [Fact]
        public async Task CancelPassengerA_DissolvesEntireGroup()
        {
            var db = TestDbFactory.Create();
            var (group, a, b) = SeedTwoPassengerGroup(db);
            var svc = Svc(db);

            var result = await svc.CancelSharedPassengerAsync(a.Trip_ID, userId: 1);

            Assert.True(result.Success);
            Assert.True(result.GroupDissolved);

            Assert.Equal("Cancelled", (await db.Trips.FindAsync(a.Trip_ID))!.Status);
            Assert.Equal("Cancelled", (await db.Trips.FindAsync(b.Trip_ID))!.Status);
            Assert.Equal("Cancelled", (await db.SharedRideGroups.FindAsync(group.Id))!.GroupStatus);
            Assert.All(
                db.SharedRidePassengers.Where(p => p.SharedRideGroupId == group.Id),
                p => Assert.Equal("Cancelled", p.SlotStatus));
        }

        [Fact]
        public async Task Cancel_UnauthorizedUser_Fails()
        {
            var db = TestDbFactory.Create();
            var (_, a, _) = SeedTwoPassengerGroup(db);
            var svc = Svc(db);

            var result = await svc.CancelSharedPassengerAsync(a.Trip_ID, userId: 999);
            Assert.False(result.Success);
            Assert.Contains("Unauthorized", result.ErrorReason);
        }

        [Fact]
        public async Task GetNavigationPlan_ReturnsPickupThenDropOrder()
        {
            var db = TestDbFactory.Create();
            var (_, a, _) = SeedTwoPassengerGroup(db);
            var svc = Svc(db);

            var plan = await svc.GetNavigationPlanAsync(a.Trip_ID);

            Assert.NotNull(plan);
            Assert.Equal(2, plan!.PassengerCount);
            Assert.Equal(4, plan.Stops.Count);
            Assert.Equal("Pickup", plan.Stops[0].StopType);
            Assert.Equal("Pickup", plan.Stops[1].StopType);
            Assert.Equal("Drop", plan.Stops[2].StopType);
            Assert.Equal("Drop", plan.Stops[3].StopType);
            Assert.Equal(1, plan.Stops[0].AnonymousIndex);
            Assert.Equal(2, plan.Stops[1].AnonymousIndex);
            Assert.True(plan.EstimatedEtaMinutes > 0);
        }

        [Fact]
        public async Task ConcurrentCancel_IsIdempotent()
        {
            var db = TestDbFactory.Create();
            var (_, _, b) = SeedTwoPassengerGroup(db);
            var svc = Svc(db);

            var r1 = await svc.CancelSharedPassengerAsync(b.Trip_ID, 2);
            var r2 = await svc.CancelSharedPassengerAsync(b.Trip_ID, 2);

            Assert.True(r1.Success);
            Assert.True(r2.Success);
        }

        [Fact]
        public void Payment_StoresAdjustmentFields()
        {
            var payment = new Payment
            {
                Trip_ID = 1,
                OriginalFare = 420m,
                CurrentFare = 300m,
                AmountCharged = 300m,
                DiscountAmount = 120m,
                Savings = 120m,
                SavingsPercentage = 28.57m,
                PaymentAdjustmentReason = "SharedRideDiscount",
                Status = "Pending"
            };

            Assert.Equal(420m, payment.OriginalFare);
            Assert.Equal(300m, payment.CurrentFare);
            Assert.Equal("SharedRideDiscount", payment.PaymentAdjustmentReason);
            Assert.True(payment.OriginalFare > payment.CurrentFare);
        }

        [Fact]
        public async Task UpdateGroupFares_SetsSavingsPercentage()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var group = new SharedRideGroup
            {
                GroupKey = "pct01", GroupStatus = "Open", CabType = "Mini"
            };
            db.SharedRideGroups.Add(group);
            db.SaveChanges();

            var t1 = TestDbFactory.MakeTrip(db, 1, APickLat, APickLng, ADropLat, ADropLng,
                groupKey: "pct01");
            db.SharedRidePassengers.Add(new SharedRidePassenger
            {
                SharedRideGroupId = group.Id, TripId = t1.Trip_ID, UserId = 1,
                OriginalFare = 200m, CurrentFare = 200m,
                PrivateDistanceKm = 5m, SharedDistanceKm = 5m, SlotStatus = "Active",
                PickupLat = APickLat, PickupLng = APickLng,
                DropLat = ADropLat, DropLng = ADropLng
            });
            db.SaveChanges();

            // Add second passenger with stale solo fares so recalc changes
            var t2 = TestDbFactory.MakeTrip(db, 2, BPickLat, BPickLng, BDropLat, BDropLng,
                groupKey: "pct01");
            db.SharedRidePassengers.Add(new SharedRidePassenger
            {
                SharedRideGroupId = group.Id, TripId = t2.Trip_ID, UserId = 2,
                OriginalFare = 180m, CurrentFare = 180m,
                PrivateDistanceKm = 4m, SharedDistanceKm = 5m, SlotStatus = "Active",
                PickupLat = BPickLat, PickupLng = BPickLng,
                DropLat = BDropLat, DropLng = BDropLng
            });
            db.SaveChanges();

            var result = await Svc(db).UpdateGroupFaresAsync(group.Id);
            Assert.True(result.Success);

            var slots = db.SharedRidePassengers
                .Where(p => p.SharedRideGroupId == group.Id)
                .ToList();
            Assert.All(slots, s => Assert.True(s.SavingsPercentage >= 0));
            Assert.All(slots, s => Assert.True(s.CurrentFare <= s.OriginalFare));
        }
    }
}
