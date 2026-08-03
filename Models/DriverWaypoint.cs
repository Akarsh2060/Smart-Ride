using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Represents a waypoint for driver navigation in shared rides.
    /// Used to display pickup locations for co-passengers as yellow pins on the map.
    /// </summary>
    public class DriverWaypoint
    {
        [Key]
        public int Id { get; set; }
        
        /// <summary>
        /// The trip this waypoint belongs to
        /// </summary>
        public int TripId { get; set; }
        
        /// <summary>
        /// The user/passenger this waypoint is for
        /// </summary>
        public int UserId { get; set; }
        
        /// <summary>
        /// Latitude of the waypoint
        /// </summary>
        public double Latitude { get; set; }
        
        /// <summary>
        /// Longitude of the waypoint
        /// </summary>
        public double Longitude { get; set; }
        
        /// <summary>
        /// Human-readable location name (e.g., "MG Road, Bangalore")
        /// </summary>
        public string? LocationName { get; set; }
        
        /// <summary>
        /// Type of waypoint: "pickup" for passenger pickup locations
        /// </summary>
        public string? WaypointType { get; set; } = "pickup";
        
        /// <summary>
        /// Whether this waypoint has been reached by the driver
        /// </summary>
        public bool IsReached { get; set; } = false;
        
        /// <summary>
        /// Timestamp when the waypoint was created
        /// </summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        
        /// <summary>
        /// Timestamp when the driver reached this waypoint
        /// </summary>
        public DateTime? ReachedAt { get; set; }
        
        // Navigation properties
        [ForeignKey("TripId")]
        public TripModel? Trip { get; set; }
        
        [ForeignKey("UserId")]
        public UserModel? User { get; set; }
    }
}
