using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SmartRide.Hubs;
using SmartRide.Models;
using Microsoft.AspNetCore.Http;

namespace SmartRide.Controllers.Api
{
    [ApiController]
    [Route("api/[controller]")]
    public class TripsController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<TripHub> _hubContext;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public TripsController(ApplicationDbContext context, IHubContext<TripHub> hubContext, IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _hubContext = hubContext;
            _httpContextAccessor = httpContextAccessor;
        }

        // ── Auth helpers ──────────────────────────────────────────────────────

        private int? PassengerSession()  => _httpContextAccessor.HttpContext?.Session.GetInt32("Pass_UserId");
        private int? DriverSession()     => _httpContextAccessor.HttpContext?.Session.GetInt32("Drv_DriverId");

        // POST /api/trips — Passenger creates a new trip request
        [HttpPost]
        public async Task<IActionResult> CreateTrip([FromBody] TripModel trip)
        {
            var userId = PassengerSession();
            if (userId == null)
                return Unauthorized(new { success = false, message = "Passenger login required." });

            try
            {
                if (trip == null)
                    return BadRequest(new { success = false, message = "Trip data is required" });

                // Force owner to be the authenticated passenger — never trust client-supplied User_ID
                trip.User_ID     = userId.Value;
                trip.Status      = "Pending";
                trip.BookingDate = DateTime.Now;

                // Reset sensitive fields that must not be set from client input
                trip.OtpHash           = null;
                trip.OtpExpiresAt      = null;
                trip.Phase             = TripPhase.Pending;
                trip.SharedRideGroupId = null;
                trip.Driver_ID         = null;

                _context.Trips.Add(trip);
                await _context.SaveChangesAsync();

                var tripNotification = new
                {
                    tripId          = trip.Trip_ID,
                    pickupLocation  = trip.PickupLocation,
                    destination     = trip.Destination,
                    distance        = trip.Distance,
                    totalFare       = trip.TotalFare,
                    rideMode        = trip.RideMode,
                    seats           = trip.Seats,
                    cabType         = trip.CabType,
                    scheduledDate   = trip.ScheduledDate,
                    status          = trip.Status,
                    bookingDate     = trip.BookingDate
                };

                await _hubContext.Clients.Group("AllDrivers").SendAsync("NewTripRequest", tripNotification);

                return Ok(new { success = true, tripId = trip.Trip_ID, message = "Trip created successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // PATCH /api/trips/{id}/accept — Driver accepts a trip
        [HttpPatch("{id}/accept")]
        public async Task<IActionResult> AcceptTrip(int id, [FromBody] DriverAcceptRequest request)
        {
            var driverId = DriverSession();
            if (driverId == null)
                return Unauthorized(new { success = false, message = "Driver login required." });

            // Only the authenticated driver can accept — ignore any DriverId from the request body
            request.DriverId = driverId.Value;

            try
            {
                using var tx = await _context.Database.BeginTransactionAsync();
                var trip = await _context.Trips.FindAsync(id);
                if (trip == null)
                {
                    await tx.RollbackAsync();
                    return NotFound(new { success = false, message = "Trip not found" });
                }

                if (trip.Status != "Pending")
                {
                    await tx.RollbackAsync();
                    return BadRequest(new { success = false, taken = true, message = "Trip is no longer pending" });
                }

                trip.Status    = "Confirmed";   // align with DriverController which uses "Confirmed"
                trip.Driver_ID = driverId.Value;
                trip.AcceptedAt = DateTime.UtcNow;

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                var driver = await _context.Drivers.FindAsync(driverId.Value);

                var tripNotification = new
                {
                    tripId  = trip.Trip_ID,
                    status  = trip.Status,
                    driver  = driver != null ? new
                    {
                        driverId       = driver.DriverId,
                        name           = driver.Name,
                        email          = driver.Email,
                        vehicleNumber  = driver.CarModel,
                        licensePlate   = driver.LicenseNo,
                        profilePicture = driver.ProfilePicture,
                        rating         = driver.AverageRating
                    } : null
                };

                await _hubContext.Clients.Group("AllDrivers").SendAsync("TripRequestTaken", new
                {
                    tripId = trip.Trip_ID,
                    acceptedByDriverId = driverId.Value
                });
                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripAccepted", tripNotification);

                return Ok(new { success = true, message = "Trip accepted successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // PATCH /api/trips/{id}/decline — Driver declines a trip
        [HttpPatch("{id}/decline")]
        public async Task<IActionResult> DeclineTrip(int id, [FromBody] DriverDeclineRequest request)
        {
            var driverId = DriverSession();
            if (driverId == null)
                return Unauthorized(new { success = false, message = "Driver login required." });

            try
            {
                var trip = await _context.Trips.FindAsync(id);
                if (trip == null)
                    return NotFound(new { success = false, message = "Trip not found" });

                if (trip.Status != "Pending")
                    return BadRequest(new { success = false, message = "Trip is no longer pending" });

                // Fix: was only sending SignalR without actually persisting anything
                // Trip stays Pending so other drivers can still accept it
                // Just notify the specific passenger who was waiting
                var tripNotification = new
                {
                    tripId  = trip.Trip_ID,
                    status  = "Declined",
                    reason  = request.Reason ?? "Driver declined the trip"
                };

                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripDeclined", tripNotification);

                return Ok(new { success = true, message = "Trip declined successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // PATCH /api/trips/{id}/status — Update trip status
        [HttpPatch("{id}/status")]
        public async Task<IActionResult> UpdateTripStatus(int id, [FromBody] UpdateStatusRequest request)
        {
            var driverId = DriverSession();
            if (driverId == null)
                return Unauthorized(new { success = false, message = "Driver login required." });

            // Whitelist valid status transitions a driver can make
            var allowed = new[] { "Started", "Arrived", "Completed", "Cancelled" };
            if (string.IsNullOrWhiteSpace(request.Status) || !allowed.Contains(request.Status))
                return BadRequest(new { success = false, message = $"Invalid status. Allowed values: {string.Join(", ", allowed)}" });

            try
            {
                var trip = await _context.Trips.FindAsync(id);
                if (trip == null)
                    return NotFound(new { success = false, message = "Trip not found" });

                // Only the assigned driver can update status
                if (trip.Driver_ID != driverId.Value)
                    return StatusCode(403, new { success = false, message = "You are not assigned to this trip." });

                trip.Status = request.Status;
                await _context.SaveChangesAsync();

                var tripNotification = new
                {
                    tripId    = trip.Trip_ID,
                    status    = trip.Status,
                    timestamp = DateTime.Now
                };

                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripStatusUpdate", tripNotification);

                return Ok(new { success = true, message = "Trip status updated successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        // POST /api/trips/{id}/location — Driver sends location update
        [HttpPost("{id}/location")]
        public async Task<IActionResult> SendLocationUpdate(int id, [FromBody] LocationUpdateRequest request)
        {
            var driverId = DriverSession();
            if (driverId == null)
                return Unauthorized(new { success = false, message = "Driver login required." });

            try
            {
                var trip = await _context.Trips.FindAsync(id);
                if (trip == null)
                    return NotFound(new { success = false, message = "Trip not found" });

                // Only the assigned driver can send location updates
                if (trip.Driver_ID != driverId.Value)
                    return StatusCode(403, new { success = false, message = "You are not assigned to this trip." });

                var locationData = new
                {
                    tripId    = trip.Trip_ID,
                    latitude  = request.Latitude,
                    longitude = request.Longitude,
                    timestamp = DateTime.Now
                };

                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("DriverLocationUpdate", locationData);

                return Ok(new { success = true, message = "Location update sent successfully" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    // Request models
    public class DriverAcceptRequest
    {
        public int DriverId { get; set; }
    }

    public class DriverDeclineRequest
    {
        public string? Reason { get; set; }
    }

    public class UpdateStatusRequest
    {
        public string Status { get; set; } = string.Empty;
    }

    public class LocationUpdateRequest
    {
        public decimal Latitude { get; set; }
        public decimal Longitude { get; set; }
    }
}
