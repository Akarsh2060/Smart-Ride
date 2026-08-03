using System;
using System.ComponentModel.DataAnnotations;

namespace SmartRide.Models
{
    public class SosEvent
    {
        [Key]
        public int SosEvent_ID { get; set; }
        public int Trip_ID { get; set; }
        [Required, MaxLength(50)]
        public string TriggerType { get; set; } = "";
        public DateTime ActivationTimestamp { get; set; }
        public double DriverLatitude { get; set; }
        public double DriverLongitude { get; set; }
        [Required, MaxLength(20)]
        public string ResolutionStatus { get; set; } = "Active";
        public DateTime? ResolutionTimestamp { get; set; }
    }
}
