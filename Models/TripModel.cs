using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Granular phase of a trip's lifecycle.
    /// Maps onto the coarser <see cref="TripModel.Status"/> string for backward compatibility:
    ///   Pending              → "Pending"
    ///   Accepted             → "Pending" (transitional – driver assigned, not yet en-route)
    ///   DriverEnRouteToPickup→ "Confirmed"
    ///   DriverArrived        → "Confirmed"
    ///   OtpPending           → "Confirmed"
    ///   OtpVerified          → "Confirmed"
    ///   TripInProgress       → "Started"
    ///   TripCompleted        → "Completed"
    /// </summary>
    public enum TripPhase
    {
        Pending               = 0,
        Accepted              = 1,
        DriverEnRouteToPickup = 2,
        DriverArrived         = 3,
        OtpPending            = 4,
        OtpVerified           = 5,
        TripInProgress        = 6,
        TripCompleted         = 7
    }

    public class TripModel
    {
        [Key]
        public int Trip_ID { get; set; }
        public int User_ID { get; set; }
        
        // Navigation property to access passenger/user information
        public UserModel? User { get; set; }
        
        public string? PickupLocation { get; set; }
        public string? Destination { get; set; }
        public string? RideMode { get; set; }
        public int Seats { get; set; }
        public string? CabType { get; set; }
        public string Status { get; set; } = "Pending";
        public DateTime BookingDate { get; set; } = DateTime.Now;
        public DateTime? ScheduledDate { get; set; }
        public string? Distance { get; set; }
        public string? TotalFare { get; set; }
        public string? OriginalFare { get; set; }
        public int? Driver_ID { get; set; }
        public string? SharedRideGroupId { get; set; }

        // OTP is never stored in plain text.
        // Store a SHA-256 hash and an expiry so the raw code cannot be
        // recovered from the database.
        public string? OtpHash { get; set; }
        public DateTime? OtpExpiresAt { get; set; }

        // GPS coordinates for precise fare calculation and driver matching
        public double PickupLat { get; set; }
        public double PickupLng { get; set; }
        public double DropLat { get; set; }
        public double DropLng { get; set; }

        // ── Persistent ride-tracking fields (Phase 1) ─────────────────────────

        /// <summary>
        /// Granular phase of this trip's lifecycle.
        /// Stored as an integer (int) in the database; defaults to Pending (0).
        /// Controllers should update this alongside <see cref="Status"/> so that
        /// both coarse and fine-grained state remain consistent.
        /// </summary>
        public TripPhase Phase { get; set; } = TripPhase.Pending;

        /// <summary>
        /// Last known latitude of the driver, persisted every few seconds while
        /// the trip is active. Zero when no location has been reported yet.
        /// </summary>
        public double DriverCurrentLat { get; set; }

        /// <summary>
        /// Last known longitude of the driver, persisted every few seconds while
        /// the trip is active. Zero when no location has been reported yet.
        /// </summary>
        public double DriverCurrentLng { get; set; }

        /// <summary>
        /// Fractional progress along the active OSRM route, in the range [0.0, 1.0].
        /// 0.0 = not started; 1.0 = destination reached.
        /// Used to resume driver-side animation and passenger-side map state after
        /// a page refresh.
        /// </summary>
        public double RouteProgressRatio { get; set; }

        /// <summary>UTC timestamp when the driver accepted the trip.</summary>
        public DateTime? AcceptedAt { get; set; }

        /// <summary>UTC timestamp when the driver marked arrival at the pickup point.</summary>
        public DateTime? ArrivedAt { get; set; }

        /// <summary>UTC timestamp when the OTP was verified and the trip started.</summary>
        public DateTime? StartedAt { get; set; }

        /// <summary>UTC timestamp when the trip was marked completed.</summary>
        public DateTime? CompletedAt { get; set; }

        // Navigation property – one trip has one payment record
        public Payment? Payment { get; set; }

        // ── Dynamic Shared Ride extensions ────────────────────────────────────
        // All fields are nullable so existing rows remain untouched.
        // Controllers and SignalR code are not changed; these fields are only
        // read/written by the SharedRide feature layer.

        /// <summary>
        /// FK → SharedRidePassenger.Id.
        /// Non-null once this trip has been enrolled in a SharedRideGroup via
        /// the Dynamic Shared Ride feature.  Null for private trips and legacy
        /// shared trips that pre-date the feature.
        /// </summary>
        public int? SharedRidePassengerId { get; set; }

        /// <summary>
        /// Convenience navigation to the richer per-passenger accounting row.
        /// Null for private trips.
        /// </summary>
        public SharedRidePassenger? SharedRidePassenger { get; set; }

        /// <summary>
        /// Solo fare this trip would cost with no sharing.
        /// Stored as decimal for precise accounting (supplements the existing
        /// string TotalFare / OriginalFare fields used by legacy code).
        /// Null until the BookRide flow populates it.
        /// </summary>
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(10,2)")]
        public decimal? SoloFare { get; set; }

        /// <summary>
        /// Current shared fare after the latest recalculation.
        /// Mirrors TotalFare as a typed decimal for the shared-ride feature.
        /// Null for private trips.
        /// </summary>
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(10,2)")]
        public decimal? SharedFare { get; set; }

        /// <summary>
        /// Kilometres of this passenger's route where ≥ 1 co-passenger is present.
        /// 0 for private trips; populated by fare-split calculation.
        /// </summary>
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(10,2)")]
        public decimal? SharedDistanceKm { get; set; }

        /// <summary>
        /// Kilometres of this passenger's route travelled alone.
        /// </summary>
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(10,2)")]
        public decimal? PrivateDistanceKm { get; set; }

        /// <summary>
        /// True once a driver has accepted the group and no further passengers
        /// can be added.  False / null while the group is still open.
        /// </summary>
        public bool? RideLocked { get; set; }

        /// <summary>
        /// UTC timestamp when the shared-ride feature was activated for this
        /// trip (i.e. the passenger opted into shared mode at booking time).
        /// Null for private trips.
        /// </summary>
        public DateTime? SharedActivatedAt { get; set; }
    }
}