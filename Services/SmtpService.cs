using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartRide.Models;
using System.Net;
using System.Net.Mail;

namespace SmartRide.Services
{
    public class SmtpService : ISmtpService
    {
        private readonly SmtpSettings _settings;
        private readonly ILogger<SmtpService> _logger;

        public SmtpService(IOptions<SmtpSettings> settings, ILogger<SmtpService> logger)
        {
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task<bool> SendAsync(string toAddress, string subject, string htmlBody)
        {
            if (string.IsNullOrWhiteSpace(_settings.Host))
            {
                _logger.LogError("SMTP host is not configured");
                return false;
            }

            var maskedTo = "***@" + toAddress.Split('@').Last();
            try
            {
                using var client = new SmtpClient(_settings.Host, _settings.Port)
                {
                    EnableSsl = _settings.UseSsl,
                    DeliveryMethod = SmtpDeliveryMethod.Network,
                    UseDefaultCredentials = false
                };

                if (!string.IsNullOrWhiteSpace(_settings.Username))
                    client.Credentials = new NetworkCredential(_settings.Username, _settings.Password);

                using var message = new MailMessage(_settings.FromAddress, toAddress, subject, htmlBody)
                {
                    IsBodyHtml = true
                };

                await client.SendMailAsync(message);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send email to {MaskedTo}", maskedTo);
                return false;
            }
        }
    }
}
