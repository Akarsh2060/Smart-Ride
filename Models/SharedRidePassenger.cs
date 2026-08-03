using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Represents one passenger's slot inside a <see cref="SharedRideGroup"/>.
    ///
    /// Each row links:
    ///   • the group  (SharedRideGroupId FK)
    ///   • the owning Trip row (TripId FK → TripModel.Trip_ID)
    ///   • per-passenger fare breakdown (original, current, savings)
    ///   • their private vs shared distance within the group leg
    ///
    /// This table supplements — never replaces — the existing TripModel rows.
    /// All existing controller and SignalR code continues to read TripModel
    /// directly; this table provides the richer per-passenger accounting needed
    /// for the Dynamic Shared Ride feature.
    /// </summary>
    public class SharedRidePassenger
    {
        [Key]
        public int Id { get; set; }

        // ── Group FK ──────────────────────────────────────────────────────────

        /// <summary>FK → SharedRideGroup.Id</summary>
        public int SharedRideGroupId { get; set; }

        [ForeignKey(nameof(SharedRideGroupId))]
        public SharedRideGroup? Group { get; set; }

        // ── Trip FK ───────────────────────────────────────────────────────────

        /// <summary>
        /// FK → TripModel.Trip_ID.
        /// One-to-one: each Trip row produces at most one SharedRidePassenger row.
        /// This is the back-reference of TripModel.SharedRidePassenger.
        /// </summary>
        public int TripId { get; set; }

        // ── Passenger FK (denormalised for fast look-ups) ─────────────────────

        /// <summary>FK → UserModel.User_ID (copied from TripModel.User_ID).</summary>
        public int UserId { get; set; }

        // ── Fare accounting ───────────────────────────────────────────────────

        /// <summary>
        /// Solo fare this passenger would have paid with no sharing discount.
        /// Set at booking time and never changes.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal OriginalFare { get; set; }

        /// <summary>
        /// Fare after the latest overlap-discount recalculation.
        /// Updated every time a new passenger joins the group.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal CurrentFare { get; set; }

        /// <summary>
        /// OriginalFare − CurrentFare.  Recomputed alongside CurrentFare.
        /// Stored for fast display without recalculation on every page load.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal Savings { get; set; }

        /// <summary>
        /// Savings as a percentage of OriginalFare [0–100].
        /// </summary>
        [Column(TypeName = "decimal(5,2)")]
        public decimal SavingsPercentage { get; set; }

        // ── Distance breakdown ────────────────────────────────────────────────

        /// <summary>
        /// Kilometres this passenger travels alone (before first shared pickup
        /// or after last shared drop-off).  Used in fare split formula.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal PrivateDistanceKm { get; set; }

        /// <summary>
        /// Kilometres this passenger rides while ≥ 1 other passenger is also
        /// on board.  Split equally with co-passengers for that segment.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal SharedDistanceKm { get; set; }

        // ── Seat count ────────────────────────────────────────────────────────

        /// <summary>Number of seats booked by this passenger (mirrors TripModel.Seats).</summary>
        public int SeatsBooked { get; set; } = 1;

        // ── Slot lifecycle ────────────────────────────────────────────────────

        /// <summary>
        /// Active    – passenger is part of the live group.
        /// Dropped   – passenger was dropped off mid-route (future multi-stop).
        /// Cancelled – passenger cancelled before the trip started.
        /// Completed – passenger's journey finished.
        /// </summary>
        [Required, MaxLength(20)]
        public string SlotStatus { get; set; } = "Active";

        /// <summary>UTC timestamp when this passenger slot was created (joined the group).</summary>
        public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

        /// <summary>UTC timestamp when this passenger's leg was completed or cancelled.</summary>
        public DateTime? FinishedAt { get; set; }

        // ── Boarding / alighting GPS ──────────────────────────────────────────

        /// <summary>Pickup latitude (copied from TripModel for quick join-free access).</summary>
        public double PickupLat { get; set; }

        /// <summary>Pickup longitude.</summary>
        public double PickupLng { get; set; }

        /// <summary>Drop latitude.</summary>
        public double DropLat { get; set; }

        /// <summary>Drop longitude.</summary>
        public double DropLng { get; set; }
    }
}
