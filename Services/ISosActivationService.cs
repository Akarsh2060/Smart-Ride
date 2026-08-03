namespace SmartRide.Services
{
    public interface ISosActivationService
    {
        Task<(bool Success, bool IsDuplicate, string? Error)> ActivateAsync(
            int tripId,
            string triggerType,
            double driverLat,
            double driverLng);
    }
}
