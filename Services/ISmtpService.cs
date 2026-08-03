namespace SmartRide.Services
{
    public interface ISmtpService
    {
        /// <summary>
        /// Sends an email. Returns false (and logs) if SMTP is not configured or sending fails.
        /// Never throws to the caller.
        /// </summary>
        Task<bool> SendAsync(string toAddress, string subject, string htmlBody);
    }
}
