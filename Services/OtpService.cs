using System;
using System.Security.Cryptography;
using System.Text;
using SmartRide.Models;

namespace SmartRide.Services
{
    /// <summary>
    /// Generates, hashes and validates ride OTPs.
    /// The plain-text OTP is shown to the passenger once and never persisted;
    /// only a SHA-256 hash + expiry window is stored in the Trip row.
    /// </summary>
    public static class OtpService
    {
        private const int OtpValidMinutes = 10;

        /// <summary>
        /// Generates a 4-digit OTP, stamps the trip with its hash + expiry,
        /// and returns the plain-text code to send to the passenger.
        /// Call SaveChanges() after this.
        /// </summary>
        public static string GenerateAndStamp(TripModel trip)
        {
            string plain = new Random().Next(1000, 9999).ToString();
            trip.OtpHash = Hash(plain);
            trip.OtpExpiresAt = DateTime.UtcNow.AddMinutes(OtpValidMinutes);
            return plain;
        }

        /// <summary>
        /// Returns true when <paramref name="plainOtp"/> matches the stored hash
        /// and the OTP has not expired.
        /// </summary>
        public static bool Verify(TripModel trip, string plainOtp)
        {
            if (string.IsNullOrEmpty(trip.OtpHash)) return false;
            if (trip.OtpExpiresAt.HasValue && DateTime.UtcNow > trip.OtpExpiresAt.Value) return false;
            return trip.OtpHash == Hash(plainOtp);
        }

        /// <summary>Clears hash + expiry after the OTP has been used.</summary>
        public static void Invalidate(TripModel trip)
        {
            trip.OtpHash = null;
            trip.OtpExpiresAt = null;
        }

        // ── internal ──────────────────────────────────────────────────────

        private static string Hash(string input)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(bytes);   // uppercase hex, no hyphens
        }
    }
}
