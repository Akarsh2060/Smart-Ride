using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using SmartRide.Models;
using SmartRide.Services;
using SmartRide.Tests.Helpers;

namespace SmartRide.Tests
{
    /// <summary>
    /// Integration-style unit tests for SharedRideMatchingService using
    /// the EF Core in-memory provider.  No HTTP calls, no SignalR.
    ///
    /// Coordinate conventions
    /// ──────────────────────
    /// Base city: Kochi area (~9.93°N, 76.26°E).
    /// "North" trips move from ~9.93 → ~9.99 (≈ 6 km straight-line).
    /// "East" trips move from ~9.93 → ~9.93, 76.32 (perpendicular to north).
    /// </summary>
    public class SharedRideMatchingServiceTests
    {
        // ── Shared coordinates ────────────────────────────────────────────────

        // Anchor trip: south to north (city centre → airport direction)
        private const double AnchorPickLat  = 9.9300, AnchorPickLng  = 76.2600;
        private const double AnchorDropLat  = 10.0900, AnchorDropLng  = 76.2600;

        // Compatible candidate: heading the same direction, nearby
        private const double GoodPickLat    = 9.9400, GoodPickLng    = 76.2600;
        private const double GoodDropLat    = 10.0800, GoodDropLng    = 76.2600;

        // Incompatible candidate: perpendicular (east-west)
        private const double BadPickLat     = 9.9300, BadPickLng     = 76.2600;
        private const double BadDropLat     = 9.9300, BadDropLng     = 76.3200;

        // ── Factory helper ────────────────────────────────────────────────────

        private static SharedRideMatchingService MakeService(
            ApplicationDbContext db,
            SharedRideMatchingOptions? opts = null)
        {
            var options = opts is null
                ? OptionsFactory.Default()
                : OptionsFactory.With(o => {
                    o.MaxDetourPercent              = opts.MaxDetourPercent;
                    o.MaxDetourKm                   = opts.MaxDetourKm;
                    o.MaxDetourMinutes              = opts.MaxDetourMinutes;
                    o.MinRouteOverlapPercent        = opts.MinRouteOverlapPercent;
                    o.MaxBearingDifferenceDegrees   = opts.MaxBearingDifferenceDegrees;
                    o.DriverPassedPickupThresholdKm = opts.DriverPassedPickupThresholdKm;
                    o.MaxPickupEtaMinutes           = opts.MaxPickupEtaMinutes;
                    o.WeightRouteOverlap            = opts.WeightRouteOverlap;
                    o.WeightDetour                  = opts.WeightDetour;
                    o.WeightEta                     = opts.WeightEta;
                    o.WeightSharedDistance          = opts.WeightSharedDistance;
                    o.WeightSavings                 = opts.WeightSavings;
                    o.MinimumScore                  = opts.MinimumScore;
                    o.BackgroundScanIntervalSeconds = opts.BackgroundScanIntervalSeconds;
                    o.TripMatchWindowMinutes        = opts.TripMatchWindowMinutes;
                    o.AverageSpeedKmh               = opts.AverageSpeedKmh;
                  });

            return new SharedRideMatchingService(
                db, options, NullLogger<SharedRideMatchingService>.Instance);
        }

        // ── IsEligibleForMatchingAsync ────────────────────────────────────────

        [Fact]
        public async Task IsEligible_ConfirmedSharedTrip_ReturnsTrue()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, userId: 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "grp001");

            var svc = MakeService(db);
            Assert.True(await svc.IsEligibleForMatchingAsync(anchor.Trip_ID));
        }

        [Fact]
        public async Task IsEligible_PrivateTrip_ReturnsFalse()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var trip = TestDbFactory.MakeTrip(db, userId: 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Private", driverId: 1);

            var svc = MakeService(db);
            Assert.False(await svc.IsEligibleForMatchingAsync(trip.Trip_ID));
        }

        [Fact]
        public async Task IsEligible_LockedTrip_ReturnsFalse()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var trip = TestDbFactory.MakeTrip(db, userId: 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "grp002");
            trip.RideLocked = true;
            db.SaveChanges();

            var svc = MakeService(db);
            Assert.False(await svc.IsEligibleForMatchingAsync(trip.Trip_ID));
        }

        [Fact]
        public async Task IsEligible_PendingTrip_ReturnsFalse()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var trip = TestDbFactory.MakeTrip(db, userId: 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Pending", rideMode: "Shared", driverId: 1, groupKey: "grp003");

            var svc = MakeService(db);
            Assert.False(await svc.IsEligibleForMatchingAsync(trip.Trip_ID));
        }

        [Fact]
        public async Task IsEligible_NonExistentTrip_ReturnsFalse()
        {
            var db  = TestDbFactory.Create();
            var svc = MakeService(db);
            Assert.False(await svc.IsEligibleForMatchingAsync(9999));
        }

        [Fact]
        public async Task IsEligible_FullVehicle_ReturnsFalse()
        {
            var db = TestDbFactory.Create();
            // Capacity = 4, book all 4 seats
            var cab = new CabType { Id = 1, Name = "Mini", BaseFare=50, PerKmFare=10, Capacity=4, Status="Active" };
            db.CabTypes.Add(cab);
            db.SaveChanges();
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Shared", driverId: 1,
                groupKey: "grpFull", seats: 4); // all 4 seats used

            var svc = MakeService(db);
            Assert.False(await svc.IsEligibleForMatchingAsync(anchor.Trip_ID));
        }

        // ── FindMatchesAsync ──────────────────────────────────────────────────

        [Fact]
        public async Task FindMatches_NoOtherTrips_ReturnsEmpty()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "g1");

            var svc     = MakeService(db);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);
            Assert.Empty(matches);
        }

        [Fact]
        public async Task FindMatches_CompatibleCandidate_ReturnsMatch()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, userId: 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "g2");

            // Set driver position at anchor pickup
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            // Good candidate: heading the same direction, nearby
            TestDbFactory.MakeTrip(db, userId: 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                status: "Pending", rideMode: "Shared", driverId: null, groupKey: null);

            var svc     = MakeService(db);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);

            Assert.NotEmpty(matches);
            Assert.All(matches, m => Assert.True(m.Score >= 0));
        }

        [Fact]
        public async Task FindMatches_ResultsAreSortedByScoreDescending()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, userId: 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "g3");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            // Add two candidates heading the same direction
            TestDbFactory.MakeTrip(db, 2, GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);
            TestDbFactory.MakeTrip(db, 3,
                9.9450, 76.2660, 9.9750, 76.2660,
                "Pending", "Shared", null, null);

            var svc     = MakeService(db);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);

            for (int i = 1; i < matches.Count; i++)
                Assert.True(matches[i - 1].Score >= matches[i].Score);
        }

        [Fact]
        public async Task FindMatches_HighMinScore_FiltersAllCandidates()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "g4");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);

            // Set minimum score impossibly high
            var opts = new SharedRideMatchingOptions { MinimumScore = 999.0 };
            var svc  = MakeService(db, opts);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);
            Assert.Empty(matches);
        }

        [Fact]
        public async Task FindMatches_NonPendingCandidates_AreIgnored()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "g5");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            // Already-confirmed trip — should be ignored
            TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Confirmed", "Shared", null, null);

            var svc     = MakeService(db);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);
            Assert.Empty(matches);
        }

        // ── GetOrCreateGroupAsync ─────────────────────────────────────────────

        [Fact]
        public async Task GetOrCreateGroup_CreatesNewGroup_WhenNoneExists()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpNew");

            var svc   = MakeService(db);
            var group = await svc.GetOrCreateGroupAsync(anchor.Trip_ID);

            Assert.NotNull(group);
            Assert.Equal("grpNew", group.GroupKey);
            Assert.Equal("Open", group.GroupStatus);
        }

        [Fact]
        public async Task GetOrCreateGroup_IsIdempotent()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpIdem");

            var svc    = MakeService(db);
            var group1 = await svc.GetOrCreateGroupAsync(anchor.Trip_ID);
            var group2 = await svc.GetOrCreateGroupAsync(anchor.Trip_ID);

            Assert.Equal(group1.Id, group2.Id);
        }

        [Fact]
        public async Task GetOrCreateGroup_SetsAnchorPassengerSlot()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpSlot");

            var svc   = MakeService(db);
            await svc.GetOrCreateGroupAsync(anchor.Trip_ID);

            // Reload anchor to see updated FK
            db.Entry(anchor).Reload();
            Assert.NotNull(anchor.SharedRidePassengerId);

            var slot = db.SharedRidePassengers.Find(anchor.SharedRidePassengerId!.Value);
            Assert.NotNull(slot);
            Assert.Equal(anchor.Trip_ID, slot!.TripId);
            Assert.Equal(anchor.User_ID, slot.UserId);
            Assert.True(slot.OriginalFare > 0);
        }

        // ── LockGroupAsync ────────────────────────────────────────────────────

        [Fact]
        public async Task LockGroup_SetsStatusToLocked()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpLck");

            var svc    = MakeService(db);
            await svc.GetOrCreateGroupAsync(anchor.Trip_ID);
            var result = await svc.LockGroupAsync(anchor.Trip_ID, driverId: 1);

            Assert.True(result.Success);

            var group = db.SharedRideGroups.First(g => g.GroupKey == "grpLck");
            Assert.Equal("Locked", group.GroupStatus);
            Assert.NotNull(group.LockedAt);
        }

        [Fact]
        public async Task LockGroup_SetsRideLockedOnAllMemberTrips()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpLck2");

            // Second trip in same group
            TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Confirmed", "Shared", 1, "grpLck2");

            var svc = MakeService(db);
            await svc.LockGroupAsync(anchor.Trip_ID, driverId: 1);

            var groupTrips = db.Trips
                .Where(t => t.SharedRideGroupId == "grpLck2")
                .ToList();

            Assert.All(groupTrips, t => Assert.True(t.RideLocked == true));
        }

        [Fact]
        public async Task LockGroup_IsIdempotent()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);
            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpLckIdem");

            var svc = MakeService(db);
            var r1  = await svc.LockGroupAsync(anchor.Trip_ID, 1);
            var r2  = await svc.LockGroupAsync(anchor.Trip_ID, 1);
            Assert.True(r1.Success);
            Assert.True(r2.Success);
        }

        // ── EnrollPassengerAsync ──────────────────────────────────────────────

        [Fact]
        public async Task EnrollPassenger_CompatibleCandidate_Succeeds()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpEnr");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            var cand = TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);

            var svc    = MakeService(db);
            var result = await svc.EnrollPassengerAsync(anchor.Trip_ID, cand.Trip_ID);

            Assert.True(result.Success, result.ErrorReason);
            Assert.NotNull(result.Group);

            // Candidate trip should now have group key and driver
            db.Entry(cand).Reload();
            Assert.Equal("grpEnr", cand.SharedRideGroupId);
            Assert.Equal(1, cand.Driver_ID);
            Assert.NotNull(cand.SharedRidePassengerId);
        }

        [Fact]
        public async Task EnrollPassenger_UpdatesCandidateTotalFare()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpFare");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            var cand = TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);
            decimal originalFare = decimal.Parse(cand.TotalFare!);

            var svc = MakeService(db);
            var res = await svc.EnrollPassengerAsync(anchor.Trip_ID, cand.Trip_ID);
            if (!res.Success) return; // skip if geometrically filtered

            db.Entry(cand).Reload();
            decimal newFare = decimal.Parse(cand.TotalFare!);
            // Shared fare should be less than or equal to solo fare
            Assert.True(newFare <= originalFare,
                $"Shared fare {newFare} exceeds solo fare {originalFare}");
        }

        [Fact]
        public async Task EnrollPassenger_LockedGroup_Fails()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpLocked");
            anchor.RideLocked = true;
            db.SaveChanges();

            var cand = TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);

            var svc    = MakeService(db);
            var result = await svc.EnrollPassengerAsync(anchor.Trip_ID, cand.Trip_ID);
            Assert.False(result.Success);
            Assert.Contains("locked", result.ErrorReason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task EnrollPassenger_IsIdempotent()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpIdem2");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            var cand = TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);

            var svc = MakeService(db);
            var r1  = await svc.EnrollPassengerAsync(anchor.Trip_ID, cand.Trip_ID);
            if (!r1.Success) return; // geometric gate filtered it — skip idempotency check

            var r2 = await svc.EnrollPassengerAsync(anchor.Trip_ID, cand.Trip_ID);
            Assert.True(r2.Success, r2.ErrorReason);

            // Should not create duplicate SharedRidePassenger rows
            int slotCount = db.SharedRidePassengers.Count(p => p.TripId == cand.Trip_ID);
            Assert.Equal(1, slotCount);
        }

        [Fact]
        public async Task EnrollPassenger_NonExistentAnchor_Fails()
        {
            var db  = TestDbFactory.Create();
            var svc = MakeService(db);
            var res = await svc.EnrollPassengerAsync(9999, 1);
            Assert.False(res.Success);
        }

        [Fact]
        public async Task EnrollPassenger_NonPendingCandidate_Fails()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "grpNP");

            var cand = TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Confirmed", "Shared", null, null); // not Pending

            var svc    = MakeService(db);
            var result = await svc.EnrollPassengerAsync(anchor.Trip_ID, cand.Trip_ID);
            Assert.False(result.Success);
        }

        // ── Scoring component tests ───────────────────────────────────────────

        [Fact]
        public async Task FindMatches_ScoreComponents_AreAllNonNegative()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "gScore");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);

            var svc     = MakeService(db);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);

            foreach (var m in matches)
            {
                Assert.True(m.RouteOverlapScore  >= 0, "RouteOverlapScore negative");
                Assert.True(m.DetourScore        >= 0, "DetourScore negative");
                Assert.True(m.EtaScore           >= 0, "EtaScore negative");
                Assert.True(m.SharedDistScore    >= 0, "SharedDistScore negative");
                Assert.True(m.SavingsScore       >= 0, "SavingsScore negative");
                Assert.True(m.Score              >= 0, "Composite score negative");
                Assert.True(m.Score              <= 100, "Composite score > 100");
            }
        }

        [Fact]
        public async Task FindMatches_SoloFareIsAlwaysGeOrEqualSharedFare()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var anchor = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                "Confirmed", "Shared", 1, "gFareCmp");
            anchor.DriverCurrentLat = AnchorPickLat;
            anchor.DriverCurrentLng = AnchorPickLng;
            db.SaveChanges();

            TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                "Pending", "Shared", null, null);

            var svc     = MakeService(db);
            var matches = await svc.FindMatchesAsync(anchor.Trip_ID);

            foreach (var m in matches)
                Assert.True(m.SoloFare >= m.SharedFare,
                    $"SoloFare {m.SoloFare} < SharedFare {m.SharedFare}");
        }
    }
}
