using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SmartRide.Hubs;
using SmartRide.Models;

namespace SmartRide.Services
{
    public class SosActivationService : ISosActivationService
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<TripHub> _hubContext;
        private readonly ISmsService _smsService;
        private readonly ILogger<SosActivationService> _logger;

        public SosActivationService(
            ApplicationDbContext context,
            IHubContext<TripHub> hubContext,
            ISmsService smsService,
            ILogger<SosActivationService> logger)
        {
            _context = context;
            _hubContext = hubContext;
            _smsService = smsService;
            _logger = logger;
        }

        public async Task<(bool Success, bool IsDuplicate, string? Error)> ActivateAsync(
            int tripId,
            string triggerType,
            double driverLat,
            double driverLng)
        {
            // ── Step 1: Duplicate guard ───────────────────────────────────────
            var existing = _context.SosEvents.FirstOrDefault(e => e.Trip_ID == tripId);
            if (existing != null)
            {
                if (triggerType == "ManualSOS")
                {
                    // Second manual attempt: reject without inserting
                    return (false, true, null);
                }
                else // "RouteDeviation" — fire a new Admin notification but don't insert
                {
                    try
                    {
                        var dupTrip = _context.Trips.FirstOrDefault(t => t.Trip_ID == tripId);
                        var dupPassenger = dupTrip != null
                            ? _context.Users.FirstOrDefault(u => u.User_ID == dupTrip.User_ID)
                            : null;
                        var dupDriver = dupTrip?.Driver_ID != null
                            ? _context.Drivers.FirstOrDefault(d => d.DriverId == dupTrip.Driver_ID)
                            : null;

                        var dupVehicle = !string.IsNullOrWhiteSpace(dupDriver?.VehicleNo)
                            ? dupDriver.VehicleNo
                            : (dupDriver?.LicenseNo ?? "");

                        var dupPayload = new SosAlertPayload
                        {
                            TripId       = tripId,
                            PassengerId  = dupPassenger?.User_ID ?? 0,
                            PassengerName = dupPassenger?.Name ?? "",
                            DriverId     = dupDriver?.DriverId ?? 0,
                            DriverName   = dupDriver?.Name ?? "",
                            DriverPhone  = dupDriver?.Phone ?? "",
                            VehicleNo    = dupVehicle,
                            Latitude     = driverLat,
                            Longitude    = driverLng,
                            TriggeredAt  = DateTime.UtcNow.ToString("o")
                        };

                        await _hubContext.Clients.Group("Admin")
                            .SendAsync("SosAlert", dupPayload);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "SosActivationService: Admin SignalR failed for duplicate RouteDeviation on trip {TripId}", tripId);
                    }

                    return (true, true, null);
                }
            }

            // ── Step 2: Persist SosEvent ──────────────────────────────────────
            var sosEvent = new SosEvent
            {
                Trip_ID              = tripId,
                TriggerType          = triggerType,
                ActivationTimestamp  = DateTime.UtcNow,
                DriverLatitude       = driverLat,
                DriverLongitude      = driverLng,
                ResolutionStatus     = "Active"
            };

            try
            {
                _context.SosEvents.Add(sosEvent);
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "SosActivationService: DB save failed for trip {TripId}", tripId);
                return (false, false, ex.Message);
            }

            // ── Step 3: Admin SignalR ─────────────────────────────────────────
            var trip      = _context.Trips.FirstOrDefault(t => t.Trip_ID == tripId);
            var passenger = trip != null
                ? _context.Users.FirstOrDefault(u => u.User_ID == trip.User_ID)
                : null;
            var driver    = trip?.Driver_ID != null
                ? _context.Drivers.FirstOrDefault(d => d.DriverId == trip.Driver_ID)
                : null;

            var vehicleNo = !string.IsNullOrWhiteSpace(driver?.VehicleNo)
                ? driver.VehicleNo
                : (driver?.LicenseNo ?? "");

            var payload = new SosAlertPayload
            {
                TripId        = tripId,
                PassengerId   = passenger?.User_ID ?? 0,
                PassengerName = passenger?.Name ?? "",
                DriverId      = driver?.DriverId ?? 0,
                DriverName    = driver?.Name ?? "",
                DriverPhone   = driver?.Phone ?? "",
                VehicleNo     = vehicleNo,
                Latitude      = driverLat,
                Longitude     = driverLng,
                TriggeredAt   = DateTime.UtcNow.ToString("o")
            };

            try
            {
                await _hubContext.Clients.Group("Admin").SendAsync("SosAlert", payload);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "SosActivationService: Admin SignalR send failed for trip {TripId} at {Timestamp}",
                    tripId, DateTime.UtcNow);
            }

            // ── Step 4: Passenger SignalR ─────────────────────────────────────
            var userId = passenger?.User_ID ?? 0;
            if (userId > 0)
            {
                try
                {
                    await _hubContext.Clients.Group($"Passenger_{userId}")
                        .SendAsync("SosActivated", new
                        {
                            tripId,
                            activatedAt = DateTime.UtcNow,
                            triggerType
                        });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "SosActivationService: Passenger SignalR send failed for trip {TripId}, passenger {UserId}",
                        tripId, userId);
                }
            }

            // ── Step 5: SMS to emergency contact ─────────────────────────────
            var emergencyPhone   = passenger?.EmergencyPhone;
            var emergencyContact = passenger?.EmergencyContact;

            if (string.IsNullOrWhiteSpace(emergencyPhone))
            {
                _logger.LogWarning(
                    "SosActivationService: No emergency phone for trip {TripId}. SMS skipped.", tripId);
            }
            else
            {
                var passengerName = passenger?.Name ?? "Unknown";
                var driverName    = driver?.Name ?? "Unknown";
                var driverPhone   = driver?.Phone ?? "Unknown";
                var pickupLoc     = trip?.PickupLocation ?? "Unknown";

                var smsMessage = $"EMERGENCY ALERT: {passengerName} is in a SmartRide trip. " +
                                 $"Driver: {driverName}, Phone: {driverPhone}, Vehicle: {vehicleNo}.";

                if (driverLat != 0 && driverLng != 0)
                    smsMessage += $" Live location: https://maps.google.com/maps?q={driverLat},{driverLng}";
                else
                    smsMessage += " (Driver location unavailable)";

                smsMessage += $" Pickup: {pickupLoc}";

                try
                {
                    await _smsService.SendAsync(emergencyPhone, smsMessage);
                }
                catch (Exception ex)
                {
                    // Mask all but the last 4 digits of the phone number in logs (Req 5.6)
                    var maskedPhone = emergencyPhone.Length > 4
                        ? new string('*', emergencyPhone.Length - 4) + emergencyPhone[^4..]
                        : emergencyPhone;

                    _logger.LogError(ex,
                        "SosActivationService: SMS send failed for trip {TripId} to {MaskedPhone}",
                        tripId, maskedPhone);
                }
            }

            return (true, false, null);
        }
    }
}
