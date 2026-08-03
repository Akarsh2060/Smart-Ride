using System.ComponentModel.DataAnnotations;

namespace SmartRide.Models
{
    public class UserModel
    {
        [Key]
        public int User_ID { get; set; }
        public string? Name { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Role { get; set; }
        public string? Password { get; set; } 
        public string? Address { get; set; }
        public string? ProfilePicture { get; set; }
        
        // Additional profile fields
        public string? City { get; set; }
        public string? State { get; set; }
        public string? PostalCode { get; set; }
        public DateTime? DateOfBirth { get; set; }
        public string? Gender { get; set; }
        public string? EmergencyContact { get; set; }
        public string? EmergencyPhone { get; set; }
        public DateTime? CreatedAt { get; set; }
        public DateTime? LastLogin { get; set; }

        /// <summary>
        /// Demo/fixed location for localhost testing.
        /// When set, "Locate Me" uses this instead of browser geolocation.
        /// </summary>
        public double? DemoLat { get; set; }
        public double? DemoLng { get; set; }
    }
}