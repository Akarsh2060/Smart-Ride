using SmartRide.Models;

namespace SmartRide.Services
{
    public class FareCalculator
    {
        public FareCalculationResult CalculateSharedFares(FareTrip trip)
        {
            // Validate input
            if (trip.Passengers.Count == 0 || trip.Passengers.Count > FareConfig.MaxSharedPax)
            {
                throw new ArgumentException($"Total passengers must be between 1 and {FareConfig.MaxSharedPax}");
            }

            if (trip.Segments.Count == 0)
            {
                throw new ArgumentException("Trip must have at least one segment");
            }

            // Validate each passenger
            foreach (var passenger in trip.Passengers)
            {
                if (passenger.BoardStop == passenger.AlightStop)
                {
                    throw new ArgumentException($"Passenger {passenger.Id} cannot board and alight at the same stop");
                }

                var boardIndex = IndexOfStop(passenger.BoardStop, trip.Segments);
                var alightIndex = IndexOfStop(passenger.AlightStop, trip.Segments);

                if (boardIndex >= alightIndex)
                {
                    throw new ArgumentException($"Passenger {passenger.Id} must board before alighting");
                }
            }

            // Calculate tiered base fare per passenger
            int totalPassengers = trip.Passengers.Count;
            if (!FareConfig.TierMultipliers.TryGetValue(totalPassengers, out decimal tierMultiplier))
            {
                throw new ArgumentException($"No tier multiplier defined for {totalPassengers} passengers");
            }

            decimal baseFarePerPax = Math.Round(trip.BaseFare * tierMultiplier);

            // Initialize distance fare accumulator for each passenger
            Dictionary<string, decimal> distanceFare = new();
            foreach (var passenger in trip.Passengers)
            {
                distanceFare[passenger.Id] = 0;
            }

            // Process each segment
            for (int i = 0; i < trip.Segments.Count; i++)
            {
                var segment = trip.Segments[i];

                // Find all active passengers in this segment
                List<FarePassenger> activeRiders = new();
                foreach (var passenger in trip.Passengers)
                {
                    int boardIndex = IndexOfStop(passenger.BoardStop, trip.Segments);
                    int alightIndex = IndexOfStop(passenger.AlightStop, trip.Segments);

                    if (boardIndex <= i && alightIndex > i)
                    {
                        activeRiders.Add(passenger);
                    }
                }

                if (activeRiders.Count == 0)
                {
                    continue; // Skip segments with no active riders
                }

                // Compute cost for this segment
                decimal fullCost = trip.RatePerKm * segment.Distance;
                decimal sharedCost;

                if (activeRiders.Count > 1)
                {
                    sharedCost = fullCost * (1 - trip.SharedDiscount);
                }
                else
                {
                    sharedCost = fullCost;
                }

                decimal costPerRider = Math.Round(sharedCost / activeRiders.Count);

                // Accumulate for each active rider
                foreach (var rider in activeRiders)
                {
                    distanceFare[rider.Id] += costPerRider;
                }
            }

            // Build result
            FareCalculationResult result = new();
            decimal totalCollected = 0;

            foreach (var passenger in trip.Passengers)
            {
                var passengerResult = new PassengerFareResult
                {
                    PassengerId = passenger.Id,
                    BaseFare = baseFarePerPax,
                    DistanceFare = distanceFare[passenger.Id],
                    Total = baseFarePerPax + distanceFare[passenger.Id]
                };

                result.PassengerFares[passenger.Id] = passengerResult;
                totalCollected += passengerResult.Total;
            }

            result.TotalCollected = totalCollected;
            result.DriverBaseEarnings = trip.BaseFare; // Driver always gets full base fare
            result.PlatformBaseSubsidy = trip.BaseFare - (baseFarePerPax * totalPassengers);

            return result;
        }

        private int IndexOfStop(string stopName, List<FareSegment> segments)
        {
            // Returns the position of a stop in the route
            // A stop at index i is the FROM stop of segment i
            // The final ALIGHT stop equals segments.length (one past the last segment)

            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].FromStop == stopName)
                {
                    return i;
                }
            }

            // If it's the last stop (alight only, no outgoing segment)
            if (segments.Count > 0 && segments[segments.Count - 1].ToStop == stopName)
            {
                return segments.Count;
            }

            throw new ArgumentException($"Stop not found: {stopName}");
        }
    }
}
