using System.ComponentModel.DataAnnotations;

namespace SmartRide.Models
{
    public class DriverViewModel
    {
        [Key]
        public int DriverId { get; set; }
        public string? Name { get; set; }
        public string? Email { get; set; }
        public string? LicenseNo { get; set; }
        public string? LicenseFileName { get; set; }
        public int Experience { get; set; }
        public string? CarModel { get; set; }
        public string? Password { get; set; }
        public string? IsVerified { get; set; }
        public string? AccountStatus { get; set; }

        // Extended fields for BookingService
        public string? Phone { get; set; }
        public string? VehicleNo { get; set; }
        public string? VehicleModel { get; set; }

        /// <summary>FK to VehicleModels — admin catalog; category derived from mapping.</summary>
        public int? VehicleModelId { get; set; }

        [MaxLength(40)]
        public string? VehicleColor { get; set; }

        public double AverageRating { get; set; } = 4.5;
        public bool IsAvailable { get; set; } = true;
        public bool IsActive { get; set; } = true;

        /// <summary>FK to CabType.Id — links a driver to their cab type for seat/fare lookups.</summary>
        public int? CabTypeId { get; set; }

        /// <summary>Driver's UPI ID for in-app QR payments (e.g. name@upi).</summary>
        [MaxLength(100)]
        public string? UpiId { get; set; }

        /// <summary>Relative path to the pre-generated QR code PNG (wwwroot-relative).</summary>
        [MaxLength(300)]
        public string? QrCodePath { get; set; }

        /// <summary>Driver profile photo filename (stored in wwwroot/images/profiles).</summary>
        [MaxLength(260)]
        public string? ProfilePicture { get; set; }

        /// <summary>
        /// Demo/fixed location for localhost testing.
        /// When set, "Locate Me" and GPS tracking use this instead of browser geolocation.
        /// </summary>
        public double? DemoLat { get; set; }
        public double? DemoLng { get; set; }
    }
}