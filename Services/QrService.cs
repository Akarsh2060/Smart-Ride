using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SmartRide.Services
{
    /// <summary>
    /// Generates a UPI QR code PNG for a driver and saves it to wwwroot/qr/.
    /// Uses qrserver.com API to render the QR — no extra NuGet packages required.
    /// </summary>
    public class QrService
    {
        private readonly IHttpClientFactory _http;
        private readonly string _wwwRoot;

        public QrService(IHttpClientFactory http, Microsoft.AspNetCore.Hosting.IWebHostEnvironment env)
        {
            _http = http;
            _wwwRoot = env.WebRootPath;
        }

        /// <summary>
        /// Generates (or regenerates) a UPI QR PNG for the given driver.
        /// Returns the web-relative path, e.g. "/qr/driver_42.png".
        /// </summary>
        public async Task<string> GenerateUpiQrAsync(int driverId, string upiId, string payeeName, decimal amount = 0)
        {
            // Standard UPI deep-link that any UPI app (GPay, PhonePe, Paytm…) can scan
            string upiUri = $"upi://pay?pa={Uri.EscapeDataString(upiId)}" +
                            $"&pn={Uri.EscapeDataString(payeeName)}" +
                            (amount > 0 ? $"&am={amount:F2}" : "") +
                            "&cu=INR";

            string chartUrl = $"https://api.qrserver.com/v1/create-qr-code/?size=300x300&data={Uri.EscapeDataString(upiUri)}";

            var dir = Path.Combine(_wwwRoot, "qr");
            Directory.CreateDirectory(dir);
            var fileName = $"driver_{driverId}.png";
            var filePath = Path.Combine(dir, fileName);

            using var client = _http.CreateClient();
            var bytes = await client.GetByteArrayAsync(chartUrl);
            await File.WriteAllBytesAsync(filePath, bytes);

            return $"/qr/{fileName}";
        }
    }
}
