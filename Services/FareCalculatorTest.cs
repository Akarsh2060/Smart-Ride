using SmartRide.Models;
using SmartRide.Services;

namespace SmartRide.Services
{
    // Test class to verify fare calculation with the worked example from the spec
    public class FareCalculatorTest
    {
        public static void RunWorkedExample()
        {
            var calculator = new FareCalculator();

            // Setup from the spec
            var trip = new FareTrip
            {
                BaseFare = 40.00m,
                RatePerKm = 12.00m,
                SharedDiscount = 0.25m,
                Segments = new List<FareSegment>
                {
                    new FareSegment { FromStop = "A", ToStop = "B", Distance = 5.0m },
                    new FareSegment { FromStop = "B", ToStop = "C", Distance = 8.0m },
                    new FareSegment { FromStop = "C", ToStop = "D", Distance = 6.0m }
                },
                Passengers = new List<FarePassenger>
                {
                    new FarePassenger { Id = "P1", BoardStop = "A", AlightStop = "C" },
                    new FarePassenger { Id = "P2", BoardStop = "B", AlightStop = "D" },
                    new FarePassenger { Id = "P3", BoardStop = "A", AlightStop = "D" }
                }
            };

            var result = calculator.CalculateSharedFares(trip);

            // Expected results from spec:
            // P1: Base ₹22 + Distance ₹47 = Total ₹69
            // P2: Base ₹22 + Distance ₹51 = Total ₹73
            // P3: Base ₹22 + Distance ₹74 = Total ₹96
            // Total collected: ₹238

            Console.WriteLine("=== Fare Calculation Test Results ===");
            Console.WriteLine($"Total Passengers: {trip.Passengers.Count}");
            Console.WriteLine($"Base Fare per Passenger: {result.PassengerFares["P1"].BaseFare}");
            Console.WriteLine();

            foreach (var kvp in result.PassengerFares)
            {
                var fare = kvp.Value;
                Console.WriteLine($"Passenger {kvp.Key}:");
                Console.WriteLine($"  Base Fare: ₹{fare.BaseFare}");
                Console.WriteLine($"  Distance Fare: ₹{fare.DistanceFare}");
                Console.WriteLine($"  Total: ₹{fare.Total}");
                Console.WriteLine();
            }

            Console.WriteLine($"Total Collected: ₹{result.TotalCollected}");
            Console.WriteLine($"Driver Base Earnings: ₹{result.DriverBaseEarnings}");
            Console.WriteLine($"Platform Base Subsidy: ₹{result.PlatformBaseSubsidy}");
            Console.WriteLine();
            Console.WriteLine("=== Expected Results ===");
            Console.WriteLine("P1: Base ₹22 + Distance ₹47 = Total ₹69");
            Console.WriteLine("P2: Base ₹22 + Distance ₹51 = Total ₹73");
            Console.WriteLine("P3: Base ₹22 + Distance ₹74 = Total ₹96");
            Console.WriteLine("Total Collected: ₹238");
        }
    }
}
