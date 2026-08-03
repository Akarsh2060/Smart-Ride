using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace SmartRide.Services
{
    /// <summary>
    /// Generates and validates HMAC-SHA256 signed payment tokens.
    /// Requirements: 1.2, 1.3, 1.4, 8.1, 8.2, 8.3
    /// </summary>
    public class PaymentTokenService
    {
        private readonly string _secret;
        private readonly TimeSpan _ttl;

        public PaymentTokenService(IConfiguration configuration)
        {
            _secret = configuration["PaymentToken:Secret"]
                ?? throw new InvalidOperationException(
                    "PaymentToken:Secret is not configured. Set it in appsettings.json or via the " +
                    "PAYMENTTOKEN__SECRET environment variable.");
            _ttl = TimeSpan.FromMinutes(30);
        }

        // Test-only constructor that accepts an explicit TTL (used by expiry property tests).
        internal PaymentTokenService(string secret, TimeSpan ttl)
        {
            if (string.IsNullOrWhiteSpace(secret))
                throw new ArgumentException("Secret must not be empty.", nameof(secret));
            _secret = secret;
            _ttl = ttl;
        }

        /// <summary>
        /// Builds a URL-safe, HMAC-SHA256 signed token encoding tripId, amount, and expiry.
        /// Token TTL is 30 minutes from generation time (UTC).
        /// </summary>
        public string GenerateToken(int tripId, decimal amount)
        {
            var expiry = DateTime.UtcNow.Add(_ttl);
            // Use InvariantCulture for amount so the decimal separator is always '.'
            // regardless of the server's thread culture (e.g. German locale uses ',')
            var payload = $"{tripId}:{amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{expiry.Ticks}";

            var hmac = ComputeHmac(payload);
            var raw = $"{payload}.{hmac}";

            return Base64UrlEncode(Encoding.UTF8.GetBytes(raw));
        }

        /// <summary>
        /// Validates a token produced by <see cref="GenerateToken"/>.
        /// Returns <see cref="TokenValidationResult.IsValid"/> = false if the token is tampered
        /// or expired; never throws on malformed input.
        /// </summary>
        public TokenValidationResult ValidateToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return TokenValidationResult.Invalid;

            try
            {
                var rawBytes = Base64UrlDecode(token);
                var raw = Encoding.UTF8.GetString(rawBytes);

                // Split into payload and HMAC parts on the first "."
                var dotIndex = raw.IndexOf('.');
                if (dotIndex < 0)
                    return TokenValidationResult.Invalid;

                var payload = raw[..dotIndex];
                var givenHmac = raw[(dotIndex + 1)..];

                // Constant-time HMAC comparison (requirement 8.2)
                var expectedHmac = ComputeHmac(payload);
                if (!CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(givenHmac),
                        Encoding.UTF8.GetBytes(expectedHmac)))
                {
                    return TokenValidationResult.Invalid;
                }

                // payload = "{tripId}:{amount}:{expiryTicks}"
                var fields = payload.Split(':');
                if (fields.Length != 3)
                    return TokenValidationResult.Invalid;

                if (!int.TryParse(fields[0], out var tripId))
                    return TokenValidationResult.Invalid;

                if (!decimal.TryParse(fields[1], System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out var amount))
                    return TokenValidationResult.Invalid;

                if (!long.TryParse(fields[2], out var expiryTicks))
                    return TokenValidationResult.Invalid;

                // Check expiry (requirement 1.3 / 8.3)
                if (DateTime.UtcNow.Ticks > expiryTicks)
                    return TokenValidationResult.Invalid;

                return new TokenValidationResult
                {
                    IsValid = true,
                    TripId  = tripId,
                    Amount  = amount
                };
            }
            catch
            {
                // Any format exception → treat as invalid
                return TokenValidationResult.Invalid;
            }
        }

        // ── Helpers ──────────────────────────────────────────────────────────────

        private string ComputeHmac(string payload)
        {
            var keyBytes = Encoding.UTF8.GetBytes(_secret);
            var msgBytes = Encoding.UTF8.GetBytes(payload);
            using var hmac = new HMACSHA256(keyBytes);
            var hash = hmac.ComputeHash(msgBytes);
            // Hex-encode the hash so the result is ASCII-safe inside the payload string
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>Encodes bytes to a URL-safe Base64 string (no padding).</summary>
        private static string Base64UrlEncode(byte[] data) =>
            Convert.ToBase64String(data)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');

        /// <summary>Decodes a URL-safe Base64 string back to bytes.</summary>
        private static byte[] Base64UrlDecode(string value)
        {
            // Restore standard Base64 padding/characters
            var base64 = value.Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2: base64 += "=="; break;
                case 3: base64 += "=";  break;
            }
            return Convert.FromBase64String(base64);
        }
    }

    /// <summary>Result returned by <see cref="PaymentTokenService.ValidateToken"/>.</summary>
    public sealed class TokenValidationResult
    {
        public bool    IsValid { get; init; }
        public int     TripId  { get; init; }
        public decimal Amount  { get; init; }

        /// <summary>Convenience singleton for an invalid / rejected result.</summary>
        public static readonly TokenValidationResult Invalid =
            new() { IsValid = false, TripId = 0, Amount = 0m };
    }
}
