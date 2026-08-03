using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartRide.Models;
using SmartRide.Hubs;
using SmartRide.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;

namespace SmartRide.Controllers
{
    public class DriverController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<TripHub> _hubContext;
        private readonly QrService _qrService;
        private readonly PaymentTokenService _paymentTokenService;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ISharedRideMatchingService _sharedMatching;
        private readonly ISharedRideRealtimeService _sharedRealtime;
        private readonly ISharedRideReservationService _reservationService;
        private readonly DriverPresenceService _presence;
        private readonly IVehicleCatalogService _vehicleCatalog;
        private readonly IDynamicFareEngine _fareEngine;

        public DriverController(
            ApplicationDbContext context,
            IHubContext<TripHub> hubContext,
            QrService qrService,
            PaymentTokenService paymentTokenService,
            IHttpContextAccessor httpContextAccessor,
            ISharedRideMatchingService sharedMatching,
            ISharedRideRealtimeService sharedRealtime,
            ISharedRideReservationService reservationService,
            DriverPresenceService presence,
            IVehicleCatalogService vehicleCatalog,
            IDynamicFareEngine fareEngine)
        {
            _context = context;
            _hubContext = hubContext;
            _qrService = qrService;
            _paymentTokenService = paymentTokenService;
            _httpContextAccessor = httpContextAccessor;
            _sharedMatching = sharedMatching;
            _sharedRealtime = sharedRealtime;
            _reservationService = reservationService;
            _presence = presence;
            _vehicleCatalog = vehicleCatalog;
            _fareEngine = fareEngine;
        }

        // 1. Driver Dashboard
        public IActionResult Dashboard()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.Find(driverId);
            ViewBag.DriverName = driver?.Name ?? "Driver";
            ViewBag.DriverId   = driverId.Value;
            ViewBag.DriverProfilePic = driver?.ProfilePicture;
            // Demo location — used instead of real GPS on localhost
            ViewBag.DemoLat = driver?.DemoLat;
            ViewBag.DemoLng = driver?.DemoLng;

            var completedRides = _context.Trips
                .Where(t => t.Driver_ID == driverId.Value && t.Status == "Completed")
                .ToList();

            ViewBag.TotalRidesCount = completedRides.Count;
            ViewBag.AverageRating = driver?.AverageRating ?? 4.5;

            // Today's earnings = driver's actual payout from completed trips today
            // For Cash/DriverUPI: payout = 75% of fare
            // For CompanyQR: payout comes from company later (PendingPayout), not counted yet
            var todayCommissions = _context.DriverCommissions
                .Where(c => c.DriverId == driverId.Value &&
                            c.CreatedAt.Date == DateTime.Today &&
                            c.PaymentMethod != "CompanyQR")
                .ToList();
            double todayEarnings = todayCommissions.Sum(c => (double)c.DriverPayout);
            // Fallback: if no commission rows yet, use gross fare from completed trips
            if (!todayCommissions.Any())
            {
                foreach (var r in completedRides)
                {
                    if (r.BookingDate.Date == DateTime.Today && double.TryParse(r.TotalFare, out double fare))
                        todayEarnings += fare;
                }
            }
            ViewBag.TodayEarnings = todayEarnings.ToString("0.00");

            // Commission due (Cash + DriverUPI trips where driver owes company)
            var commissionDue = _context.DriverCommissions
                .Where(c => c.DriverId == driverId.Value && c.Status == "Due")
                .Sum(c => (decimal?)c.CommissionAmount) ?? 0m;
            ViewBag.CommissionDue = commissionDue;
            ViewBag.DueBlocked = commissionDue >= 1000m;

            var newRequests = (driver?.IsAvailable == true)
                ? _context.Trips.Where(t => t.Status == "Pending").ToList()
                    .Where(t => _vehicleCatalog.DriverMatchesCabType(driver, t.CabType))
                    .ToList()
                : new List<TripModel>();

            var activeRides = _context.Trips
                .Include(t => t.User)
                .Where(t => t.Driver_ID == driverId.Value && (t.Status == "Confirmed" || t.Status == "Started"))
                .ToList();
            ViewBag.ActiveRides = activeRides;

            var firstShared = activeRides.FirstOrDefault(t => t.RideMode == "Shared" && !string.IsNullOrEmpty(t.SharedRideGroupId));
            if (firstShared != null && _sharedMatching != null)
            {
                var plan = _sharedMatching.GetNavigationPlanAsync(firstShared.Trip_ID).GetAwaiter().GetResult();
                ViewBag.NavigationPlan = plan != null ? System.Text.Json.JsonSerializer.Serialize(plan) : null;
            }
            else
            {
                ViewBag.NavigationPlan = null;
            }

            ViewBag.IsAvailable = driver?.IsAvailable ?? true;
            ViewBag.HasActiveRide = activeRides.Count > 0;

            // Cab capacity for seat visualisation
            var firstActive = activeRides.FirstOrDefault();
            if (firstActive != null)
            {
                var cabData = _context.CabTypes.FirstOrDefault(c => c.Name == firstActive.CabType);
                ViewBag.CabCapacity = cabData?.Capacity ?? 4;
            }
            else
            {
                ViewBag.CabCapacity = 4;
            }

            return View(newRequests);
        }

        // 2z. Set Online/Offline status
        [HttpPost]
        public async Task<IActionResult> SetOnlineStatus([FromBody] OnlineStatusDto dto)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false });
            var driver = _context.Drivers.Find(driverId.Value);
            if (driver == null) return Json(new { success = false });

            // Cannot toggle while on an active ride
            bool busy = _context.Trips.Any(t =>
                t.Driver_ID == driverId.Value &&
                (t.Status == "Confirmed" || t.Status == "Started"));
            if (busy)
            {
                return Json(new
                {
                    success = false,
                    blocked = true,
                    message = "You cannot change availability while an active ride is in progress."
                });
            }

            driver.IsAvailable = dto.IsOnline;
            _context.SaveChanges();

            if (!dto.IsOnline)
            {
                _presence.Remove(driverId.Value);
                await _hubContext.Clients.Group("BookingMap")
                    .SendAsync("DriverOffline", new { id = driverId.Value });
            }

            return Json(new { success = true, isOnline = dto.IsOnline });
        }

        private async Task HideDriverFromBookingMapAsync(int driverId)
        {
            _presence.Remove(driverId);
            await _hubContext.Clients.Group("BookingMap")
                .SendAsync("DriverRideStarted", new { id = driverId });
            await _hubContext.Clients.Group("BookingMap")
                .SendAsync("DriverOffline", new { id = driverId });
        }

        private async Task NotifyDriverRideCompletedAsync(int driverId)
        {
            // Marker reappears only after client AnnounceOnline with fresh GPS
            await _hubContext.Clients.Group("BookingMap")
                .SendAsync("DriverRideCompleted", new { id = driverId });
        }

        // 2a. Get Pending Requests (AJAX — for live Requests tab refresh)
        [HttpGet]
        public IActionResult GetPendingRequests()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null)
                return Unauthorized(new { success = false });

            var driver = _context.Drivers.Find(driverId.Value);
            if (driver == null || !driver.IsAvailable)
                return Json(new { success = true, trips = Array.Empty<object>(), offline = true });

            var driverCategory = _vehicleCatalog.ResolveDriverCabTypeName(driver);
            if (string.IsNullOrEmpty(driverCategory))
                return Json(new { success = true, trips = Array.Empty<object>(), message = "Vehicle category not set." });

            // Return Pending trips matching this driver's vehicle category (last 2 min)
            var cutoff = DateTime.Now.AddMinutes(-2);
            var trips = _context.Trips
                .Where(t => t.Status == "Pending" && t.BookingDate >= cutoff && t.CabType == driverCategory)
                .OrderByDescending(t => t.BookingDate)
                .ToList();

            var result = trips.Select(t => new
            {
                tripId        = t.Trip_ID,
                pickupLocation = t.PickupLocation ?? "",
                destination   = t.Destination ?? "",
                distance      = t.Distance ?? "0",
                totalFare     = t.TotalFare ?? "0",
                rideMode      = t.RideMode ?? "Private",
                secsLeft      = Math.Max(0, 120 - (int)(DateTime.Now - t.BookingDate).TotalSeconds)
            });

            return Json(new { success = true, trips = result });
        }

        [HttpGet]
        public IActionResult GetActiveRides()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null)
                return Unauthorized(new { success = false });

            var trips = _context.Trips
                .Include(t => t.User)
                .Where(t => t.Driver_ID == driverId.Value && (t.Status == "Confirmed" || t.Status == "Started"))
                .OrderByDescending(t => t.Status == "Started")
                .ThenBy(t => t.AcceptedAt ?? t.BookingDate)
                .ToList();

            // Get waypoints for these trips
            var tripIds = trips.Select(t => t.Trip_ID).ToList();
            var waypoints = _context.DriverWaypoints
                .Where(w => tripIds.Contains(w.TripId))
                .ToList();

            var result = trips.Select(t => new
            {
                tripId = t.Trip_ID,
                userId = t.User_ID,
                passengerName = t.User?.Name ?? "",
                pickupLocation = t.PickupLocation ?? "",
                destination = t.Destination ?? "",
                pickupLat = t.PickupLat,
                pickupLng = t.PickupLng,
                dropLat = t.DropLat,
                dropLng = t.DropLng,
                progress = t.RouteProgressRatio,
                driverLat = t.DriverCurrentLat,
                driverLng = t.DriverCurrentLng,
                status = t.Status ?? "",
                rideMode = t.RideMode ?? "Private",
                totalFare = t.TotalFare ?? "0",
                distance = t.Distance ?? "0",
                // P2 OTP state: has a non-null OtpHash means OTP not yet verified for this trip
                hasOtpPending = !string.IsNullOrEmpty(t.OtpHash),
                sharedGroupId = t.SharedRideGroupId ?? "",
                // Waypoint data for yellow pin display
                waypoint = waypoints.FirstOrDefault(w => w.TripId == t.Trip_ID) != null 
                    ? new {
                        id = waypoints.FirstOrDefault(w => w.TripId == t.Trip_ID).Id,
                        latitude = waypoints.FirstOrDefault(w => w.TripId == t.Trip_ID).Latitude,
                        longitude = waypoints.FirstOrDefault(w => w.TripId == t.Trip_ID).Longitude,
                        locationName = waypoints.FirstOrDefault(w => w.TripId == t.Trip_ID).LocationName,
                        isReached = waypoints.FirstOrDefault(w => w.TripId == t.Trip_ID).IsReached
                    } 
                    : null
            });

            // For shared groups with a Started anchor: also include Confirmed co-passenger trips
            // (they might not share Driver_ID yet until AcceptRide sets it)
            return Json(new { success = true, trips = result });
        }

        // 2. Accept Ride Request
        [HttpPost]
        public async Task<IActionResult> AcceptRide(int id, double? driverLat, double? driverLng)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                var self = _context.Drivers.Find(driverId.Value);
                if (self == null || !self.IsAvailable)
                    return Json(new { success = false, message = "You are offline. Go online to accept rides." });

                var tripPeek = await _context.Trips.FindAsync(id);
                if (tripPeek != null && !_vehicleCatalog.DriverMatchesCabType(self, tripPeek.CabType))
                    return Json(new { success = false, message = "This ride requires a different vehicle category." });

                // Commission due check — block if ≥ ₹1000 outstanding
                var commissionDue = _context.DriverCommissions
                    .Where(c => c.DriverId == driverId.Value && c.Status == "Due")
                    .Sum(c => (decimal?)c.CommissionAmount) ?? 0m;

                if (commissionDue >= 1000m)
                    return Json(new
                    {
                        success = false,
                        blocked = true,
                        message = $"You have ₹{commissionDue:0.00} in outstanding commission. Please pay your dues before accepting new rides."
                    });

                // Use a transaction + re-read inside it to prevent two drivers accepting the same trip
                using var tx = await _context.Database.BeginTransactionAsync();
                try
                {
                    var trip = await _context.Trips.FindAsync(id);
                    if (trip == null) { await tx.RollbackAsync(); return Json(new { success = false, message = "Ride not found" }); }

                    // Re-check status inside the transaction — prevents the race condition where
                    // two drivers read "Pending" concurrently and both attempt to accept
                    if (trip.Status != "Pending")
                    {
                        await tx.RollbackAsync();
                        return Json(new { success = false, taken = true, message = "This ride has already been accepted by another driver." });
                    }

                    var driver = _context.Drivers.Find(driverId.Value);
                    if (driver == null) { await tx.RollbackAsync(); return Json(new { success = false, message = "Driver not found" }); }

                    // Generate OTP immediately on trip acceptance
                    string otp = OtpService.GenerateAndStamp(trip);

                    if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
                    {
                        var groupTrips = _context.Trips
                            .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId && t.Status == "Pending")
                            .ToList();

                        foreach (var t in groupTrips)
                        {
                            t.Status      = "Confirmed";
                            t.Driver_ID   = driverId.Value;
                            t.OtpHash     = trip.OtpHash;
                            t.OtpExpiresAt = trip.OtpExpiresAt;
                            t.AcceptedAt  = DateTime.UtcNow;
                            if (driverLat.HasValue && driverLng.HasValue)
                            {
                                t.DriverCurrentLat = driverLat.Value;
                                t.DriverCurrentLng = driverLng.Value;
                            }
                        }

                        // Calculate shared ride fares using DynamicFareEngine
                        var cabData = _context.CabTypes.FirstOrDefault(c => c.Name == trip.CabType);
                        if (cabData != null)
                        {
                            // Include both new group trips AND any existing Started trips in the same group
                            var allGroupTrips = _context.Trips
                                .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId 
                                         && (t.Status == "Confirmed" || t.Status == "Started")
                                         && t.Driver_ID == driverId.Value)
                                .ToList();
                            CalculateSharedFaresWithOverlap(allGroupTrips, cabData);
                        }

                        // Detect mid-ride match BEFORE commit while context is still in transaction
                        var groupTripIds = groupTrips.Select(g => g.Trip_ID).ToList();
                        var existingStartedTrips = _context.Trips
                            .Where(t => t.Driver_ID == driverId.Value
                                     && t.Status == "Started"
                                     && t.SharedRideGroupId == trip.SharedRideGroupId
                                     && !groupTripIds.Contains(t.Trip_ID))
                            .Select(t => new { t.Trip_ID, t.User_ID })
                            .ToList();

                        await _context.SaveChangesAsync();
                        await tx.CommitAsync();
                        // ── Transaction closed — all _context queries below use a fresh connection ──

                        // Create driver waypoints for each passenger in the shared ride
                        foreach (var t in groupTrips)
                        {
                            var existingWaypoint = _context.DriverWaypoints
                                .FirstOrDefault(w => w.TripId == t.Trip_ID);
                            
                            if (existingWaypoint == null)
                            {
                                var waypoint = new DriverWaypoint
                                {
                                    TripId = t.Trip_ID,
                                    UserId = t.User_ID,
                                    Latitude = t.PickupLat,
                                    Longitude = t.PickupLng,
                                    LocationName = t.PickupLocation,
                                    WaypointType = "pickup",
                                    IsReached = false,
                                    CreatedAt = DateTime.UtcNow
                                };
                                _context.DriverWaypoints.Add(waypoint);
                            }
                        }
                        await _context.SaveChangesAsync();

                        // Remove request from every other driver's dashboard immediately
                        await _hubContext.Clients.Group("AllDrivers").SendAsync("TripRequestTaken", new
                        {
                            tripId = trip.Trip_ID,
                            groupId = trip.SharedRideGroupId,
                            acceptedByDriverId = driverId.Value
                        });

                        var plan = await _sharedMatching.GetNavigationPlanAsync(id);
                        var passengerIds = groupTrips.Select(t => t.User_ID).ToList();

                        foreach (var t in groupTrips)
                        {
                            await _hubContext.Clients.Group($"Passenger_{t.User_ID}").SendAsync("TripAccepted", new
                            {
                                tripId = t.Trip_ID,
                                status = "Confirmed",
                                otp = otp,
                                driver = new
                                {
                                    driverId       = driver.DriverId,
                                    name           = driver.Name,
                                    email          = driver.Email,
                                    vehicleNumber  = driver.CarModel,
                                    licensePlate   = driver.VehicleNo ?? driver.LicenseNo,
                                    vehicleColor   = driver.VehicleColor,
                                    profilePicture = driver.ProfilePicture,
                                    rating         = driver.AverageRating,
                                    lat            = driverLat,
                                    lng            = driverLng
                                },
                                navigation = plan,
                                passengerCount = plan?.PassengerCount ?? groupTrips.Count
                            });
                        }

                        // Do NOT LockGroupAsync here — Dynamic Shared Ride matching continues
                        // after accept until RideLockWorker detects pickup crossing.
                        if (plan is not null)
                        {
                            Console.WriteLine($"[DIAG-2a] AcceptRide PublishRouteUpdated plan.Stops={plan.Stops.Count} groupKey={trip.SharedRideGroupId}");
                            await _sharedRealtime.PublishRouteUpdatedAsync(plan, passengerIds, driverId.Value);
                            Console.WriteLine($"[DIAG-2b] AcceptRide PublishDriverNavigationUpdated plan.Stops={plan.Stops.Count}");
                            await _sharedRealtime.PublishDriverNavigationUpdatedAsync(plan, driverId.Value);
                            await _sharedRealtime.PublishPassengerCountUpdatedAsync(new
                            {
                                groupKey = trip.SharedRideGroupId,
                                passengerCount = plan.PassengerCount
                            }, passengerIds, driverId.Value);
                        }

                        // ── Mid-ride shared mode detection (data captured before commit) ──────────
                        if (existingStartedTrips.Any())
                        {
                            var p2User = _context.Users.Find(trip.User_ID);
                            var p2Waypoint = _context.DriverWaypoints.FirstOrDefault(w => w.TripId == trip.Trip_ID);
                            var stopAddedPayload = new
                            {
                                groupKey     = trip.SharedRideGroupId,
                                p2TripId     = trip.Trip_ID,
                                p2UserId     = trip.User_ID,
                                p2UserName   = p2User?.Name ?? "",
                                pickupLat    = trip.PickupLat,
                                pickupLng    = trip.PickupLng,
                                pickupLabel  = trip.PickupLocation ?? "",
                                dropLat      = trip.DropLat,
                                dropLng      = trip.DropLng,
                                dropLabel    = trip.Destination ?? "",
                                navigation   = plan,
                                // Waypoint data for yellow pin display
                                waypoint = p2Waypoint != null ? new {
                                    id = p2Waypoint.Id,
                                    latitude = p2Waypoint.Latitude,
                                    longitude = p2Waypoint.Longitude,
                                    locationName = p2Waypoint.LocationName,
                                    isReached = p2Waypoint.IsReached
                                } : null
                            };
                            foreach (var st in existingStartedTrips)
                            {
                                Console.WriteLine($"[DIAG-2c] AcceptRide SendAsync SharedRideStopAdded to Passenger_{st.User_ID} navStops={plan?.Stops.Count ?? -1}");
                                await _hubContext.Clients.Group($"Passenger_{st.User_ID}")
                                    .SendAsync("SharedRideStopAdded", stopAddedPayload);
                            }
                            await _hubContext.Clients.Group($"Driver_{driverId.Value}")
                                .SendAsync("SharedRideMidRideMatch", stopAddedPayload);
                        }
                    }
                    else
                    {
                        trip.Status    = "Confirmed";
                        trip.Driver_ID = driverId.Value;
                        trip.AcceptedAt = DateTime.UtcNow;
                        if (driverLat.HasValue && driverLng.HasValue)
                        {
                            trip.DriverCurrentLat = driverLat.Value;
                            trip.DriverCurrentLng = driverLng.Value;
                        }
                        await _context.SaveChangesAsync();
                        await tx.CommitAsync();

                        await _hubContext.Clients.Group("AllDrivers").SendAsync("TripRequestTaken", new
                        {
                            tripId = trip.Trip_ID,
                            acceptedByDriverId = driverId.Value
                        });

                        await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripAccepted", new
                        {
                            tripId = trip.Trip_ID,
                            status = trip.Status,
                            otp = otp,
                            driver = new
                            {
                                driverId       = driver.DriverId,
                                name           = driver.Name,
                                email          = driver.Email,
                                vehicleNumber  = driver.CarModel,
                                licensePlate   = driver.VehicleNo ?? driver.LicenseNo,
                                vehicleColor   = driver.VehicleColor,
                                profilePicture = driver.ProfilePicture,
                                rating         = driver.AverageRating,
                                lat            = driverLat,
                                lng            = driverLng
                            }
                        });
                    }

                    // Remove from passenger booking maps immediately
                    await HideDriverFromBookingMapAsync(driverId.Value);

                    return Json(new { success = true, message = "Ride accepted successfully!" });
                }
                catch
                {
                    await tx.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // 2b. Start Ride
        [HttpPost]
        public async Task<IActionResult> StartRide(int id, string otp)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                var trip = _context.Trips.Find(id);
                if (trip == null) return Json(new { success = false, message = "Ride not found" });

                if (trip.Driver_ID != driverId.Value)
                    return Json(new { success = false, message = "You are not assigned to this ride" });

                if (string.IsNullOrEmpty(trip.OtpHash))
                    return Json(new { success = false, message = "OTP not generated for this ride" });

                if (!OtpService.Verify(trip, otp))
                    return Json(new { success = false, message = "Invalid or expired OTP. Please check and try again." });

                OtpService.Invalidate(trip);

                trip.Status = "Started";
                trip.ArrivedAt = DateTime.UtcNow;
                trip.StartedAt = DateTime.UtcNow;
                
                // Mark the waypoint as reached
                var waypoint = _context.DriverWaypoints.FirstOrDefault(w => w.TripId == trip.Trip_ID);
                if (waypoint != null)
                {
                    waypoint.IsReached = true;
                    waypoint.ReachedAt = DateTime.UtcNow;
                }
                
                _context.SaveChanges();

                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripStatusUpdate",
                    new { tripId = trip.Trip_ID, status = "Started", timestamp = DateTime.Now });

                if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
                {
                    var group = _context.SharedRideGroups.FirstOrDefault(g => g.GroupKey == trip.SharedRideGroupId);
                    if (group != null && _sharedMatching != null)
                    {
                        await _sharedMatching.RecalculateStopSequenceAsync(group.Id, trip.DriverCurrentLat, trip.DriverCurrentLng);
                        
                        var plan = await _sharedMatching.GetNavigationPlanAsync(trip.Trip_ID);
                        if (plan != null)
                        {
                            var activeTrips = _context.Trips
                                .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId && t.Status != "Cancelled" && t.Status != "Completed")
                                .ToList();
                            var uids = activeTrips.Select(t => t.User_ID).ToList();
                            
                            Console.WriteLine($"[DIAG-2e] StartRide SendAsync DriverNavigationUpdated driverId={driverId.Value} plan.Stops={plan.Stops.Count}");
                            await _hubContext.Clients.Group($"Driver_{driverId.Value}").SendAsync("DriverNavigationUpdated", plan);
                            foreach (var uid in uids)
                            {
                                Console.WriteLine($"[DIAG-2d] StartRide SendAsync RouteUpdated to Passenger_{uid} plan.Stops={plan.Stops.Count}");
                                await _hubContext.Clients.Group($"Passenger_{uid}").SendAsync("RouteUpdated", plan);
                            }

                            // ── Nearest-drop-first logic ──────────────────────────────────────
                            // After P2's OTP is verified, tell driver which drop-off is nearest.
                            // This is purely informational — animation already follows StopSequence.
                            var startedTrips = activeTrips.Where(t => t.Status == "Started").ToList();
                            if (startedTrips.Count >= 2)
                            {
                                double dLat = trip.DriverCurrentLat != 0 ? trip.DriverCurrentLat : trip.PickupLat;
                                double dLng = trip.DriverCurrentLng != 0 ? trip.DriverCurrentLng : trip.PickupLng;

                                var nearestDrop = startedTrips
                                    .Select(t => new {
                                        trip = t,
                                        dist = Math.Sqrt(Math.Pow(t.DropLat - dLat, 2) + Math.Pow(t.DropLng - dLng, 2))
                                    })
                                    .OrderBy(x => x.dist)
                                    .First();

                                var p2VerifiedPayload = new
                                {
                                    groupKey       = trip.SharedRideGroupId,
                                    verifiedTripId = trip.Trip_ID,
                                    nearestDropTripId   = nearestDrop.trip.Trip_ID,
                                    nearestDropLat      = nearestDrop.trip.DropLat,
                                    nearestDropLng      = nearestDrop.trip.DropLng,
                                    nearestDropLabel    = nearestDrop.trip.Destination ?? "",
                                    navigation     = plan
                                };

                                await _hubContext.Clients.Group($"Driver_{driverId.Value}")
                                    .SendAsync("SharedRideP2Verified", p2VerifiedPayload);

                                // Notify all passengers of the updated navigation
                                foreach (var uid in uids)
                                {
                                    await _hubContext.Clients.Group($"Passenger_{uid}")
                                        .SendAsync("SharedRideP2Verified", p2VerifiedPayload);
                                }
                            }
                        }
                    }
                }

                return Json(new { success = true, message = "Ride started successfully!" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // 3. Complete Ride — marks the specific trip complete, creates pending Payment row,
        //    generates a signed payment URL and returns it to the driver.
        //    For shared rides: completes only THIS passenger's leg, recalculates stops,
        //    and marks the group completed only when all legs are done.
        [HttpPost]
        public async Task<IActionResult> CompleteRide(int id)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                var driver = _context.Drivers.Find(driverId.Value);

                var trip = _context.Trips.Find(id);
                if (trip == null)
                    return StatusCode(400, Json(new { success = false, message = "Ride not found" }));

                if (trip.Driver_ID != driverId.Value)
                    return StatusCode(403, Json(new { success = false, message = "This ride is not assigned to you" }));

                if (trip.Status == "Completed" || trip.Status == "Cancelled")
                    return Json(new { success = false, message = "This ride has already been completed." });

                // Complete only THIS trip
                trip.Status = "Completed";
                trip.CompletedAt = DateTime.UtcNow;

                // Create a Pending Payment row (skip if one already exists)
                bool paymentExists = _context.Payments.Any(p => p.Trip_ID == trip.Trip_ID);
                if (!paymentExists)
                {
                    decimal currentFare = trip.SharedFare
                        ?? (decimal.TryParse(trip.TotalFare, out decimal f) ? f : 0m);
                    decimal originalFare = trip.SoloFare
                        ?? (decimal.TryParse(trip.OriginalFare, out decimal of2) ? of2 : currentFare);

                    var slot = _context.SharedRidePassengers
                        .FirstOrDefault(p => p.TripId == trip.Trip_ID && p.SlotStatus != "Cancelled");
                    if (slot is not null)
                    {
                        originalFare = slot.OriginalFare;
                        currentFare = slot.CurrentFare;
                    }

                    if (currentFare <= 0) currentFare = originalFare;
                    decimal savings = Math.Max(0m, originalFare - currentFare);
                    decimal savingsPct = originalFare > 0
                        ? Math.Round(savings / originalFare * 100m, 2) : 0m;

                    string reason = savings > 0 ? "SharedRideDiscount" : "NoShare";

                    _context.Payments.Add(new Payment
                    {
                        Trip_ID                 = trip.Trip_ID,
                        Status                  = "Pending",
                        AmountCharged           = currentFare,
                        OriginalFare            = originalFare,
                        CurrentFare             = currentFare,
                        DiscountAmount          = savings,
                        Savings                 = savings,
                        SavingsPercentage       = savingsPct,
                        PaymentAdjustmentReason = reason,
                        PaymentMethod           = "UPI",
                        CreatedAt               = DateTime.UtcNow
                    });
                }

                _context.SaveChanges();

                // Build the base URL from the current request
                var httpCtx = _httpContextAccessor.HttpContext ?? HttpContext;
                var scheme  = httpCtx.Request.Scheme;
                var host    = httpCtx.Request.Host.Value;

                decimal tripFare = trip.SharedFare
                    ?? (decimal.TryParse(trip.TotalFare, out decimal ff) ? ff : 0m);
                var payRow = _context.Payments.FirstOrDefault(p => p.Trip_ID == trip.Trip_ID);
                if (payRow is not null) tripFare = payRow.AmountCharged;

                string token      = _paymentTokenService.GenerateToken(trip.Trip_ID, tripFare);
                string paymentUrl = $"{scheme}://{host}/Payment/Pay/{token}";

                var driverUpi  = driver?.UpiId?.Trim() ?? "";
                var driverName = driver?.Name ?? "Driver";
                var upiPayUrl  = !string.IsNullOrWhiteSpace(driverUpi)
                    ? $"upi://pay?pa={Uri.EscapeDataString(driverUpi)}&pn={Uri.EscapeDataString(driverName)}&am={tripFare:F2}&cu=INR&tn=SmartRide+Trip+{trip.Trip_ID}"
                    : "";

                // Notify this passenger
                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("PaymentRequested", new
                {
                    tripId       = trip.Trip_ID,
                    amount       = tripFare,
                    originalFare = payRow?.OriginalFare ?? tripFare,
                    savings      = payRow?.Savings ?? 0m,
                    driverName   = driverName,
                    driverUpiId  = driverUpi,
                    qrCodePath   = driver?.QrCodePath ?? "",
                    paymentUrl   = paymentUrl,
                    upiPayUrl    = upiPayUrl,
                    paymentToken = token
                });

                // Shared ride: recalculate stops and check if group is fully done
                bool groupFullyDone = false;
                if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
                {
                    var grp = _context.SharedRideGroups
                        .FirstOrDefault(g => g.GroupKey == trip.SharedRideGroupId);

                    // Check remaining active trips in this group
                    var remainingTrips = _context.Trips
                        .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId
                                 && t.Trip_ID != trip.Trip_ID
                                 && t.Status != "Cancelled" && t.Status != "Completed")
                        .ToList();

                    if (!remainingTrips.Any())
                    {
                        // All trips in the group are done
                        groupFullyDone = true;
                        if (grp is not null && grp.GroupStatus != "Completed")
                        {
                            grp.GroupStatus = "Completed";
                            grp.CompletedAt = DateTime.UtcNow;
                            _context.SaveChanges();
                        }

                        var allGroupTrips = _context.Trips
                            .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId && t.Status == "Completed")
                            .ToList();

                        await _sharedRealtime.PublishRideCompletedAsync(new
                        {
                            groupKey = trip.SharedRideGroupId,
                            tripIds = allGroupTrips.Select(x => x.Trip_ID).ToList()
                        }, allGroupTrips.Select(x => x.User_ID), driverId.Value);
                    }
                    else if (grp is not null && _sharedMatching != null)
                    {
                        // Recalculate stop sequence (drop stop removed)
                        await _sharedMatching.RecalculateStopSequenceAsync(grp.Id, trip.DriverCurrentLat, trip.DriverCurrentLng);

                        var plan = await _sharedMatching.GetNavigationPlanAsync(remainingTrips.First().Trip_ID);
                        if (plan != null)
                        {
                            // Notify driver with updated navigation
                            Console.WriteLine($"[DIAG-2f] DropPassenger SendAsync DriverNavigationUpdated driverId={driverId.Value} plan.Stops={plan.Stops.Count}");
                            await _hubContext.Clients.Group($"Driver_{driverId.Value}").SendAsync("DriverNavigationUpdated", plan);

                            // Notify remaining passengers with updated route
                            foreach (var rt in remainingTrips)
                            {
                                await _hubContext.Clients.Group($"Passenger_{rt.User_ID}").SendAsync("RouteUpdated", plan);
                            }
                        }

                        // Broadcast per-passenger drop event to co-passengers and driver
                        // so both front-ends can update their timeline and #arPassList
                        var droppedPayload = new
                        {
                            droppedTripId  = trip.Trip_ID,
                            droppedUserId  = trip.User_ID,
                            groupKey       = trip.SharedRideGroupId,
                            remainingCount = remainingTrips.Count,
                            navigation     = plan
                        };
                        foreach (var rt in remainingTrips)
                        {
                            await _hubContext.Clients.Group($"Passenger_{rt.User_ID}")
                                .SendAsync("SharedRidePassengerDropped", droppedPayload);
                        }
                        await _hubContext.Clients.Group($"Driver_{driverId.Value}")
                            .SendAsync("SharedRidePassengerDropped", droppedPayload);
                    }
                }

                // If driver has no remaining active rides, notify booking maps (client re-announces GPS if still online)
                bool stillBusy = _context.Trips.Any(t =>
                    t.Driver_ID == driverId.Value &&
                    (t.Status == "Confirmed" || t.Status == "Started"));
                if (!stillBusy)
                    await NotifyDriverRideCompletedAsync(driverId.Value);

                return Json(new
                {
                    success        = true,
                    message        = "Ride completed. Payment request sent to passenger.",
                    paymentUrl     = paymentUrl,
                    paymentToken   = token,
                    amount         = tripFare,
                    driverUpiId    = driver?.UpiId?.Trim() ?? "",
                    driverName     = driver?.Name ?? "Driver",
                    tripId         = trip.Trip_ID,
                    groupFullyDone = groupFullyDone,
                    canGoOnline    = !stillBusy && (driver?.IsAvailable ?? false)
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // 4. Reject/Cancel Accepted Ride
        [HttpPost]
        public async Task<IActionResult> RejectRide(int id)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                var trip = _context.Trips.Find(id);
                if (trip == null) return Json(new { success = false, message = "Ride not found" });

                if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
                {
                    var groupTrips = _context.Trips
                        .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId && t.Driver_ID == driverId.Value)
                        .ToList();

                    foreach (var t in groupTrips) { t.Status = "Cancelled"; t.Driver_ID = driverId.Value; }
                    _context.SaveChanges();

                    foreach (var t in groupTrips)
                        await _hubContext.Clients.Group($"Passenger_{t.User_ID}").SendAsync("TripStatusUpdate",
                            new { tripId = t.Trip_ID, status = "Cancelled", timestamp = DateTime.Now });
                }
                else
                {
                    trip.Status = "Cancelled";
                    _context.SaveChanges();
                    await _hubContext.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripStatusUpdate",
                        new { tripId = trip.Trip_ID, status = "Cancelled", timestamp = DateTime.Now });
                }

                bool stillBusy = _context.Trips.Any(t =>
                    t.Driver_ID == driverId.Value &&
                    (t.Status == "Confirmed" || t.Status == "Started"));
                if (!stillBusy)
                    await NotifyDriverRideCompletedAsync(driverId.Value);

                return Json(new { success = true, message = "Ride cancelled.", canGoOnline = !stillBusy });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // 5. Edit Profile (GET)
        [HttpGet]
        public IActionResult EditProfile()
        {
            var email = HttpContext.Session.GetString("Drv_UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.FirstOrDefault(d => d.Email == email);
            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
            ViewBag.DriverCategory = driver != null ? _vehicleCatalog.ResolveDriverCabTypeName(driver) : null;
            if (driver != null)
            {
                ViewBag.ActiveRideCount = _context.Trips.Count(t =>
                    t.Driver_ID == driver.DriverId && (t.Status == "Confirmed" || t.Status == "Started"));
            }
            else
            {
                ViewBag.ActiveRideCount = 0;
            }
            return View(driver);
        }

        // 6. Edit Profile (POST) — saves basic fields + UPI ID + regenerates QR
        [HttpPost]
        public async Task<IActionResult> EditProfile(DriverViewModel updatedDriver, IFormFile? ProfileImage)
        {
            // Prevent horizontal privilege escalation: always use session ID, ignore form-supplied ID
            var sessionDriverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (sessionDriverId == null) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.Find(sessionDriverId.Value);
            if (driver == null) return View(updatedDriver);

            driver.Name = updatedDriver.Name;
            driver.LicenseNo = updatedDriver.LicenseNo;
            driver.Experience = updatedDriver.Experience;
            driver.VehicleNo = updatedDriver.VehicleNo;
            driver.VehicleColor = updatedDriver.VehicleColor;

            if (updatedDriver.VehicleModelId.HasValue && updatedDriver.VehicleModelId.Value > 0)
            {
                try
                {
                    _vehicleCatalog.ApplyModelToDriver(driver, updatedDriver.VehicleModelId.Value);
                }
                catch (InvalidOperationException ex)
                {
                    ViewBag.Error = ex.Message;
                    ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
                    ViewBag.DriverCategory = _vehicleCatalog.ResolveDriverCabTypeName(driver);
                    return View(driver);
                }
            }
            else if (updatedDriver.CabTypeId.HasValue && updatedDriver.CabTypeId.Value > 0
                     && !string.IsNullOrWhiteSpace(updatedDriver.CarModel))
            {
                var cab = _context.CabTypes.FirstOrDefault(c => c.Id == updatedDriver.CabTypeId.Value && c.Status == "Active");
                if (cab == null)
                {
                    ViewBag.Error = "Please select a valid cab type.";
                    ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
                    ViewBag.DriverCategory = _vehicleCatalog.ResolveDriverCabTypeName(driver);
                    return View(driver);
                }
                var name = updatedDriver.CarModel.Trim();
                driver.VehicleModelId = null;
                driver.CarModel = name;
                driver.VehicleModel = name;
                driver.CabTypeId = cab.Id;
            }

            if (ProfileImage != null && ProfileImage.Length > 0)
            {
                // Whitelist allowed image types
                var allowedTypes = new[] { "image/jpeg", "image/jpg", "image/png", "image/webp" };
                var allowedExts  = new[] { ".jpg", ".jpeg", ".png", ".webp" };
                string ext = Path.GetExtension(ProfileImage.FileName).ToLowerInvariant();

                if (!allowedTypes.Contains(ProfileImage.ContentType.ToLowerInvariant()) ||
                    !allowedExts.Contains(ext))
                {
                    ViewBag.Error = "Only JPG, PNG, and WebP images are allowed.";
                    return View(driver);
                }

                if (ProfileImage.Length > 5 * 1024 * 1024)
                {
                    ViewBag.Error = "Profile image must be under 5 MB.";
                    return View(driver);
                }

                string folder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot/images/profiles");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
                string fileName = driver.DriverId + "_drv_" + Guid.NewGuid().ToString("N")[..8] + ext;
                string filePath = Path.Combine(folder, fileName);
                await using (var stream = new FileStream(filePath, FileMode.Create))
                    await ProfileImage.CopyToAsync(stream);
                driver.ProfilePicture = fileName;
            }

            // UPI — regenerate QR whenever UPI ID changes
            bool upiChanged = !string.IsNullOrWhiteSpace(updatedDriver.UpiId) &&
                              updatedDriver.UpiId != driver.UpiId;

            driver.UpiId = updatedDriver.UpiId?.Trim();

            if (!string.IsNullOrWhiteSpace(driver.UpiId) &&
                (upiChanged || string.IsNullOrEmpty(driver.QrCodePath)))
            {
                try
                {
                    driver.QrCodePath = await _qrService.GenerateUpiQrAsync(
                        driver.DriverId, driver.UpiId!, driver.Name ?? "Driver");
                }
                catch
                {
                    // QR generation is non-critical — keep old path
                }
            }

            _context.SaveChanges();
            HttpContext.Session.SetString("Drv_DriverName", driver.Name ?? string.Empty);
            ViewBag.Success = "Profile updated successfully.";
            return View(driver);
        }

        // 7. Ride History
        public IActionResult RideHistory()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.Find(driverId);
            ViewBag.DriverName = driver?.Name ?? "Driver";
            ViewBag.DriverProfilePic = driver?.ProfilePicture;

            var history = _context.Trips
                .Where(t => t.Driver_ID == driverId.Value)
                .OrderByDescending(t => t.BookingDate)
                .ToList();

            double totalEarned = history
                .Where(t => t.Status == "Completed")
                .Sum(t => { double.TryParse(t.TotalFare, out double f); return f; });

            ViewBag.TotalEarned = totalEarned.ToString("0.00");
            ViewBag.CompletedCount = history.Count(t => t.Status == "Completed");
            // Fix: was incorrectly counting Pending trips — should be Cancelled
            ViewBag.CancelledCount = history.Count(t => t.Status == "Cancelled");
            ViewBag.ActiveRideCount = _context.Trips.Count(t =>
                t.Driver_ID == driverId.Value && (t.Status == "Confirmed" || t.Status == "Started"));

            return View(history);
        }

        // 8. Earnings chart data
        [HttpGet]
        public IActionResult GetEarningsStats()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false });

            var dates = new List<string>();
            var earnings = new List<double>();

            for (int i = 6; i >= 0; i--)
            {
                var date = DateTime.Today.AddDays(-i);
                dates.Add(date.ToString("MMM dd"));
                var dayEarnings = _context.Trips
                    .Where(t => t.Driver_ID == driverId.Value && t.Status == "Completed" && t.BookingDate.Date == date)
                    .ToList()
                    .Sum(t => { double.TryParse(t.TotalFare, out double f); return f; });
                earnings.Add(dayEarnings);
            }

            return Json(new { dates, earnings });
        }

        // 9. Get driver QR info — requires an active passenger session to prevent anonymous UPI scraping
        [HttpGet]
        public IActionResult GetDriverQr(int driverId)
        {
            // Must be a logged-in passenger or driver to view QR info
            var passUserId = HttpContext.Session.GetInt32("Pass_UserId");
            var drvId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (passUserId == null && drvId == null)
                return Unauthorized(new { message = "Login required." });

            var driver = _context.Drivers.Find(driverId);
            if (driver == null) return NotFound();
            return Json(new
            {
                upiId = driver.UpiId ?? "",
                qrCodePath = driver.QrCodePath ?? "",
                driverName = driver.Name ?? "Driver"
            });
        }

        // ── Commission payment system ─────────────────────────────────────────

        /// <summary>
        /// POST /Driver/RecordPayment
        /// Called by the driver after every completed trip to record how the
        /// passenger paid.  Creates a DriverCommission row and completes the trip.
        ///
        /// paymentMethod: "Cash" | "DriverUPI" | "CompanyQR"
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> RecordPayment(int tripId, string paymentMethod)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null)
                return Json(new { success = false, message = "Please Login" });

            var allowed = new[] { "Cash", "DriverUPI", "CompanyQR" };
            if (!allowed.Contains(paymentMethod))
                return Json(new { success = false, message = "Invalid payment method." });

            try
            {
                var trip = _context.Trips.Find(tripId);
                if (trip == null)
                    return Json(new { success = false, message = "Trip not found." });

                // Allow if directly assigned OR if the trip belongs to a shared group
                // where this driver has an active/completed trip (covers background-matched P2).
                if (trip.Driver_ID != driverId.Value && trip.Driver_ID != null)
                {
                    return Json(new { success = false, message = "Trip not assigned to you." });
                }
                if (trip.Driver_ID == null)
                {
                    // Background-matched trip: verify via shared group ownership
                    bool inGroup = !string.IsNullOrEmpty(trip.SharedRideGroupId) &&
                        _context.Trips.Any(t =>
                            t.SharedRideGroupId == trip.SharedRideGroupId &&
                            t.Driver_ID == driverId.Value);
                    if (!inGroup)
                        return Json(new { success = false, message = "Trip not assigned to you." });
                    // Patch missing Driver_ID now so commission + status save correctly
                    trip.Driver_ID = driverId.Value;
                }

                // Idempotency: skip if commission already recorded for this trip
                bool alreadyRecorded = _context.DriverCommissions.Any(c => c.TripId == tripId);
                if (!alreadyRecorded)
                {
                    decimal fare = decimal.TryParse(trip.TotalFare, out decimal f) ? f : 0m;
                    decimal commission = Math.Round(fare * 0.25m, 2);
                    decimal payout     = fare - commission;

                    string status = paymentMethod == "CompanyQR" ? "PendingPayout" : "Due";

                    _context.DriverCommissions.Add(new DriverCommission
                    {
                        DriverId         = driverId.Value,
                        TripId           = tripId,
                        FareAmount       = fare,
                        PaymentMethod    = paymentMethod,
                        CommissionAmount = commission,
                        DriverPayout     = payout,
                        Status           = status,
                        CreatedAt        = DateTime.UtcNow
                    });
                    _context.SaveChanges();
                }

                // Notify passenger — use await, not .Wait() to avoid deadlock
                await _hubContext.Clients.Group($"Passenger_{trip.User_ID}")
                    .SendAsync("TripStatusUpdate", new { tripId, status = "Completed", timestamp = DateTime.Now });

                // Mark trip status so it no longer appears in Active Rides
                trip.Status = "Completed";
                trip.Phase = TripPhase.TripCompleted;
                trip.CompletedAt ??= DateTime.UtcNow;

                // Ensure a Payment row exists and is marked Paid so the
                // passenger thank-you / rating page can load correctly.
                var paymentRow = _context.Payments.FirstOrDefault(p => p.Trip_ID == tripId);
                if (paymentRow == null)
                {
                    decimal fare = decimal.TryParse(trip.TotalFare, out decimal pf) ? pf : 0m;
                    paymentRow = new Payment
                    {
                        Trip_ID       = tripId,
                        AmountCharged = fare,
                        OriginalFare  = fare,
                        DiscountAmount = 0m,
                        PaymentMethod = paymentMethod,
                        Status        = "Paid",
                        PaidAt        = DateTime.UtcNow,
                        CreatedAt     = DateTime.UtcNow
                    };
                    _context.Payments.Add(paymentRow);
                }
                else if (paymentRow.Status != "Paid")
                {
                    paymentRow.Status        = "Paid";
                    paymentRow.PaymentMethod = paymentMethod;
                    paymentRow.PaidAt        = DateTime.UtcNow;
                }

                _context.SaveChanges();

                bool stillBusy = _context.Trips.Any(t =>
                    t.Driver_ID == driverId.Value &&
                    (t.Status == "Confirmed" || t.Status == "Started"));
                if (!stillBusy)
                    await NotifyDriverRideCompletedAsync(driverId.Value);

                return Json(new { success = true, canGoOnline = !stillBusy });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// GET /Driver/Earnings
        /// Shows the driver's commission ledger:
        ///   - Total due to company (Cash/DriverUPI commission)
        ///   - Total pending payout from company (CompanyQR rides)
        ///   - Per-trip breakdown
        /// </summary>
        [HttpGet]
        public IActionResult Earnings()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.Find(driverId);
            ViewBag.DriverName = driver?.Name ?? "Driver";
            ViewBag.DriverProfilePic = driver?.ProfilePicture;
            ViewBag.DriverUpiId = driver?.UpiId ?? "";
            ViewBag.DriverQrPath = driver?.QrCodePath ?? "";

            var rows = _context.DriverCommissions
                .Where(c => c.DriverId == driverId.Value)
                .OrderByDescending(c => c.CreatedAt)
                .ToList();

            decimal totalDue = rows
                .Where(c => c.Status == "Due")
                .Sum(c => c.CommissionAmount);

            decimal totalPendingPayout = rows
                .Where(c => c.Status == "PendingPayout")
                .Sum(c => c.DriverPayout);

            decimal totalSettled = rows
                .Where(c => c.Status == "Settled")
                .Sum(c => c.CommissionAmount);

            ViewBag.TotalDue           = totalDue;
            ViewBag.TotalPendingPayout = totalPendingPayout;
            ViewBag.TotalSettled       = totalSettled;
            ViewBag.IsBlocked          = totalDue >= 1000m;
            ViewBag.ActiveRideCount    = _context.Trips.Count(t =>
                t.Driver_ID == driverId.Value && (t.Status == "Confirmed" || t.Status == "Started"));

            return View(rows);
        }

        /// <summary>
        /// POST /Driver/MarkDueSettled
        /// Called after driver confirms they have paid all outstanding commission to the company.
        /// Marks every "Due" commission row for this driver as "Settled".
        /// </summary>
        [HttpPost]
        public IActionResult MarkDueSettled()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null)
                return Json(new { success = false, message = "Please Login" });

            try
            {
                var dueRows = _context.DriverCommissions
                    .Where(c => c.DriverId == driverId.Value && c.Status == "Due")
                    .ToList();

                foreach (var row in dueRows)
                {
                    row.Status    = "Settled";
                    row.SettledAt = DateTime.UtcNow;
                }

                _context.SaveChanges();
                return Json(new { success = true, settledCount = dueRows.Count });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
        [HttpGet]
        public IActionResult CommissionSummary()
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false });

            var due = _context.DriverCommissions
                .Where(c => c.DriverId == driverId.Value && c.Status == "Due")
                .Sum(c => (decimal?)c.CommissionAmount) ?? 0m;

            return Json(new { success = true, due, blocked = due >= 1000m });
        }

        /// <summary>
        /// Ordered multi-stop navigation for an active shared ride (anonymous stops).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> SharedNavigation(int tripId)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            var trip = await _context.Trips.FindAsync(tripId);
            if (trip == null || trip.Driver_ID != driverId.Value)
                return Json(new { success = false, message = "Ride not found" });

            var plan = await _sharedMatching.GetNavigationPlanAsync(tripId);
            if (plan == null)
            {
                // Solo fallback
                return Json(new
                {
                    success = true,
                    passengerCount = 1,
                    stops = new[]
                    {
                        new { stopType = "Pickup", order = 1, lat = trip.PickupLat, lng = trip.PickupLng, label = "Pickup A" },
                        new { stopType = "Drop", order = 2, lat = trip.DropLat, lng = trip.DropLng, label = "Drop A" }
                    }
                });
            }

            return Json(new { success = true, navigation = plan });
        }

        [HttpPost]
        public async Task<IActionResult> AcceptSharedReservation(int reservationId)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            var success = await _reservationService.DriverAcceptReservationAsync(reservationId, driverId.Value);
            return Json(new { success });
        }

        [HttpPost]
        public async Task<IActionResult> DeclineSharedReservation(int reservationId)
        {
            var driverId = HttpContext.Session.GetInt32("Drv_DriverId");
            if (driverId == null) return Json(new { success = false, message = "Please Login" });

            var success = await _reservationService.DriverDeclineReservationAsync(reservationId, driverId.Value);
            return Json(new { success });
        }

        private void CalculateSharedFaresWithOverlap(List<TripModel> groupTrips, CabType cabData)
        {
            if (groupTrips == null || groupTrips.Count == 0 || cabData == null)
                return;

            double baseFare = Convert.ToDouble(cabData.BaseFare);
            double perKm = Convert.ToDouble(cabData.PerKmFare);

            // Single passenger - charge full private fare
            if (groupTrips.Count == 1)
            {
                double dist = 0;
                double.TryParse(groupTrips[0].Distance, out dist);
                groupTrips[0].TotalFare = (baseFare + (dist * perKm)).ToString("0.00");
                return;
            }

            // Calculate fares pairwise and accumulate
            for (int i = 0; i < groupTrips.Count; i++)
            {
                var tripA = groupTrips[i];
                double totalFareA = 0;

                // Calculate fare against each other passenger in the group
                for (int j = 0; j < groupTrips.Count; j++)
                {
                    if (i == j) continue;

                    var tripB = groupTrips[j];

                    try
                    {
                        var input = new DynamicFareInput
                        {
                            TripIdA = tripA.Trip_ID,
                            APickLat = tripA.PickupLat,
                            APickLng = tripA.PickupLng,
                            ADropLat = tripA.DropLat,
                            ADropLng = tripA.DropLng,
                            TripIdB = tripB.Trip_ID,
                            BPickLat = tripB.PickupLat,
                            BPickLng = tripB.PickupLng,
                            BDropLat = tripB.DropLat,
                            BDropLng = tripB.DropLng,
                            BaseFare = cabData.BaseFare,
                            PerKmFare = cabData.PerKmFare
                        };

                        var result = _fareEngine.Calculate(input);
                        totalFareA += Convert.ToDouble(result.PassengerA.CurrentFare);
                    }
                    catch
                    {
                        // Fallback to private fare if calculation fails
                        double dist = 0;
                        double.TryParse(tripA.Distance, out dist);
                        totalFareA = baseFare + (dist * perKm);
                        break;
                    }
                }

                // Average the fare across all pairings (or use private fare if no valid calculation)
                if (totalFareA > 0 && groupTrips.Count > 1)
                {
                    totalFareA = totalFareA / (groupTrips.Count - 1);
                }
                else
                {
                    // Fallback to private fare
                    double dist = 0;
                    double.TryParse(tripA.Distance, out dist);
                    totalFareA = baseFare + (dist * perKm);
                }

                tripA.TotalFare = Math.Round(totalFareA, 2).ToString("0.00");
            }
        }
    }
}

public class OnlineStatusDto
{
    public bool IsOnline { get; set; }
}
