namespace SmartRide.Models
{
    public class AIFareResult
    {
        public decimal SurgeMultiplier { get; set; } = 1.0m;
        public decimal AdjustedFare { get; set; }
        public string Reasoning { get; set; } = string.Empty;
        public List<string> Factors { get; set; } = new();
    }

    public class SharedCabCandidate
    {
        public string DriverId { get; set; } = string.Empty;
        public string DriverName { get; set; } = string.Empty;
        public double AverageRating { get; set; }
        public int AvailableSeats { get; set; }
        public bool HasExistingPassenger { get; set; }
        public double DriverLat { get; set; }
        public double DriverLng { get; set; }
        public double ExistingPickupLat { get; set; }
        public double ExistingPickupLng { get; set; }
        public double ExistingDropLat { get; set; }
        public double ExistingDropLng { get; set; }
        public string ExistingPickupAddress { get; set; } = string.Empty;
        public string ExistingDropAddress { get; set; } = string.Empty;
    }

    public class AIRankedDriver
    {
        public string DriverId { get; set; } = string.Empty;
        public double CompatibilityScore { get; set; }
        public double RouteOverlapPercent { get; set; }
        public decimal ProjectedSavings { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public class AIMatchResult
    {
        public List<AIRankedDriver> RankedDrivers { get; set; } = new();
    }

    public enum RideType
    {
        Private,
        Shared
    }
}
