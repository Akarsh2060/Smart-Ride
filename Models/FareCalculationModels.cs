namespace SmartRide.Models
{
    // Input data models for fare calculation
    public class FareTrip
    {
        public decimal BaseFare { get; set; }
        public decimal RatePerKm { get; set; }
        public decimal SharedDiscount { get; set; }
        public List<FareSegment> Segments { get; set; } = new();
        public List<FarePassenger> Passengers { get; set; } = new();
    }

    public class FareSegment
    {
        public string FromStop { get; set; } = string.Empty;
        public string ToStop { get; set; } = string.Empty;
        public decimal Distance { get; set; }
    }

    public class FarePassenger
    {
        public string Id { get; set; } = string.Empty;
        public string BoardStop { get; set; } = string.Empty;
        public string AlightStop { get; set; } = string.Empty;
    }

    // Output data models
    public class PassengerFareResult
    {
        public string PassengerId { get; set; } = string.Empty;
        public decimal BaseFare { get; set; }
        public decimal DistanceFare { get; set; }
        public decimal Total { get; set; }
    }

    public class FareCalculationResult
    {
        public Dictionary<string, PassengerFareResult> PassengerFares { get; set; } = new();
        public decimal TotalCollected { get; set; }
        public decimal DriverBaseEarnings { get; set; }
        public decimal PlatformBaseSubsidy { get; set; }
    }

    // Configuration constants
    public static class FareConfig
    {
        public static Dictionary<int, decimal> TierMultipliers { get; } = new()
        {
            { 1, 1.00m },
            { 2, 0.70m },
            { 3, 0.55m },
            { 4, 0.45m }
        };

        public const int MaxSharedPax = 4;
        public const decimal DefaultSharedDiscount = 0.25m; // 25%
    }
}
