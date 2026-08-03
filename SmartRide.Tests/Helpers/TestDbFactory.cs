using Microsoft.EntityFrameworkCore;
using SmartRide.Models;

namespace SmartRide.Tests.Helpers
{
    /// <summary>
    /// Creates an in-memory ApplicationDbContext for unit tests.
    /// Each call produces a fresh isolated database.
    /// </summary>
    internal static class TestDbFactory
    {
        public static ApplicationDbContext Create(string? dbName = null)
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(dbName ?? Guid.NewGuid().ToString())
                .Options;
            return new ApplicationDbContext(options);
        }

        /// <summary>Seeds a CabType row for use in matching tests.</summary>
        public static CabType SeedMiniCab(ApplicationDbContext db)
        {
            var cab = new CabType
            {
                Id = 1, Name = "Mini",
                BaseFare = 50m, PerKmFare = 10m, Capacity = 4, Status = "Active"
            };
            db.CabTypes.Add(cab);
            db.SaveChanges();
            return cab;
        }

        /// <summary>Seeds a minimal driver row.</summary>
        public static DriverViewModel SeedDriver(ApplicationDbContext db, int driverId = 1)
        {
            var driver = new DriverViewModel
            {
                DriverId      = driverId,
                Name          = "Test Driver",
                Email         = $"driver{driverId}@test.com",
                IsVerified    = "Approved",
                AccountStatus = "Active",
                IsActive      = true,
                IsAvailable   = true,
                CabTypeId     = 1
            };
            db.Drivers.Add(driver);
            db.SaveChanges();
            return driver;
        }

        /// <summary>
        /// Builds a TripModel with GPS coords set and realistic defaults.
        /// </summary>
        public static TripModel MakeTrip(
            ApplicationDbContext db,
            int userId,
            double pickLat, double pickLng,
            double dropLat, double dropLng,
            string status      = "Confirmed",
            string rideMode    = "Shared",
            int?   driverId    = 1,
            string? groupKey   = null,
            int seats          = 1)
        {
            var trip = new TripModel
            {
                User_ID         = userId,
                RideMode        = rideMode,
                Status          = status,
                CabType         = "Mini",
                PickupLat       = pickLat,
                PickupLng       = pickLng,
                DropLat         = dropLat,
                DropLng         = dropLng,
                PickupLocation  = "Pickup",
                Destination     = "Drop",
                Distance        = "10.00",
                TotalFare       = "150.00",
                OriginalFare    = "150.00",
                Driver_ID       = driverId,
                Seats           = seats,
                BookingDate     = DateTime.Now,
                SharedRideGroupId = groupKey
            };
            db.Trips.Add(trip);
            db.SaveChanges();
            return trip;
        }
    }
}
