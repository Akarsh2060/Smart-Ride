using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SmartRide.Models;
using SmartRide.Services;
using System.Collections.Generic;
using System.Linq;

namespace SmartRide.Hubs
{
    /// <summary>
    /// Payload sent to the Admin SignalR group when an SOS is triggered.
    /// </summary>
    public class SosAlertPayload
    {
        public int TripId { get; set; }
        public int PassengerId { get; set; }
        public string PassengerName { get; set; } = "";
        public int DriverId { get; set; }
        public string DriverName { get; set; } = "";
        public string DriverPhone { get; set; } = "";
        public string VehicleNo { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        /// <summary>UTC timestamp in ISO-8601 format, e.g. "2025-07-01T10:30:00Z".</summary>
        public string TriggeredAt { get; set; } = "";
    }

    public class TripHub : Hub
    {
        private readonly IRouteDeviationService _routeDeviationService;
        private readonly ISosActivationService _sosActivationService;
        private readonly ApplicationDbContext _context;
        private readonly ILogger<TripHub> _logger;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly DriverPresenceService _presence;

        public TripHub(
            IRouteDeviationService routeDeviationService,
            ISosActivationService sosActivationService,
            ApplicationDbContext context,
            ILogger<TripHub> logger,
            IHttpContextAccessor httpContextAccessor,
            DriverPresenceService presence)
        {
            _routeDeviationService = routeDeviationService;
            _sosActivationService  = sosActivationService;
            _context               = context;
            _logger                = logger;
            _httpContextAccessor   = httpContextAccessor;
            _presence              = presence;
        }

        // ── Session auth helpers ──────────────────────────────────────────────
        private int? PassengerSession() => _httpContextAccessor.HttpContext?.Session.GetInt32("Pass_UserId");
        private int? DriverSession()    => _httpContextAccessor.HttpContext?.Session.GetInt32("Drv_DriverId");
        private bool IsAdminSession()
        {
            var email = _httpContextAccessor.HttpContext?.Session.GetString("Adm_UserEmail");
            var name  = _httpContextAccessor.HttpContext?.Session.GetString("Adm_UserName");
            return name != null && email != null &&
                   _context.Users.Any(u => u.Email == email && u.Role == "Admin");
        }

        // ── Group management ──────────────────────────────────────────────

        public async Task JoinDriverGroup(int driverId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"Driver_{driverId}");
            await Clients.Caller.SendAsync("JoinedDriverGroup", driverId);
        }

        public async Task LeaveDriverGroup(int driverId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"Driver_{driverId}");
        }

        public async Task JoinPassengerGroup(int userId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"Passenger_{userId}");
            await Clients.Caller.SendAsync("JoinedPassengerGroup", userId);
        }

        public async Task LeavePassengerGroup(int userId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"Passenger_{userId}");
        }

        public async Task JoinAllDriversGroup()
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, "AllDrivers");
            await Clients.Caller.SendAsync("JoinedAllDrivers");
        }

        public async Task LeaveAllDriversGroup()
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, "AllDrivers");
        }

        /// <summary>Passenger joins booking-map presence channel for anonymous nearby-driver updates.</summary>
        public async Task JoinBookingMap()
        {
            if (PassengerSession() == null)
            {
                await Clients.Caller.SendAsync("Error", "Unauthorized: passenger session required.");
                return;
            }
            await Groups.AddToGroupAsync(Context.ConnectionId, "BookingMap");

            // Immediate restore snapshot (online + idle only)
            var snapshot = new List<object>();
            foreach (var p in _presence.GetAllFresh())
            {
                if (!IsDriverVisibleOnBookingMap(p.DriverId)) continue;
                snapshot.Add(new { id = p.DriverId, lat = p.Lat, lng = p.Lng });
            }
            await Clients.Caller.SendAsync("NearbyDriversSnapshot", new { drivers = snapshot });
        }

        public async Task LeaveBookingMap()
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, "BookingMap");
        }

        /// <summary>
        /// Driver went Online — upsert GPS and notify booking maps instantly.
        /// </summary>
        public async Task AnnounceOnline(double lat, double lng)
        {
            var driverId = DriverSession();
            if (driverId == null) return;
            if (lat == 0 && lng == 0) return;

            var driver = _context.Drivers.Find(driverId.Value);
            if (driver == null || !driver.IsAvailable || !driver.IsActive) return;
            if (HasActiveRide(driverId.Value)) return;

            _presence.Upsert(driverId.Value, lat, lng);

            var payload = new { id = driverId.Value, lat, lng };
            await Clients.Group("BookingMap").SendAsync("DriverOnline", payload);
            // Compat with existing passenger listeners
            await Clients.Group("BookingMap").SendAsync("OnlineDriverMoved", payload);
        }

        /// <summary>Driver went Offline — remove from booking maps instantly.</summary>
        public async Task AnnounceOffline()
        {
            var driverId = DriverSession();
            if (driverId == null) return;

            _presence.Remove(driverId.Value);
            var payload = new { id = driverId.Value };
            await Clients.Group("BookingMap").SendAsync("DriverOffline", payload);
        }

        /// <summary>
        /// Online idle driver GPS heartbeat for booking-map markers (no PII).
        /// Skipped when offline or on an active ride.
        /// </summary>
        public async Task BroadcastOnlinePresence(double lat, double lng)
        {
            var driverId = DriverSession();
            if (driverId == null) return;
            if (lat == 0 && lng == 0) return;

            var driver = _context.Drivers.Find(driverId.Value);
            if (driver == null || !driver.IsAvailable || !driver.IsActive) return;
            if (HasActiveRide(driverId.Value))
            {
                // Busy — ensure booking maps do not keep a stale marker
                _presence.Remove(driverId.Value);
                return;
            }

            _presence.Upsert(driverId.Value, lat, lng);

            var payload = new { id = driverId.Value, lat, lng };
            await Clients.Group("BookingMap").SendAsync("DriverLocationUpdated", payload);
            await Clients.Group("BookingMap").SendAsync("OnlineDriverMoved", payload);
        }

        private bool HasActiveRide(int driverId) =>
            _context.Trips.Any(t =>
                t.Driver_ID == driverId &&
                (t.Status == "Confirmed" || t.Status == "Started"));

        private bool IsDriverVisibleOnBookingMap(int driverId)
        {
            var driver = _context.Drivers.Find(driverId);
            if (driver == null || !driver.IsAvailable || !driver.IsActive) return false;
            if (driver.IsVerified != "Approved" && driver.IsVerified != "Verified" &&
                driver.AccountStatus != "Active") return false;
            return !HasActiveRide(driverId);
        }

        // Join a trip-specific chat room (both driver and passenger)
        public async Task JoinTripChat(int tripId)
        {
            // Must be either the assigned driver or the trip's passenger
            var driverId    = DriverSession();
            var passengerId = PassengerSession();

            if (driverId == null && passengerId == null)
            {
                await Clients.Caller.SendAsync("Error", "Unauthorized: session required.");
                return;
            }

            if (driverId != null)
            {
                var trip = _context.Trips.Find(tripId);
                if (trip == null || trip.Driver_ID != driverId.Value)
                {
                    await Clients.Caller.SendAsync("Error", "Unauthorized: not your trip.");
                    return;
                }
            }
            else if (passengerId != null)
            {
                var trip = _context.Trips.Find(tripId);
                if (trip == null || trip.User_ID != passengerId.Value)
                {
                    await Clients.Caller.SendAsync("Error", "Unauthorized: not your trip.");
                    return;
                }
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, $"TripChat_{tripId}");
            await Clients.Caller.SendAsync("JoinedTripChat", tripId);
        }

        public async Task LeaveTripChat(int tripId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"TripChat_{tripId}");
        }

        // ── Notifications (server → clients) ─────────────────────────────

        public async Task NotifyNewTripRequest(object tripData)
        {
            await Clients.Group("AllDrivers").SendAsync("NewTripRequest", tripData);
        }

        public async Task NotifyTripAccepted(int passengerId, object tripData)
        {
            await Clients.Group($"Passenger_{passengerId}").SendAsync("TripAccepted", tripData);
        }

        public async Task NotifyTripRequestTaken(object data)
        {
            await Clients.Group("AllDrivers").SendAsync("TripRequestTaken", data);
        }

        public async Task NotifyTripDeclined(int passengerId, object tripData)
        {
            await Clients.Group($"Passenger_{passengerId}").SendAsync("TripDeclined", tripData);
        }

        public async Task NotifyTripStatusUpdate(int passengerId, object tripData)
        {
            await Clients.Group($"Passenger_{passengerId}").SendAsync("TripStatusUpdate", tripData);
        }

        public async Task NotifyPaymentRequested(int passengerId, object paymentData)
        {
            await Clients.Group($"Passenger_{passengerId}").SendAsync("PaymentRequested", paymentData);
        }

        // ── Real-time location ────────────────────────────────────────────

        /// <summary>Driver streams GPS position to the passenger's group.</summary>
        public async Task SendLocationUpdate(int passengerId, object locationData)
        {
            await Clients.Group($"Passenger_{passengerId}").SendAsync("DriverLocationUpdate", locationData);

            // ── Route deviation detection ─────────────────────────────────
            try
            {
                double lat = 0, lng = 0;
                if (locationData is System.Text.Json.JsonElement elem)
                {
                    if (elem.TryGetProperty("latitude", out var latProp))  lat = latProp.GetDouble();
                    if (elem.TryGetProperty("longitude", out var lngProp)) lng = lngProp.GetDouble();
                }

                var trip = _context.Trips.FirstOrDefault(t => t.User_ID == passengerId && t.Status == "Started");

                if (trip != null && lat != 0 && trip.PickupLat != 0 && trip.DropLat != 0)
                {
                    bool isDeviation = _routeDeviationService.IsDeviation(
                        (lat, lng),
                        (trip.PickupLat, trip.PickupLng),
                        (trip.DropLat,   trip.DropLng));

                    // Route deviation: silent admin-side handling only — no passenger toast
                    if (isDeviation)
                    {
                        // no-op for passenger UI
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "TripHub.SendLocationUpdate: Route deviation check failed for passenger {PassengerId}",
                    passengerId);
            }
        }

        // ── Persistent driver progress (Phase 2A) ────────────────────────

        /// <summary>
        /// Called by the driver client on every animation frame tick (≈ every 1.5–2 s).
        /// 
        /// Database write:
        ///   UPDATE Trips
        ///   SET DriverCurrentLat   = latitude,
        ///       DriverCurrentLng   = longitude,
        ///       RouteProgressRatio = progressRatio
        ///   WHERE Trip_ID = tripId
        ///     AND Status IN ('Confirmed', 'Started')
        ///
        /// The Status guard ensures we only write to trips that are actively in
        /// progress.  Completed, Cancelled, and Pending trips are skipped silently.
        ///
        /// After the DB write the method broadcasts the existing DriverLocationUpdate
        /// event to the passenger's group using the same payload structure as
        /// SendLocationUpdate, so the passenger JS requires no changes.
        ///
        /// Errors are caught and logged; a failure here must never surface to the
        /// driver UI or interrupt the animation loop.
        /// </summary>
        public async Task UpdateDriverProgress(
            int    tripId,
            double latitude,
            double longitude,
            double progressRatio)
        {
            try
            {
                var trip = _context.Trips.FirstOrDefault(t =>
                    t.Trip_ID == tripId &&
                    (t.Status == "Confirmed" || t.Status == "Started"));

                if (trip != null)
                {
                    int? driverIdVal = trip.Driver_ID;
                    trip.DriverCurrentLat   = latitude;
                    trip.DriverCurrentLng   = longitude;
                    trip.RouteProgressRatio = Math.Clamp(progressRatio, 0.0, 1.0);

                    // For shared rides: propagate the same driver position to all
                    // co-passengers so their DB rows and maps stay in sync.
                    if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
                    {
                        var groupTrips = _context.Trips
                            .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId
                                     && t.Driver_ID == driverIdVal
                                     && (t.Status == "Confirmed" || t.Status == "Started"))
                            .ToList();

                        foreach (var gt in groupTrips)
                        {
                            gt.DriverCurrentLat   = latitude;
                            gt.DriverCurrentLng   = longitude;
                            gt.RouteProgressRatio = Math.Clamp(progressRatio, 0.0, 1.0);
                        }
                    }

                    await _context.SaveChangesAsync();
                }
                else
                {
                    // Trip not found or not active — skip DB write but still broadcast
                    // so the passenger map keeps updating if the status transition is
                    // racing with this call.
                    _logger.LogDebug(
                        "TripHub.UpdateDriverProgress: Trip {TripId} not found or not active — " +
                        "DB write skipped, broadcast continuing.",
                        tripId);
                }

                // ── 2. Broadcast DriverLocationUpdate to all passengers in this trip ──
                // For shared rides every co-passenger gets the same payload so their
                // maps stay in sync.  Single-passenger trips behave exactly as before.
                if (trip != null)
                {
                    int? driverIdVal = trip.Driver_ID;
                    var locationPayload = new
                    {
                        tripId,
                        latitude,
                        longitude,
                        progressRatio = trip.RouteProgressRatio,
                        timestamp = DateTime.UtcNow
                    };

                    _logger.LogInformation(
                        "[SR-GPS] 3.hub.broadcast DriverLocationUpdate Trip {TripId} Passenger {PassengerId} lat={Lat} lng={Lng}",
                        tripId, trip.User_ID, latitude, longitude);

                    if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
                    {
                        // Broadcast to every passenger in the shared group.
                        // Each passenger receives their own Trip_ID in the payload —
                        // not the anchor trip's ID — so their dashboard can match
                        // the event to the correct booking row.
                        var groupTripPairs = _context.Trips
                            .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId
                                     && t.Driver_ID == driverIdVal
                                     && (t.Status == "Confirmed" || t.Status == "Started"))
                            .Select(t => new { t.User_ID, t.Trip_ID })
                            .ToList();

                        foreach (var pair in groupTripPairs)
                        {
                            // Build a per-passenger payload so tripId matches their own row
                            var passengerPayload = new
                            {
                                tripId    = pair.Trip_ID,   // passenger-specific, not the anchor
                                latitude,
                                longitude,
                                progressRatio = trip.RouteProgressRatio,
                                timestamp = DateTime.UtcNow
                            };
                            await Clients
                                .Group($"Passenger_{pair.User_ID}")
                                .SendAsync("DriverLocationUpdate", passengerPayload);
                        }
                    }
                    else
                    {
                        await Clients
                            .Group($"Passenger_{trip.User_ID}")
                            .SendAsync("DriverLocationUpdate", locationPayload);
                    }
                }
            }
            catch (Exception ex)
            {
                // Log and swallow — a persistence failure must not crash the hub
                // or break the driver's animation loop.
                _logger.LogError(ex,
                    "TripHub.UpdateDriverProgress: Failed for Trip {TripId} " +
                    "at ({Lat}, {Lng}), progress {Ratio}",
                    tripId, latitude, longitude, progressRatio);
            }
        }

        // ── Real-time chat ────────────────────────────────────────────────

        /// <summary>
        /// Send a chat message inside a trip.  
        /// Both driver and passenger call this; everyone in TripChat_{tripId} receives it.
        /// senderRole: "driver" | "passenger"
        /// </summary>
        public async Task SendTripMessage(int tripId, string senderRole, string senderName, string message)
        {
            // Must be either the assigned driver or the passenger — verify session
            var driverId    = DriverSession();
            var passengerId = PassengerSession();
            if (driverId == null && passengerId == null)
            {
                await Clients.Caller.SendAsync("Error", "Unauthorized: session required.");
                return;
            }

            // Validate message length
            if (string.IsNullOrWhiteSpace(message) || message.Length > 1000)
            {
                await Clients.Caller.SendAsync("Error", "Message must be 1–1000 characters.");
                return;
            }

            // Derive senderRole from session — never trust client-supplied role
            string verifiedRole = driverId != null ? "driver" : "passenger";

            var payload = new
            {
                tripId,
                senderRole = verifiedRole,
                senderName,
                message,
                timestamp = DateTime.UtcNow.ToString("HH:mm")
            };
            await Clients.Group($"TripChat_{tripId}").SendAsync("ReceiveTripMessage", payload);
        }

        // ── Admin group ───────────────────────────────────────────────────

        /// <summary>Adds the calling connection to the "Admin" SignalR group.</summary>
        public async Task JoinAdminGroup()
        {
            if (!IsAdminSession())
            {
                await Clients.Caller.SendAsync("Error", "Unauthorized: admin session required.");
                return;
            }
            await Groups.AddToGroupAsync(Context.ConnectionId, "Admin");
            await Clients.Caller.SendAsync("JoinedAdminGroup");
        }

        /// <summary>Removes the calling connection from the "Admin" SignalR group.</summary>
        public async Task LeaveAdminGroup()
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, "Admin");
        }

        /// <summary>
        /// Broadcasts an SOS alert to every connection in the "Admin" group.
        /// Can also be invoked server-side via IHubContext&lt;TripHub&gt;.
        /// </summary>
        public async Task BroadcastSosAlert(SosAlertPayload payload)
        {
            await Clients.Group("Admin").SendAsync("SosAlert", payload);
        }
    }
}
