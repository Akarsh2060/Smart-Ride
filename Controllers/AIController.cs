using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using SmartRide.Models;
using SmartRide.Services;

namespace SmartRide.Controllers
{
    public class AIController : Controller
    {
        private readonly AIFareService _aiFareService;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public AIController(AIFareService aiFareService, IHttpContextAccessor httpContextAccessor)
        {
            _aiFareService = aiFareService;
            _httpContextAccessor = httpContextAccessor;
        }

        [HttpPost]
        public async Task<IActionResult> CalculateFare([FromBody] FareRequest request)
        {
            // Require any authenticated session (passenger or driver) — prevents anonymous quota abuse
            var ctx = _httpContextAccessor.HttpContext;
            bool authenticated = ctx?.Session.GetInt32("Pass_UserId") != null
                              || ctx?.Session.GetInt32("Drv_DriverId") != null;
            if (!authenticated)
                return Unauthorized(new { success = false, message = "Login required." });

            // Basic input validation
            if (request == null)
                return BadRequest(new { success = false, message = "Request body is required." });
            if (request.DistanceKm <= 0 || request.DistanceKm > 1000)
                return BadRequest(new { success = false, message = "Distance must be between 0 and 1000 km." });
            if (request.SeatsRequired < 1 || request.SeatsRequired > 8)
                return BadRequest(new { success = false, message = "Seats must be between 1 and 8." });

            try
            {
                var rideType = request.RideMode == "Shared" ? RideType.Shared : RideType.Private;

                var result = await _aiFareService.GetSmartFareAsync(
                    request.DistanceKm,
                    request.CabType,
                    request.BaseFarePerKm,
                    request.MinimumFare,
                    rideType,
                    request.SeatsRequired,
                    request.PickupLat,
                    request.PickupLng,
                    request.DropLat,
                    request.DropLng,
                    request.ActiveRidesInArea);

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
    }

    public class FareRequest
    {
        public double DistanceKm { get; set; }
        public string CabType { get; set; } = "Mini";
        public decimal BaseFarePerKm { get; set; }
        public decimal MinimumFare { get; set; }
        public string RideMode { get; set; } = "Private";
        public int SeatsRequired { get; set; } = 1;
        public double PickupLat { get; set; }
        public double PickupLng { get; set; }
        public double DropLat { get; set; }
        public double DropLng { get; set; }
        public int ActiveRidesInArea { get; set; }
    }
}
