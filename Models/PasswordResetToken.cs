using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Stores GUID-based password reset tokens for both passengers (UserModel) and drivers (DriverViewModel).
    /// Exactly one of UserId / DriverId must be non-null per row (enforced by CHECK constraint in migration).
    /// </summary>
    public class PasswordResetToken
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public Guid Token { get; set; } = Guid.NewGuid();

        // Exactly one of these is non-null
        public int? UserId { get; set; }

        [ForeignKey(nameof(UserId))]
        public UserModel? User { get; set; }

        public int? DriverId { get; set; }

        [ForeignKey(nameof(DriverId))]
        public DriverViewModel? Driver { get; set; }

        /// <summary>UTC expiry time (set to CreatedAt + 30 minutes at creation).</summary>
        public DateTime ExpiresAt { get; set; }

        /// <summary>Becomes true after the token has been consumed to prevent reuse.</summary>
        public bool IsUsed { get; set; } = false;

        /// <summary>UTC timestamp when the token was created.</summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
