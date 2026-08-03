namespace SmartRide.Models
{
    public class CabType
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty; // Mini, Sedan, SUV
        public decimal BaseFare { get; set; }
        public decimal PerKmFare { get; set; }
        public int Capacity { get; set; }
        public string Status { get; set; } = "Active"; // Active or Disabled
    }
}