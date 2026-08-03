using SmartRide.Models;

namespace SmartRide.Services
{
    public interface IBookingService
    {
        /// <summary>Calculates a fare estimate with AI surge pricing.</summary>
        Task<FareEstimateDto> GetFareEstimateAsync(
            double pickupLat, double pickupLng,
            double dropLat, double dropLng,
            string cabTypeName,
            RideType rideType = RideType.Private,
            int seatsRequired = 1,
            int? driverId = null);

        /// <summary>Creates a new ride booking and notifies drivers and passengers via SignalR.</summary>
        Task<RideDto> CreateRideAsync(int customerId, CreateBookingDto dto);

        /// <summary>Returns all rides for a given customer, auto-expiring stale pending ones.</summary>
        Task<IEnumerable<RideDto>> GetCustomerRidesAsync(int customerId);

        /// <summary>Returns full details of a single ride.</summary>
        Task<RideDto?> GetRideDetailsAsync(int tripId);

        /// <summary>Cancels a ride and notifies affected parties.</summary>
        Task<bool> CancelRideAsync(int tripId, int userId, string reason);

        /// <summary>Verifies OTP and transitions ride status to Started.</summary>
        Task<bool> VerifyOtpAndStartRideAsync(int tripId, int driverId, string otp);

        /// <summary>Returns available drivers ranked by AI compatibility score.</summary>
        Task<IEnumerable<AvailableCabDto>> GetAvailableCabsAsync(
            string cabTypeName,
            RideType rideType,
            int seatsRequired,
            double pickupLat, double pickupLng,
            double dropLat = 0, double dropLng = 0,
            string pickupAddress = "", string dropAddress = "");

        /// <summary>Cancels all pending/accepted rides for a customer (cleanup utility).</summary>
        Task ClearCustomerRidesAsync(int customerId);
    }
}
