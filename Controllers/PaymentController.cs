using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using SmartRide.Hubs;
using SmartRide.Models;
using SmartRide.Services;

namespace SmartRide.Controllers
{
    /// <summary>
    /// Handles the passenger-facing payment page and payment confirmation.
    /// Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 3.1–3.6, 4.4, 4.5, 8.4, 8.5
    /// </summary>
    public class PaymentController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly PaymentTokenService _tokenService;
        private readonly IHubContext<TripHub> _hubContext;

        public PaymentController(
            ApplicationDbContext context,
            PaymentTokenService tokenService,
            IHubContext<TripHub> hubContext)
        {
            _context = context;
            _tokenService = tokenService;
            _hubContext = hubContext;
        }

        // ── GET /Payment/Pay/{token} ──────────────────────────────────────────

        /// <summary>
        /// Validates the signed payment token and renders the passenger-facing pay page.
        /// No session required — the token is the sole auth mechanism (Requirement 2.4, 8.4).
        /// Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 8.4, 8.5
        /// </summary>
        [HttpGet]
        [Route("Payment/Pay/{token}")]
        public IActionResult Pay(string token)
        {
            var validation = _tokenService.ValidateToken(token);

            if (!validation.IsValid)
            {
                ViewBag.ErrorMessage = "This payment link has expired or is invalid. Please ask your driver to share a new link.";
                return View("PayError");
            }

            // Load the Payment row with Trip → Driver eagerly loaded
            var payment = _context.Payments
                .Include(p => p.Trip)
                .FirstOrDefault(p => p.Trip_ID == validation.TripId);

            if (payment == null)
            {
                ViewBag.ErrorMessage = "Payment record not found. Please contact your driver.";
                return View("PayError");
            }

            // If already paid, show an informational view (Requirement 2.6)
            if (payment.Status == "Paid")
            {
                return View("AlreadyPaid");
            }

            // Load driver details for UPI ID display
            string driverName = "Driver";
            string upiId = "";

            if (payment.Trip?.Driver_ID.HasValue == true)
            {
                var driver = _context.Drivers.Find(payment.Trip.Driver_ID.Value);
                driverName = driver?.Name ?? "Driver";
                upiId = driver?.UpiId ?? "";
            }

            var viewModel = new PayViewModel
            {
                TripId = validation.TripId,
                Amount = validation.Amount,
                DriverName = driverName,
                UpiId = upiId,
                Token = token,
                PaymentUrl = $"{Request.Scheme}://{Request.Host}/Payment/Pay/{token}",
                UpiPayUrl = !string.IsNullOrWhiteSpace(upiId)
                    ? $"upi://pay?pa={Uri.EscapeDataString(upiId)}&pn={Uri.EscapeDataString(driverName)}&am={validation.Amount:F2}&cu=INR&tn=SmartRide+Trip+{validation.TripId}"
                    : ""
            };

            return View("Pay", viewModel);
        }

        // ── POST /Payment/ConfirmPayment ──────────────────────────────────────

        /// <summary>
        /// Confirms the UPI payment: validates token, marks Payment as Paid, broadcasts SignalR.
        /// Implements Algorithm 3 from the design document.
        /// Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> ConfirmPayment([FromBody] ConfirmPaymentRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Token))
                return BadRequest(new { success = false, message = "Invalid payment request." });

            var tipAmount = req.TipAmount ?? 0m;
            if (tipAmount < 0)
                return BadRequest(new { success = false, message = "Tip amount must be zero or positive." });
            // Cap tip at ₹500 to prevent accidental or malicious inflation of AmountCharged
            if (tipAmount > 500m)
                return BadRequest(new { success = false, message = "Tip amount cannot exceed ₹500." });

            // Validate token (Requirement 3.2)
            var validation = _tokenService.ValidateToken(req.Token ?? "");
            if (!validation.IsValid)
            {
                return BadRequest(new { success = false, message = "Invalid or expired payment link." });
            }

            // Load payment with trip details
            var payment = _context.Payments
                .Include(p => p.Trip)
                .FirstOrDefault(p => p.Trip_ID == validation.TripId);

            if (payment == null)
            {
                return NotFound(new { success = false, message = "Payment record not found." });
            }

            // Idempotency guard: already paid → return success without re-writing (Requirement 3.4)
            if (payment.Status == "Paid")
            {
                return Ok(new { success = true, alreadyConfirmed = true });
            }

            // Mark as paid (Requirement 3.1, 3.3)
            payment.Status = "Paid";
            payment.PaidAt = DateTime.UtcNow;
            payment.TransactionReference = null;
            payment.PaymentMethod = "UPI";
            if (tipAmount > 0)
                payment.AmountCharged = validation.Amount + tipAmount;
            _context.SaveChanges();

            // Broadcast PaymentConfirmed to both driver and passenger (Requirement 3.6)
            int driverId = payment.Trip?.Driver_ID ?? 0;
            int userId = payment.Trip?.User_ID ?? 0;
            var totalPaid = validation.Amount + tipAmount;

            var signalrPayload = new
            {
                tripId = validation.TripId,
                amount = totalPaid,
                tipAmount = tipAmount,
                paidAt = payment.PaidAt.Value.ToString("o")
            };

            if (driverId > 0)
            {
                await _hubContext.Clients
                    .Group($"Driver_{driverId}")
                    .SendAsync("PaymentConfirmed", signalrPayload);
            }

            if (userId > 0)
            {
                await _hubContext.Clients
                    .Group($"Passenger_{userId}")
                    .SendAsync("PaymentConfirmed", signalrPayload);
            }

            return Ok(new { success = true, redirectUrl = $"/User/TripThankYou/{validation.TripId}" });
        }

        // ── GET /Payment/Status/{tripId} ──────────────────────────────────────

        /// <summary>
        /// Returns the payment status for a trip. Driver session required (polling fallback).
        /// Requirements: 4.4, 4.5
        /// </summary>
        [HttpGet]
        [Route("Payment/Status/{tripId:int}")]
        public IActionResult GetPaymentStatus(int tripId)
        {
            // Guard: driver session required
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null)
            {
                return Unauthorized(new { message = "Driver session required." });
            }

            var payment = _context.Payments
                .FirstOrDefault(p => p.Trip_ID == tripId);

            if (payment == null)
            {
                return NotFound(new { message = "Payment record not found." });
            }

            return Ok(new { status = payment.Status });
        }
    }

    // ── View Models & Request DTOs ─────────────────────────────────────────────

    /// <summary>View model for the passenger payment page.</summary>
    public class PayViewModel
    {
        public int TripId { get; set; }
        public decimal Amount { get; set; }
        public string DriverName { get; set; } = "";
        public string UpiId { get; set; } = "";
        public string Token { get; set; } = "";
        public string PaymentUrl { get; set; } = "";
        public string UpiPayUrl { get; set; } = "";
    }

    /// <summary>Request body for POST /Payment/ConfirmPayment.</summary>
    public class ConfirmPaymentRequest
    {
        public string? Token { get; set; }
        public decimal? TipAmount { get; set; }
    }
}
