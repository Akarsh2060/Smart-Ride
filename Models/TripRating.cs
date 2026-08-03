using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    public class TripRating
    {
        [Key]
        public int Rating_ID { get; set; }

        public int Trip_ID { get; set; }

        /// <summary>FK → UserModel.User_ID</summary>
        public int Passenger_ID { get; set; }

        /// <summary>FK → DriverViewModel.DriverId</summary>
        public int Driver_ID { get; set; }

        [Range(1, 5)]
        public int Stars { get; set; }

        [MaxLength(500)]
        public string? Comment { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(Trip_ID))]
        public TripModel? Trip { get; set; }
    }
}
