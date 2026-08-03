using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Represents a pooled-ride group.  One group contains 2–N passengers
    /// sharing the same cab leg.
    ///
    /// Relationship to existing data
    /// ──────────────────────────────
    /// • TripModel.SharedRideGroupId (string) is the legacy string key that
    ///   already exists on every Trip row.  <see cref="GroupKey"/> stores the
    ///   same value so the two tables can be joined without a migration that
    ///   changes the existing column type.
    /// • Each participant is represented by a <see cref="SharedRidePassenger"/>
    ///   child row, which in turn references the existing TripModel row owned
    ///   by that passenger.
    /// </summary>
    public class SharedRideGroup
    {
        [Key]
        public int Id { get; set; }

        /// <summary>
        /// 8-character alphanumeric key that matches TripModel.SharedRideGroupId.
        /// Unique, indexed, non-null once created.
        /// </summary>
        [Required, MaxLength(50)]
        public string GroupKey { get; set; } = string.Empty;

        // ── Cab + driver context ──────────────────────────────────────────────

        /// <summary>Name of the cab type shared by all participants (e.g. "Mini").</summary>
        [MaxLength(50)]
        public string? CabType { get; set; }

        /// <summary>FK → DriverViewModel.DriverId.  Null until a driver accepts.</summary>
        public int? DriverId { get; set; }

        [ForeignKey(nameof(DriverId))]
        public DriverViewModel? Driver { get; set; }

        // ── Group lifecycle ───────────────────────────────────────────────────

        /// <summary>
        /// Open   – accepting new passengers (Pending trips in the group).
        /// Locked – driver accepted; no more passengers can join.
        /// Active – trip started (OTP verified).
        /// Completed – all passengers dropped off.
        /// Cancelled  – group dissolved before any trip started.
        /// </summary>
        [Required, MaxLength(20)]
        public string GroupStatus { get; set; } = "Open";

        /// <summary>UTC timestamp when the group was first created.</summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC timestamp when <see cref="GroupStatus"/> transitioned to "Locked"
        /// (i.e. a driver accepted the group).  Null until that point.
        /// </summary>
        public DateTime? LockedAt { get; set; }

        /// <summary>UTC timestamp when all passengers were dropped off.</summary>
        public DateTime? CompletedAt { get; set; }

        // ── Shared-route geometry ─────────────────────────────────────────────

        /// <summary>
        /// Total kilometres driven by the cab for this group leg.
        /// Computed when the group is locked or completed.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal TotalRouteKm { get; set; }

        /// <summary>
        /// Kilometres of the route where ≥ 2 passengers are on board simultaneously.
        /// Used for the overlap-discount fare split.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal SharedDistanceKm { get; set; }

        // ── Navigation ────────────────────────────────────────────────────────

        /// <summary>
        /// Serialized list of SharedRideStop sequences for multi-hop optimized route navigation.
        /// </summary>
        public string? StopSequenceJson { get; set; }

        /// <summary>
        /// 0-based index of the target stop in the current stop sequence.
        /// </summary>
        public int CurrentStopIndex { get; set; } = 0;

        /// <summary>All passenger slots in this group.</summary>
        public ICollection<SharedRidePassenger> Passengers { get; set; }
            = new List<SharedRidePassenger>();
    }
}
