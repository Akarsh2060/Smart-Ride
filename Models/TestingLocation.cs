using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Stores a developer-only GPS override for a passenger or driver account.
    /// Exactly one of UserId / DriverId must be non-null per row (enforced by
    /// CHECK constraint in OnModelCreating and the Program.cs idempotent guard).
    ///
    /// When a record exists for an account, every client-side geolocation call
    /// (navigator.geolocation.getCurrentPosition / watchPosition) on that
    /// session returns the saved coordinates instead of querying real GPS.
    /// No backend fare/matching/tracking code is changed — the override is
    /// applied in testing-location.js before any lat/lng ever leaves the browser.
    /// </summary>
    public class TestingLocation
    {
        [Key]
        public int Id { get; set; }

        // Exactly one of these is non-null (same dual-owner pattern as PasswordResetToken)
        public int? UserId { get; set; }

        [ForeignKey(nameof(UserId))]
        public UserModel? User { get; set; }

        public int? DriverId { get; set; }

        [ForeignKey(nameof(DriverId))]
        public DriverViewModel? Driver { get; set; }

        /// <summary>Human-readable name of the pinned location (from Nominatim).</summary>
        [MaxLength(400)]
        public string PlaceName { get; set; } = string.Empty;

        public double Latitude  { get; set; }
        public double Longitude { get; set; }

        /// <summary>UTC timestamp of the last upsert.</summary>
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
