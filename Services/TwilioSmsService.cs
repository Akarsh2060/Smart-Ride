using Twilio;
using Twilio.Exceptions;
using Twilio.Rest.Api.V2010.Account;
using Twilio.Types;

namespace SmartRide.Services
{
    public class TwilioSmsService : ISmsService
    {
        private readonly string? _accountSid;
        private readonly string? _authToken;
        private readonly string? _fromNumber;
        private readonly ILogger<TwilioSmsService> _logger;

        public TwilioSmsService(IConfiguration configuration, ILogger<TwilioSmsService> logger)
        {
            _accountSid = configuration["Twilio:AccountSid"];
            _authToken = configuration["Twilio:AuthToken"];
            _fromNumber = configuration["Twilio:FromNumber"];
            _logger = logger;
        }

        public async Task<bool> SendAsync(string toPhone, string message)
        {
            var maskedPhone = MaskPhone(toPhone);

            // Stub fallback when credentials are not configured
            if (string.IsNullOrWhiteSpace(_accountSid) ||
                string.IsNullOrWhiteSpace(_authToken) ||
                string.IsNullOrWhiteSpace(_fromNumber))
            {
                _logger.LogWarning(
                    "Twilio credentials not configured — SMS skipped for {MaskedPhone}",
                    maskedPhone);
                return true;
            }

            try
            {
                TwilioClient.Init(_accountSid, _authToken);

                await MessageResource.CreateAsync(
                    to: new PhoneNumber(toPhone),
                    from: new PhoneNumber(_fromNumber),
                    body: message);

                return true;
            }
            catch (TwilioException ex)
            {
                _logger.LogError(ex, "Twilio error sending SMS to {MaskedPhone}", maskedPhone);
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error sending SMS to {MaskedPhone}", maskedPhone);
                return false;
            }
        }

        /// <summary>
        /// Replaces all but the last 4 digits of the phone number with '*'.
        /// Non-digit characters are preserved in place.
        /// </summary>
        internal static string MaskPhone(string phone)
        {
            if (string.IsNullOrEmpty(phone))
                return phone;

            var chars = phone.ToCharArray();
            int digitCount = 0;
            for (int i = chars.Length - 1; i >= 0; i--)
            {
                if (char.IsDigit(chars[i]))
                {
                    digitCount++;
                    if (digitCount > 4)
                        chars[i] = '*';
                }
            }
            return new string(chars);
        }
    }
}
