namespace SmartRide.Services
{
    public interface ISmsService
    {
        /// <summary>
        /// Sends an SMS message to the given E.164-compatible phone number.
        /// Returns true on success; returns false on failure.
        /// Never throws to the caller.
        /// </summary>
        Task<bool> SendAsync(string toPhone, string message);
    }
}
