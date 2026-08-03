namespace SmartRide.Models
{
    // DTO returned by GetFareEstimateAsync
    public class FareEstimateDto
    {
        public decimal EstimatedFare { get; set; }
        public decimal TotalBaseFare { get; set; }
        public decimal SavingsAmount { get; set; }
        public decimal PotentialSharedFare { get; set; }
        public double DistanceKm { get; set; }
        public double SharedDistanceKm { get; set; }
        public string Duration { get; set; } = string.Empty;
        public int SeatsOccupied { get; set; }
        public int TotalSeats { get; set; }
        public int YourSeats { get; set; }

        // AI dynamic pricing fields
        public decimal SurgeMultiplier { get; set; } = 1.0m;
        public string AiReason { get; set; } = string.Empty;
        public List<string> PricingFactors { get; set; } = new();
    }

    // Input DTO for creating a booking
    public class CreateBookingDto
    {
        public string PickupAddress { get; set; } = string.Empty;
        public string DropAddress { get; set; } = string.Empty;
        public double PickupLat { get; set; }
        public double PickupLng { get; set; }
        public double DropLat { get; set; }
        public double DropLng { get; set; }
        public string CabTypeName { get; set; } = string.Empty;
        public RideType RideType { get; set; } = RideType.Private;
        public int SeatsRequired { get; set; } = 1;
        public int? DriverId { get; set; }
        public DateTime? ScheduledAt { get; set; }
    }

    // DTO for an available cab shown to the customer before booking
    public class AvailableCabDto
    {
        public int DriverId { get; set; }
        public string DriverName { get; set; } = string.Empty;
        public string? DriverPhone { get; set; }
        public string? VehicleNo { get; set; }
        public string CabTypeName { get; set; } = string.Empty;
        public int AvailableSeats { get; set; }
        public double AverageRating { get; set; }
        public string ETA { get; set; } = string.Empty;
        public List<string> CurrentRoute { get; set; } = new();

        // AI matching fields
        public double CompatibilityScore { get; set; }
        public double RouteOverlapPercent { get; set; }
        public decimal ProjectedSavings { get; set; }
        public string AiPickReason { get; set; } = string.Empty;
        public bool IsAiRecommended { get; set; }
    }

    // Unified ride response DTO
    public class RideDto
    {
        public int Id { get; set; }
        public string PickupAddress { get; set; } = string.Empty;
        public string DropAddress { get; set; } = string.Empty;
        public decimal TotalFare { get; set; }
        public decimal OriginalFare { get; set; }
        public double TotalDistanceKm { get; set; }
        public string Status { get; set; } = string.Empty;
        public string RideType { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? ScheduledAt { get; set; }
        public int? DriverId { get; set; }
        public string? DriverName { get; set; }
        public string? DriverPhone { get; set; }
        public string? VehicleNo { get; set; }
        public string? VehicleModel { get; set; }
        public string? CabTypeName { get; set; }
        public int SeatsBooked { get; set; }
        public double PickupLat { get; set; }
        public double PickupLng { get; set; }
        public double DropLat { get; set; }
        public double DropLng { get; set; }
        public string? OtpCode { get; set; }
        public string? FareNote { get; set; }
        public string? CustomerName { get; set; }
        public string? SharedGroupId { get; set; }
        public int PassengerCount { get; set; }
        public int? ParticipantId { get; set; }
    }

    public class RideParticipant
    {
        public int Id { get; set; }
        public int CustomerId { get; set; }
        public string PickupAddress { get; set; } = string.Empty;
        public string DropAddress { get; set; } = string.Empty;
        public double PickupLat { get; set; }
        public double PickupLng { get; set; }
        public double DropLat { get; set; }
        public double DropLng { get; set; }
        public double DistanceTraveledKm { get; set; }
        public decimal FareShare { get; set; }
        public decimal OriginalFareShare { get; set; }
        public int SeatsBooked { get; set; }
        public ParticipantStatus Status { get; set; }
        public UserModel? Customer { get; set; }
    }

    public enum ParticipantStatus
    {
        Active,
        Cancelled,
        Completed
    }

    public enum RideStatus
    {
        Pending,
        Accepted,
        Arrived,
        EnRoute,
        Started,
        Completed,
        Cancelled
    }

    public enum BookingType
    {
        Now,
        Schedule
    }
}
