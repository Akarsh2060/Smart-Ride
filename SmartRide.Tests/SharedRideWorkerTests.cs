using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartRide.Hubs;
using SmartRide.Models;
using SmartRide.Services;
using SmartRide.Tests.Helpers;
using Xunit;

namespace SmartRide.Tests
{
    /// <summary>
    /// Tests for SharedRideMatchingWorker, RideLockWorker, FareUpdateWorker
    /// and UpdateGroupFaresAsync — using EF InMemory + a no-op SignalR hub.
    /// </summary>
    public class SharedRideWorkerTests
    {
        private const double AnchorPickLat = 9.9300, AnchorPickLng = 76.2600;
        private const double AnchorDropLat = 10.0900, AnchorDropLng = 76.2600;
        private const double GoodPickLat   = 9.9400, GoodPickLng   = 76.2600;
        private const double GoodDropLat   = 10.0800, GoodDropLng   = 76.2600;

        // ── DI / scope helpers ────────────────────────────────────────────────

        private static ServiceProvider BuildProvider(
            string dbName,
            Action<SharedRideMatchingOptions>? configure = null,
            RecordingHubContext? hub = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<ApplicationDbContext>(o =>
                o.UseInMemoryDatabase(dbName));

            var opts = new SharedRideMatchingOptions();
            configure?.Invoke(opts);
            services.AddSingleton(Options.Create(opts));

            services.AddScoped<ISharedRideMatchingService, SharedRideMatchingService>();
            var hubCtx = hub ?? new RecordingHubContext();
            services.AddSingleton<IHubContext<TripHub>>(hubCtx);
            services.AddScoped<ISharedRideRealtimeService, SharedRideRealtimeService>();
            services.AddScoped<ISharedRideReservationService, SharedRideReservationService>();

            return services.BuildServiceProvider();
        }

        private static SharedRideMatchingService MakeMatchingService(ApplicationDbContext db)
            => new(db, OptionsFactory.Default(), NullLogger<SharedRideMatchingService>.Instance);

        // ── Options ───────────────────────────────────────────────────────────

        [Fact]
        public void DefaultOptions_WorkerIntervals_AreSane()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.True(opts.BackgroundScanIntervalSeconds >= 5);
            Assert.True(opts.RideLockIntervalSeconds >= 2);
            Assert.True(opts.FareUpdateIntervalSeconds >= 5);
            Assert.True(opts.WorkerMaxRetries >= 1);
        }

        // ── UpdateGroupFaresAsync ─────────────────────────────────────────────

        [Fact]
        public async Task UpdateGroupFares_RecalculatesWhenPassengerCountChanges()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var group = new SharedRideGroup
            {
                GroupKey = "fare001", GroupStatus = "Open", CabType = "Mini"
            };
            db.SharedRideGroups.Add(group);
            db.SaveChanges();

            var t1 = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                groupKey: "fare001");
            var t2 = TestDbFactory.MakeTrip(db, 2,
                GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                status: "Confirmed", groupKey: "fare001");

            // Two slots with identical distances; CurrentFare set as if solo (n=1)
            decimal soloish = SharedRideGeoHelper.SharedFare(5, 5, 1, 50m, 10m);
            db.SharedRidePassengers.AddRange(
                new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = t1.Trip_ID, UserId = 1,
                    OriginalFare = 150m, CurrentFare = soloish, PrivateDistanceKm = 5m,
                    SharedDistanceKm = 5m, SlotStatus = "Active",
                    PickupLat = AnchorPickLat, PickupLng = AnchorPickLng,
                    DropLat = AnchorDropLat, DropLng = AnchorDropLng
                },
                new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = t2.Trip_ID, UserId = 2,
                    OriginalFare = 150m, CurrentFare = soloish, PrivateDistanceKm = 5m,
                    SharedDistanceKm = 5m, SlotStatus = "Active",
                    PickupLat = GoodPickLat, PickupLng = GoodPickLng,
                    DropLat = GoodDropLat, DropLng = GoodDropLng
                });
            db.SaveChanges();

            var svc = MakeMatchingService(db);
            var result = await svc.UpdateGroupFaresAsync(group.Id);

            Assert.True(result.Success);
            Assert.True(result.FaresChanged);
            Assert.Equal(2, result.Changes.Count);

            decimal expectedShared = SharedRideGeoHelper.SharedFare(5, 5, 2, 50m, 10m);
            Assert.All(result.Changes, c => Assert.Equal(expectedShared, c.NewFare));
        }

        [Fact]
        public async Task UpdateGroupFares_Idempotent_NoChangeOnSecondPass()
        {
            var db = TestDbFactory.Create();
            TestDbFactory.SeedMiniCab(db);
            TestDbFactory.SeedDriver(db);

            var group = new SharedRideGroup
            {
                GroupKey = "fare002", GroupStatus = "Locked", CabType = "Mini"
            };
            db.SharedRideGroups.Add(group);
            db.SaveChanges();

            var t1 = TestDbFactory.MakeTrip(db, 1,
                AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                groupKey: "fare002");

            decimal fare = SharedRideGeoHelper.SharedFare(8, 2, 1, 50m, 10m);
            db.SharedRidePassengers.Add(new SharedRidePassenger
            {
                SharedRideGroupId = group.Id, TripId = t1.Trip_ID, UserId = 1,
                OriginalFare = 150m, CurrentFare = fare, PrivateDistanceKm = 8m,
                SharedDistanceKm = 2m, SlotStatus = "Active",
                PickupLat = AnchorPickLat, PickupLng = AnchorPickLng,
                DropLat = AnchorDropLat, DropLng = AnchorDropLng
            });
            db.SaveChanges();

            var svc = MakeMatchingService(db);
            var first  = await svc.UpdateGroupFaresAsync(group.Id);
            var second = await svc.UpdateGroupFaresAsync(group.Id);

            Assert.True(first.Success);
            Assert.True(second.Success);
            Assert.False(second.FaresChanged);
            Assert.Empty(second.Changes);
        }

        [Fact]
        public async Task UpdateGroupFares_MissingGroup_ReturnsFailure()
        {
            var db = TestDbFactory.Create();
            var svc = MakeMatchingService(db);
            var result = await svc.UpdateGroupFaresAsync(9999);
            Assert.False(result.Success);
            Assert.Contains("not found", result.ErrorReason);
        }

        // ── SharedRideMatchingWorker ──────────────────────────────────────────

        [Fact]
        public async Task MatchingWorker_EnrollsBestCandidate()
        {
            string dbName = Guid.NewGuid().ToString();
            await using var sp = BuildProvider(dbName);

            int anchorId, candId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                // Seed the group
                var grp = new SharedRideGroup { GroupKey = "mw001", GroupStatus = "Open", CabType = "Mini" };
                db.SharedRideGroups.Add(grp);
                db.SaveChanges();

                var anchor = TestDbFactory.MakeTrip(db, 1,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "mw001");
                anchor.DriverCurrentLat = AnchorPickLat;
                anchor.DriverCurrentLng = AnchorPickLng;

                var cand = TestDbFactory.MakeTrip(db, 2,
                    GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                    status: "Pending", rideMode: "Shared", driverId: null);
                db.SaveChanges();

                anchorId = anchor.Trip_ID;
                candId   = cand.Trip_ID;
            }

            var worker = new SharedRideMatchingWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<SharedRideMatchingWorker>.Instance);

            await worker.ProcessOnceAsync();

            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var reservationService = scope.ServiceProvider.GetRequiredService<ISharedRideReservationService>();

                // Confirm the created reservation
                var res = await db.SharedRideReservations.FirstOrDefaultAsync(r => r.CandidateTripId == candId);
                Assert.NotNull(res);

                await reservationService.DriverAcceptReservationAsync(res!.Id, 1);
                await reservationService.PassengerConfirmReservationAsync(res.Id, 2);

                var enrolled = await db.Trips.FindAsync(candId);
                Assert.NotNull(enrolled);
                Assert.Equal("mw001", enrolled!.SharedRideGroupId);
                Assert.Equal(1, enrolled.Driver_ID);
            }
        }

        [Fact]
        public async Task MatchingWorker_SkipsLockedAnchors()
        {
            string dbName = Guid.NewGuid().ToString();
            await using var sp = BuildProvider(dbName);

            int candId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                var anchor = TestDbFactory.MakeTrip(db, 1,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "mw002");
                anchor.RideLocked = true;
                anchor.DriverCurrentLat = AnchorPickLat;
                anchor.DriverCurrentLng = AnchorPickLng;

                var cand = TestDbFactory.MakeTrip(db, 2,
                    GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                    status: "Pending", rideMode: "Shared", driverId: null);
                db.SaveChanges();
                candId = cand.Trip_ID;
            }

            var worker = new SharedRideMatchingWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<SharedRideMatchingWorker>.Instance);

            await worker.ProcessOnceAsync();

            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var cand = await db.Trips.FindAsync(candId);
                Assert.Null(cand!.SharedRideGroupId);
            }
        }

        // ── RideLockWorker ────────────────────────────────────────────────────

        [Fact]
        public async Task RideLockWorker_LocksWhenDriverAtPickup()
        {
            string dbName = Guid.NewGuid().ToString();
            // PickupRadiusKm constant in RideLockWorker is 0.2 km — place driver exactly on pickup
            await using var sp = BuildProvider(dbName);

            int tripId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                var group = new SharedRideGroup
                {
                    GroupKey = "lock001", GroupStatus = "Open", CabType = "Mini", DriverId = 1
                };
                db.SharedRideGroups.Add(group);
                db.SaveChanges();

                var trip = TestDbFactory.MakeTrip(db, 1,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "lock001");
                // Driver sitting exactly on the pickup — well within 0.2 km threshold
                trip.DriverCurrentLat = AnchorPickLat;
                trip.DriverCurrentLng = AnchorPickLng;
                trip.RideLocked = false;
                db.SaveChanges();

                // Add a passenger slot so the worker sees an active passenger
                db.SharedRidePassengers.Add(new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = trip.Trip_ID, UserId = 1,
                    OriginalFare = 100m, CurrentFare = 100m,
                    PrivateDistanceKm = 5m, SharedDistanceKm = 3m, SlotStatus = "Active",
                    PickupLat = AnchorPickLat, PickupLng = AnchorPickLng,
                    DropLat = AnchorDropLat, DropLng = AnchorDropLng
                });
                db.SaveChanges();
                tripId = trip.Trip_ID;
            }

            // Constructor: (IServiceProvider, IOptions, ILogger)
            var worker = new RideLockWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<RideLockWorker>.Instance);

            await worker.ProcessOnceAsync();

            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var trip = await db.Trips.FindAsync(tripId);
                var group = await db.SharedRideGroups
                    .FirstAsync(g => g.GroupKey == "lock001");

                Assert.True(trip!.RideLocked == true);
                Assert.Equal("Locked", group.GroupStatus);
                Assert.NotNull(group.LockedAt);
            }
        }

        [Fact]
        public async Task RideLockWorker_DoesNotLockWhenDriverFarFromPickup()
        {
            string dbName = Guid.NewGuid().ToString();
            await using var sp = BuildProvider(dbName);

            int tripId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                var group = new SharedRideGroup
                {
                    GroupKey = "lock002", GroupStatus = "Open", CabType = "Mini", DriverId = 1
                };
                db.SharedRideGroups.Add(group);
                db.SaveChanges();

                var trip = TestDbFactory.MakeTrip(db, 1,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "lock002");
                // Driver ~5 km south of pickup — far outside 0.2 km threshold
                trip.DriverCurrentLat = AnchorPickLat - 0.045;
                trip.DriverCurrentLng = AnchorPickLng;
                trip.RideLocked = false;
                db.SaveChanges();

                db.SharedRidePassengers.Add(new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = trip.Trip_ID, UserId = 1,
                    OriginalFare = 100m, CurrentFare = 100m,
                    PrivateDistanceKm = 5m, SharedDistanceKm = 3m, SlotStatus = "Active",
                    PickupLat = AnchorPickLat, PickupLng = AnchorPickLng,
                    DropLat = AnchorDropLat, DropLng = AnchorDropLng
                });
                db.SaveChanges();
                tripId = trip.Trip_ID;
            }

            var worker = new RideLockWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<RideLockWorker>.Instance);

            await worker.ProcessOnceAsync();

            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var trip = await db.Trips.FindAsync(tripId);
                Assert.True(trip!.RideLocked != true);

                var group = await db.SharedRideGroups.FirstAsync(g => g.GroupKey == "lock002");
                Assert.Equal("Open", group.GroupStatus);
            }
        }

        [Fact]
        public async Task RideLockWorker_Idempotent_AlreadyLockedGroup()
        {
            string dbName = Guid.NewGuid().ToString();
            await using var sp = BuildProvider(dbName);

            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                db.SharedRideGroups.Add(new SharedRideGroup
                {
                    GroupKey = "lock003", GroupStatus = "Locked",
                    CabType = "Mini", DriverId = 1, LockedAt = DateTime.UtcNow
                });
                db.SaveChanges();

                var trip = TestDbFactory.MakeTrip(db, 1,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    status: "Confirmed", rideMode: "Shared", driverId: 1, groupKey: "lock003");
                trip.RideLocked = true;
                trip.DriverCurrentLat = AnchorPickLat;
                trip.DriverCurrentLng = AnchorPickLng;
                db.SaveChanges();
            }

            var worker = new RideLockWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<RideLockWorker>.Instance);

            // Must not throw
            await worker.ProcessOnceAsync();
        }

        // ── FareUpdateWorker ──────────────────────────────────────────────────

        [Fact]
        public async Task FareUpdateWorker_UpdatesFaresWhenStale()
        {
            string dbName = Guid.NewGuid().ToString();
            await using var sp = BuildProvider(dbName);

            int gId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                var group = new SharedRideGroup
                {
                    GroupKey = "fu001", GroupStatus = "Open", CabType = "Mini"
                };
                db.SharedRideGroups.Add(group);
                db.SaveChanges();
                gId = group.Id;

                var t1 = TestDbFactory.MakeTrip(db, 10,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    groupKey: "fu001");
                var t2 = TestDbFactory.MakeTrip(db, 20,
                    GoodPickLat, GoodPickLng, GoodDropLat, GoodDropLng,
                    groupKey: "fu001");

                // Set CurrentFare as if n=1 (solo) — intentionally stale for n=2
                decimal soloish = SharedRideGeoHelper.SharedFare(5, 5, 1, 50m, 10m);
                db.SharedRidePassengers.AddRange(
                    new SharedRidePassenger
                    {
                        SharedRideGroupId = group.Id, TripId = t1.Trip_ID, UserId = 10,
                        OriginalFare = 150m, CurrentFare = soloish,
                        PrivateDistanceKm = 5m, SharedDistanceKm = 5m, SlotStatus = "Active",
                        PickupLat = AnchorPickLat, PickupLng = AnchorPickLng,
                        DropLat = AnchorDropLat, DropLng = AnchorDropLng
                    },
                    new SharedRidePassenger
                    {
                        SharedRideGroupId = group.Id, TripId = t2.Trip_ID, UserId = 20,
                        OriginalFare = 150m, CurrentFare = soloish,
                        PrivateDistanceKm = 5m, SharedDistanceKm = 5m, SlotStatus = "Active",
                        PickupLat = GoodPickLat, PickupLng = GoodPickLng,
                        DropLat = GoodDropLat, DropLng = GoodDropLng
                    });
                db.SaveChanges();
            }

            // Constructor: (IServiceProvider, IOptions, ILogger)
            var worker = new FareUpdateWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<FareUpdateWorker>.Instance);

            await worker.ProcessOnceAsync();

            // Fares should now match the n=2 formula
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                decimal expected = SharedRideGeoHelper.SharedFare(5, 5, 2, 50m, 10m);
                var slots = await db.SharedRidePassengers
                    .Where(p => p.SharedRideGroupId == gId)
                    .ToListAsync();
                Assert.All(slots, s => Assert.Equal(expected, s.CurrentFare));
            }
        }

        [Fact]
        public async Task FareUpdateWorker_SkipsGroupsWithOnlyOnePassenger()
        {
            string dbName = Guid.NewGuid().ToString();
            await using var sp = BuildProvider(dbName);

            int gId;
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                TestDbFactory.SeedMiniCab(db);
                TestDbFactory.SeedDriver(db);

                var group = new SharedRideGroup
                {
                    GroupKey = "fu002", GroupStatus = "Active", CabType = "Mini"
                };
                db.SharedRideGroups.Add(group);
                db.SaveChanges();
                gId = group.Id;

                var t1 = TestDbFactory.MakeTrip(db, 11,
                    AnchorPickLat, AnchorPickLng, AnchorDropLat, AnchorDropLng,
                    groupKey: "fu002");

                decimal fare = SharedRideGeoHelper.SharedFare(8, 2, 1, 50m, 10m);
                db.SharedRidePassengers.Add(new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id, TripId = t1.Trip_ID, UserId = 11,
                    OriginalFare = 150m, CurrentFare = fare,
                    PrivateDistanceKm = 8m, SharedDistanceKm = 2m, SlotStatus = "Active",
                    PickupLat = AnchorPickLat, PickupLng = AnchorPickLng,
                    DropLat = AnchorDropLat, DropLng = AnchorDropLng
                });
                db.SaveChanges();
            }

            var worker = new FareUpdateWorker(
                sp,
                sp.GetRequiredService<IOptions<SharedRideMatchingOptions>>(),
                NullLogger<FareUpdateWorker>.Instance);

            // Should not throw and should skip the single-passenger group
            await worker.ProcessOnceAsync();

            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                // Fare must be unchanged (worker skips solo groups)
                decimal expected = SharedRideGeoHelper.SharedFare(8, 2, 1, 50m, 10m);
                var slot = await db.SharedRidePassengers
                    .FirstAsync(p => p.SharedRideGroupId == gId);
                Assert.Equal(expected, slot.CurrentFare);
            }
        }
    }

    /// <summary>
    /// Minimal <see cref="IHubContext{TripHub}"/> double that records SendAsync calls.
    /// </summary>
    internal sealed class RecordingHubContext : IHubContext<TripHub>
    {
        public List<(string Group, string Method, object? Arg)> Sent { get; } = new();

        public IHubClients Clients { get; }
        public IGroupManager Groups { get; } = new NoOpGroupManager();

        public RecordingHubContext()
        {
            Clients = new RecordingHubClients(this);
        }

        private sealed class RecordingHubClients : IHubClients
        {
            private readonly RecordingHubContext _owner;
            public RecordingHubClients(RecordingHubContext owner) => _owner = owner;

            public IClientProxy All => new RecordingProxy(_owner, "All");
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds)
                => All;
            public IClientProxy Client(string connectionId)
                => new RecordingProxy(_owner, connectionId);
            public IClientProxy Clients(IReadOnlyList<string> connectionIds)
                => All;
            public IClientProxy Group(string groupName)
                => new RecordingProxy(_owner, groupName);
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds)
                => Group(groupName);
            public IClientProxy Groups(IReadOnlyList<string> groupNames)
                => All;
            public IClientProxy User(string userId)
                => new RecordingProxy(_owner, userId);
            public IClientProxy Users(IReadOnlyList<string> userIds)
                => All;
        }

        private sealed class RecordingProxy : IClientProxy
        {
            private readonly RecordingHubContext _owner;
            private readonly string _group;

            public RecordingProxy(RecordingHubContext owner, string group)
            {
                _owner = owner;
                _group = group;
            }

            public Task SendCoreAsync(
                string method,
                object?[] args,
                CancellationToken cancellationToken = default)
            {
                _owner.Sent.Add((_group, method, args.Length > 0 ? args[0] : null));
                return Task.CompletedTask;
            }
        }

        private sealed class NoOpGroupManager : IGroupManager
        {
            public Task AddToGroupAsync(
                string connectionId, string groupName,
                CancellationToken cancellationToken = default)
                => Task.CompletedTask;

            public Task RemoveFromGroupAsync(
                string connectionId, string groupName,
                CancellationToken cancellationToken = default)
                => Task.CompletedTask;
        }
    }
}
