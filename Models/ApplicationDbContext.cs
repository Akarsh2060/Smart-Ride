using Microsoft.EntityFrameworkCore; 
using SmartRide.Models;

namespace SmartRide.Models
{

    public class ApplicationDbContext : DbContext
    {
      
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
        {
        }

        public DbSet<UserModel> Users { get; set; }

        
        public DbSet<DriverViewModel> Drivers { get; set; }

        public DbSet<CabType> CabTypes { get; set; }
        public DbSet<VehicleModel> VehicleModels { get; set; }
        public DbSet<TripModel> Trips { get; set; }
        public DbSet<Payment> Payments { get; set; }
        public DbSet<SavedContact> SavedContacts { get; set; }
        public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
        public DbSet<TripRating> TripRatings { get; set; }
        public DbSet<SosEvent> SosEvents { get; set; }
        public DbSet<DriverCommission> DriverCommissions { get; set; }
        public DbSet<TestingLocation> TestingLocations { get; set; }

        // ── Dynamic Shared Ride ───────────────────────────────────────────────
        public DbSet<SharedRideGroup>     SharedRideGroups     { get; set; }
        public DbSet<SharedRidePassenger> SharedRidePassengers { get; set; }
        public DbSet<SharedRideReservation> SharedRideReservations { get; set; }
        public DbSet<DriverWaypoint>     DriverWaypoints     { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // SharedRideReservation indexes
            modelBuilder.Entity<SharedRideReservation>().HasIndex(r => r.ReservationKey).IsUnique();
            modelBuilder.Entity<SharedRideReservation>().HasIndex(r => r.Status);
            modelBuilder.Entity<SharedRideReservation>().HasIndex(r => r.CandidateTripId);
            modelBuilder.Entity<SharedRideReservation>().HasIndex(r => r.AnchorTripId);
            modelBuilder.Entity<SharedRideReservation>().HasIndex(r => r.DriverId);
            modelBuilder.Entity<SharedRideReservation>().HasIndex(r => r.ExpiresAt);

            // PasswordResetToken indexes
            modelBuilder.Entity<PasswordResetToken>().HasIndex(t => t.Token).IsUnique();
            modelBuilder.Entity<PasswordResetToken>().HasIndex(t => t.UserId);
            modelBuilder.Entity<PasswordResetToken>().HasIndex(t => t.DriverId);
            modelBuilder.Entity<PasswordResetToken>().ToTable(t => t.HasCheckConstraint(
                "CK_PasswordResetToken_OneAccount",
                "([UserId] IS NOT NULL AND [DriverId] IS NULL) OR ([UserId] IS NULL AND [DriverId] IS NOT NULL)"));

            // TripRating indexes
            modelBuilder.Entity<TripRating>().HasIndex(r => new { r.Trip_ID, r.Passenger_ID }).IsUnique();
            modelBuilder.Entity<TripRating>().HasIndex(r => r.Driver_ID);
            modelBuilder.Entity<TripRating>().HasIndex(r => r.CreatedAt);

            // SosEvent indexes
            modelBuilder.Entity<SosEvent>().HasIndex(e => e.ActivationTimestamp);

            // DriverCommission indexes
            modelBuilder.Entity<DriverCommission>().HasIndex(c => c.DriverId);
            modelBuilder.Entity<DriverCommission>().HasIndex(c => c.TripId);
            modelBuilder.Entity<DriverCommission>().HasIndex(c => new { c.DriverId, c.Status });

            // TestingLocation — one record per account (unique per UserId / DriverId)
            modelBuilder.Entity<TestingLocation>().HasIndex(t => t.UserId).IsUnique()
                .HasFilter("[UserId] IS NOT NULL");
            modelBuilder.Entity<TestingLocation>().HasIndex(t => t.DriverId).IsUnique()
                .HasFilter("[DriverId] IS NOT NULL");
            modelBuilder.Entity<TestingLocation>().ToTable(t => t.HasCheckConstraint(
                "CK_TestingLocation_OneAccount",
                "([UserId] IS NOT NULL AND [DriverId] IS NULL) OR ([UserId] IS NULL AND [DriverId] IS NOT NULL)"));

            // VehicleModel catalog
            modelBuilder.Entity<VehicleModel>().HasIndex(m => m.Name).IsUnique();
            modelBuilder.Entity<VehicleModel>().HasIndex(m => m.CabTypeId);
            modelBuilder.Entity<VehicleModel>()
                .HasOne(m => m.CabType)
                .WithMany()
                .HasForeignKey(m => m.CabTypeId)
                .OnDelete(DeleteBehavior.Restrict);

            // One trip → one payment (optional until ride completes)
            modelBuilder.Entity<TripModel>()
                .HasOne(t => t.Payment)
                .WithOne(p => p.Trip)
                .HasForeignKey<Payment>(p => p.Trip_ID)
                .OnDelete(DeleteBehavior.Cascade);

            // ── SharedRideGroup indexes ───────────────────────────────────────
            // GroupKey must be unique — it mirrors TripModel.SharedRideGroupId
            modelBuilder.Entity<SharedRideGroup>()
                .HasIndex(g => g.GroupKey)
                .IsUnique();

            modelBuilder.Entity<SharedRideGroup>()
                .HasIndex(g => g.GroupStatus);

            modelBuilder.Entity<SharedRideGroup>()
                .HasIndex(g => g.DriverId);

            modelBuilder.Entity<SharedRideGroup>()
                .HasIndex(g => g.CreatedAt);

            // SharedRideGroup → Driver (nullable; driver joins after group is locked)
            modelBuilder.Entity<SharedRideGroup>()
                .HasOne(g => g.Driver)
                .WithMany()
                .HasForeignKey(g => g.DriverId)
                .OnDelete(DeleteBehavior.SetNull);

            // ── SharedRidePassenger indexes ───────────────────────────────────
            // One Trip can appear in at most one SharedRidePassenger slot
            modelBuilder.Entity<SharedRidePassenger>()
                .HasIndex(p => p.TripId)
                .IsUnique();

            modelBuilder.Entity<SharedRidePassenger>()
                .HasIndex(p => p.SharedRideGroupId);

            modelBuilder.Entity<SharedRidePassenger>()
                .HasIndex(p => p.UserId);

            modelBuilder.Entity<SharedRidePassenger>()
                .HasIndex(p => p.SlotStatus);

            modelBuilder.Entity<SharedRidePassenger>()
                .HasIndex(p => new { p.SharedRideGroupId, p.SlotStatus });

            // SharedRidePassenger → SharedRideGroup
            modelBuilder.Entity<SharedRidePassenger>()
                .HasOne(p => p.Group)
                .WithMany(g => g.Passengers)
                .HasForeignKey(p => p.SharedRideGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            // TripModel ↔ SharedRidePassenger (1-to-1 from Trip side)
            // FK lives on TripModel.SharedRidePassengerId.
            // SharedRidePassenger.TripId is a separate indexed column — NOT a second FK nav;
            // it is used for look-up queries only and has no EF navigation to avoid
            // the "multiple cascade paths" error and the 1-to-1 / 1-to-many conflict.
            modelBuilder.Entity<TripModel>()
                .HasOne(t => t.SharedRidePassenger)
                .WithOne()
                .HasForeignKey<TripModel>(t => t.SharedRidePassengerId)
                .OnDelete(DeleteBehavior.SetNull);

            // TripModel → UserModel (passenger/user information)
            modelBuilder.Entity<TripModel>()
                .HasOne(t => t.User)
                .WithMany()
                .HasForeignKey(t => t.User_ID)
                .OnDelete(DeleteBehavior.Restrict);

            // ── DriverWaypoint indexes ─────────────────────────────────────────
            modelBuilder.Entity<DriverWaypoint>()
                .HasIndex(w => w.TripId);
            modelBuilder.Entity<DriverWaypoint>()
                .HasIndex(w => w.UserId);
            modelBuilder.Entity<DriverWaypoint>()
                .HasIndex(w => w.IsReached);
            modelBuilder.Entity<DriverWaypoint>()
                .HasIndex(w => new { w.TripId, w.IsReached });

            // DriverWaypoint → TripModel
            modelBuilder.Entity<DriverWaypoint>()
                .HasOne(w => w.Trip)
                .WithMany()
                .HasForeignKey(w => w.TripId)
                .OnDelete(DeleteBehavior.Cascade);

            // DriverWaypoint → UserModel
            modelBuilder.Entity<DriverWaypoint>()
                .HasOne(w => w.User)
                .WithMany()
                .HasForeignKey(w => w.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // ── Trip indexes — these columns appear in WHERE on virtually every query ──
            modelBuilder.Entity<TripModel>().HasIndex(t => t.Status);
            modelBuilder.Entity<TripModel>().HasIndex(t => t.User_ID);
            modelBuilder.Entity<TripModel>().HasIndex(t => t.Driver_ID);
            modelBuilder.Entity<TripModel>().HasIndex(t => t.SharedRideGroupId);
            modelBuilder.Entity<TripModel>().HasIndex(t => new { t.Driver_ID, t.Status });
            modelBuilder.Entity<TripModel>().HasIndex(t => t.BookingDate);

            // Seed default Admin user
            // Password: "admin" stored as bcrypt hash (never plain text)
            modelBuilder.Entity<UserModel>().HasData(new UserModel
            {
                User_ID = 1,
                Name = "System Admin",
                Email = "admin@smartride.com",
                Phone = "1234567890",
                Role = "Admin",
                Password = "$2a$12$Hay6ekJAE9KNQcJMrUEFseWErfPQ8/nZ78WgHTX.5HoT7d6hm.NYC",
                Address = "SmartRide HQ",
                ProfilePicture = ""
            });

            // Seed default Cab Types
            modelBuilder.Entity<CabType>().HasData(
                new CabType { Id = 1, Name = "Mini", BaseFare = 50, PerKmFare = 10, Capacity = 4, Status = "Active" },
                new CabType { Id = 2, Name = "Sedan", BaseFare = 80, PerKmFare = 15, Capacity = 4, Status = "Active" },
                new CabType { Id = 3, Name = "SUV", BaseFare = 120, PerKmFare = 20, Capacity = 6, Status = "Active" }
            );
        }
    }
}