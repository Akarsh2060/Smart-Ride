using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Represents a pending reservation slot for a matched passenger B
    /// before they confirm and officially join the SharedRideGroup.
    /// </summary>
    public class SharedRideReservation
    {
        [Key]
        public int Id { get; set; }

        [Required, MaxLength(50)]
        public string ReservationKey { get; set; } = string.Empty;

        // Foreign Key ID references (tracked manually to prevent multiple cascade paths)
        public int AnchorTripId { get; set; }
        public int CandidateTripId { get; set; }
        public int CandidateUserId { get; set; }
        public int DriverId { get; set; }
        
        public int? GroupId { get; set; }

        /// <summary>
        /// Searching
        /// DriverReviewing
        /// DriverAccepted
        /// PassengerPending
        /// ReservationConfirmed
        /// ReservationExpired
        /// PassengerCancelled
        /// DriverCancelled
        /// PassengerPicked
        /// SharedActive
        /// Completed
        /// </summary>
        [Required, MaxLength(30)]
        public string Status { get; set; } = "Searching";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime ExpiresAt { get; set; }
        public DateTime? DriverAcceptedAt { get; set; }
        public DateTime? PassengerConfirmedAt { get; set; }
        public DateTime? CompletedAt { get; set; }

        // Geometry snapshot from MatchCandidate
        [Column(TypeName = "decimal(10,2)")]
        public decimal DetourKm { get; set; }

        [Column(TypeName = "decimal(10,2)")]
        public decimal EtaMinutes { get; set; }

        [Column(TypeName = "decimal(10,2)")]
        public decimal SoloFare { get; set; }

        [Column(TypeName = "decimal(10,2)")]
        public decimal SharedFare { get; set; }

        [Column(TypeName = "decimal(10,2)")]
        public decimal ProjectedSavings { get; set; }

        public double Score { get; set; }
    }
}
