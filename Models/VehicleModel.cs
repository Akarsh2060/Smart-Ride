using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Admin-managed vehicle model catalog. Drivers pick a model; category comes from CabTypeId.
    /// </summary>
    public class VehicleModel
    {
        [Key]
        public int Id { get; set; }

        [Required, MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        /// <summary>FK to CabTypes (Mini / Sedan / SUV).</summary>
        public int CabTypeId { get; set; }

        [ForeignKey(nameof(CabTypeId))]
        public CabType? CabType { get; set; }

        public bool IsActive { get; set; } = true;
    }
}
