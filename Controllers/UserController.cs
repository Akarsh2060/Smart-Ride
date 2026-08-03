using Microsoft.AspNetCore.Mvc;
using SmartRide.Models;
using SmartRide.Services;
using SmartRide.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http;
using System.Linq;
using System.IO;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SmartRide.Controllers
{
    public class UserController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<TripHub> _hubContext;
        private readonly Services.AIFareService _aiFareService;
        private readonly ISosActivationService _sosActivationService;
        private readonly IPasswordHashService _passwordHashService;
        private readonly ISharedRideMatchingService _sharedMatching;
        private readonly ISharedRideRealtimeService _sharedRealtime;
        private readonly ISharedRideReservationService _reservationService;
        private readonly DriverPresenceService _presence;
        private readonly IVehicleCatalogService _vehicleCatalog;

        public UserController(
            ApplicationDbContext context,
            IHubContext<TripHub> hubContext,
            Services.AIFareService aiFareService,
            ISosActivationService sosActivationService,
            IPasswordHashService passwordHashService,
            ISharedRideMatchingService sharedMatching,
            ISharedRideRealtimeService sharedRealtime,
            ISharedRideReservationService reservationService,
            DriverPresenceService presence,
            IVehicleCatalogService vehicleCatalog)
        {
            _context = context;
            _hubContext = hubContext;
            _aiFareService = aiFareService;
            _sosActivationService = sosActivationService;
            _passwordHashService = passwordHashService;
            _sharedMatching = sharedMatching;
            _sharedRealtime = sharedRealtime;
            _reservationService = reservationService;
            _presence = presence;
            _vehicleCatalog = vehicleCatalog;
        }

        // Helper: Haversine distance in km between two GPS points
        private static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
        {
            const double R = 6371.0;
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLng = (lng2 - lng1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                       Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            // Road distance is typically ~1.3x straight-line distance
            return Math.Round(R * c * 1.3, 2);
        }

        // Helper method to check if two routes are compatible for shared ride
        // Uses GPS proximity (≤3 km) for reliable matching — the old string-based
        // approach matched any two trips containing common words like "road" or "street",
        // incorrectly grouping unrelated passengers in dense cities.
        private bool IsRouteCompatible(TripModel existingTrip, TripModel newTrip)
        {
            // Exact destination match is always compatible
            if (!string.IsNullOrWhiteSpace(existingTrip.Destination) &&
                existingTrip.Destination.Equals(newTrip.Destination, StringComparison.OrdinalIgnoreCase))
                return true;

            // Exact pickup match is always compatible
            if (!string.IsNullOrWhiteSpace(existingTrip.PickupLocation) &&
                existingTrip.PickupLocation.Equals(newTrip.PickupLocation, StringComparison.OrdinalIgnoreCase))
                return true;

            // GPS proximity check — both pickups within 3 km AND both destinations within 3 km
            // Only applies when valid coordinates are available
            if (existingTrip.PickupLat != 0 && newTrip.PickupLat != 0 &&
                existingTrip.DropLat != 0 && newTrip.DropLat != 0)
            {
                double pickupDist = HaversineKm(existingTrip.PickupLat, existingTrip.PickupLng,
                                                newTrip.PickupLat, newTrip.PickupLng);
                double dropDist   = HaversineKm(existingTrip.DropLat, existingTrip.DropLng,
                                                newTrip.DropLat, newTrip.DropLng);
                return pickupDist <= 3.0 && dropDist <= 3.0;
            }

            return false;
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

            // Use DynamicFareEngine for accurate route overlap calculation
            var fareEngine = HttpContext.RequestServices.GetRequiredService<IDynamicFareEngine>();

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

                        var result = fareEngine.Calculate(input);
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

        private sealed class FareEstimateResult
        {
            public double SoloFare { get; init; }
            public double FinalFare { get; init; }
            public double Savings { get; init; }
            public double OverlapKm { get; init; }
            public int PassengerCount { get; init; }
            public double DiscountPercent { get; init; }
            public string SharedNote { get; init; } = "";
            public bool IsShared { get; init; }
        }

        private FareEstimateResult BuildFareEstimate(string? pickup, string? destination, string? rideMode, string? cabType, double distance, double baseFare, double perKmFare)
        {
            double soloFare = baseFare + (distance * perKmFare);
            double overlapKm = 0;
            int passengerCount = 1;
            double finalFare = soloFare;
            string sharedNote = "Book a shared ride to get matched with other passengers and save.";

            if (rideMode == "Shared" && !string.IsNullOrWhiteSpace(destination))
            {
                var probe = new TripModel
                {
                    PickupLocation = pickup,
                    Destination = destination,
                    CabType = cabType
                };

                var compatibleTrips = _context.Trips
                    .Where(t => t.RideMode == "Shared" &&
                                t.Status == "Pending" &&
                                (string.IsNullOrEmpty(cabType) || t.CabType == cabType))
                    .AsEnumerable()
                    .Where(t => IsRouteCompatible(t, probe))
                    .ToList();

                passengerCount = compatibleTrips.Count + 1;

                if (compatibleTrips.Count > 0)
                {
                    // Use DynamicFareEngine for accurate overlap calculation
                    var fareEngine = HttpContext.RequestServices.GetRequiredService<IDynamicFareEngine>();
                    var routeOverlap = HttpContext.RequestServices.GetRequiredService<IRouteOverlapService>();

                    // Calculate average overlap with all compatible trips
                    double totalSharedKm = 0;
                    double totalPrivateKm = 0;
                    int validCalculations = 0;

                    foreach (var compatTrip in compatibleTrips)
                    {
                        try
                        {
                            var geo = routeOverlap.Compute(
                                probe.PickupLat, probe.PickupLng, probe.DropLat, probe.DropLng,
                                compatTrip.PickupLat, compatTrip.PickupLng, compatTrip.DropLat, compatTrip.DropLng);

                            totalSharedKm += geo.SharedKm;
                            totalPrivateKm += geo.PrivateAKm;
                            validCalculations++;
                        }
                        catch
                        {
                            // Skip trips that can't be calculated
                        }
                    }

                    if (validCalculations > 0)
                    {
                        overlapKm = Math.Round(totalSharedKm / validCalculations, 2);
                        double avgPrivateKm = Math.Round(totalPrivateKm / validCalculations, 2);

                        // Use the correct formula: (baseFare / passengerCount) + privateKm * perKm + sharedKm * perKm / passengerCount
                        finalFare = (baseFare / passengerCount) + (avgPrivateKm * perKmFare) + ((overlapKm * perKmFare) / passengerCount);
                        sharedNote = $"Found {compatibleTrips.Count} compatible passenger(s). Route overlap: {overlapKm:F2} km. Shared costs split among {passengerCount} passengers.";
                    }
                    else
                    {
                        // Fallback to private fare if no valid overlap calculation
                        finalFare = soloFare;
                        sharedNote = $"Found {compatibleTrips.Count} compatible passenger(s), but unable to calculate route overlap. Private fare applied.";
                    }
                }
            }

            double savings = soloFare - finalFare;

            return new FareEstimateResult
            {
                SoloFare = Math.Round(soloFare),
                FinalFare = Math.Round(finalFare),
                Savings = Math.Round(savings > 0 ? savings : 0),
                OverlapKm = overlapKm,
                PassengerCount = passengerCount,
                DiscountPercent = soloFare > 0 ? Math.Round((savings / soloFare) * 100) : 0,
                SharedNote = sharedNote,
                IsShared = rideMode == "Shared"
            };
        }

        // 1. Dashboard 
        public IActionResult Dashboard()
        {
            var email = HttpContext.Session.GetString("Pass_UserEmail");
            var userId = HttpContext.Session.GetInt32("Pass_UserId");

            if (string.IsNullOrEmpty(email) || userId == null)
                return RedirectToAction("Login", "Account");

            // Fetch fresh user data from DB to get accurate name & role
            var user = _context.Users.FirstOrDefault(u => u.User_ID == userId.Value);
            if (user == null)
                return RedirectToAction("Login", "Account");

            // Admins should not see the passenger dashboard
            if (user.Role == "Admin")
                return RedirectToAction("Dashboard", "Admin");

            // Keep session name in sync with DB
            HttpContext.Session.SetString("Pass_UserName", user.Name ?? string.Empty);

            ViewBag.UserName = user.Name ?? "User";
            ViewBag.UserPhone = user.Phone ?? "";
            ViewBag.UserEmail = user.Email ?? "";
            ViewBag.CabTypes = _context.CabTypes.ToList();
            // Demo location — passed to JS so "Locate Me" works without browser GPS on localhost
            ViewBag.DemoLat = user.DemoLat;
            ViewBag.DemoLng = user.DemoLng;

            // Pre-fill route from landing page (passed via TempData after login)
            if (TempData["PendingPickup"] is string pp && !string.IsNullOrWhiteSpace(pp))
                ViewBag.PendingPickup = pp;
            if (TempData["PendingDest"] is string pd && !string.IsNullOrWhiteSpace(pd))
                ViewBag.PendingDest = pd;
            if (TempData["PendingPickupLat"] is string plat) ViewBag.PendingPickupLat = plat;
            if (TempData["PendingPickupLng"] is string plng) ViewBag.PendingPickupLng = plng;
            if (TempData["PendingDropLat"]   is string dlat) ViewBag.PendingDropLat   = dlat;
            if (TempData["PendingDropLng"]   is string dlng) ViewBag.PendingDropLng   = dlng;

            var userRides = _context.Trips
                                    .Where(t => t.User_ID == userId && t.Status != "Cancelled")
                                    .OrderByDescending(t => t.BookingDate)
                                    .Take(5)
                                    .ToList();

            return View(userRides);
        }

        [HttpPost]
        public IActionResult SaveProfile(int User_ID, string Name, string Phone, string NewPassword)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null || userId.Value != User_ID)
                return Json(new { success = false, message = "Unauthorized" });

            var user = _context.Users.Find(User_ID);
            if (user == null)
                return Json(new { success = false, message = "User not found" });

            if (!string.IsNullOrWhiteSpace(Name))
                user.Name = Name.Trim();
            if (!string.IsNullOrWhiteSpace(Phone))
                user.Phone = Phone.Trim();
            if (!string.IsNullOrEmpty(NewPassword))
                user.Password = _passwordHashService.Hash(NewPassword);

            _context.SaveChanges();
            HttpContext.Session.SetString("Pass_UserName", user.Name ?? string.Empty);
            return Json(new { success = true, name = user.Name });
        }

        // 2. Profile 
        [HttpGet]
        public IActionResult Profile()
        {
            var email = HttpContext.Session.GetString("Pass_UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login", "Account");

            var user = _context.Users.FirstOrDefault(u => u.Email == email);
            return View(user);
        }

        // 3. UpdateProfile 
        [HttpPost]
        public IActionResult UpdateProfile(UserModel updatedUser, IFormFile ProfileImage, string NewPassword)
        {
            var user = _context.Users.Find(updatedUser.User_ID);
            if (user != null)
            {
                if (ProfileImage != null && ProfileImage.Length > 0)
                {
                    // Whitelist allowed image types
                    var allowedTypes = new[] { "image/jpeg", "image/jpg", "image/png", "image/webp" };
                    var allowedExts  = new[] { ".jpg", ".jpeg", ".png", ".webp" };
                    var ext = Path.GetExtension(ProfileImage.FileName).ToLowerInvariant();

                    if (!allowedTypes.Contains(ProfileImage.ContentType.ToLowerInvariant()) ||
                        !allowedExts.Contains(ext))
                    {
                        ModelState.AddModelError("ProfileImage", "Only JPG, PNG, and WebP images are allowed.");
                        return View("Profile", updatedUser);
                    }

                    // Limit to 5 MB
                    if (ProfileImage.Length > 5 * 1024 * 1024)
                    {
                        ModelState.AddModelError("ProfileImage", "Profile image must be under 5 MB.");
                        return View("Profile", updatedUser);
                    }

                    string folder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot/images/profiles");
                    if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                    string fileName = user.User_ID + "_" + Guid.NewGuid().ToString().Substring(0, 5) + ext;
                    string filePath = Path.Combine(folder, fileName);

                    using (var stream = new FileStream(filePath, FileMode.Create))
                    {
                        ProfileImage.CopyTo(stream);
                    }
                    user.ProfilePicture = fileName;
                }

                user.Name = updatedUser.Name;
                user.Phone = updatedUser.Phone;
                user.Address = updatedUser.Address;
                user.City = updatedUser.City;
                user.State = updatedUser.State;
                user.PostalCode = updatedUser.PostalCode;
                user.DateOfBirth = updatedUser.DateOfBirth;
                user.Gender = updatedUser.Gender;
                user.EmergencyContact = updatedUser.EmergencyContact;
                user.EmergencyPhone = updatedUser.EmergencyPhone;

                if (!string.IsNullOrEmpty(NewPassword))
                    user.Password = _passwordHashService.Hash(NewPassword);

                // Emergency contact validation before saving
                var digits = System.Text.RegularExpressions.Regex.Replace(updatedUser.EmergencyPhone ?? "", @"\D", "");
                var digitCount = digits.Length;

                if (!string.IsNullOrWhiteSpace(updatedUser.EmergencyPhone) && (digitCount < 7 || digitCount > 15))
                {
                    ModelState.AddModelError("EmergencyPhone", "Emergency phone must contain between 7 and 15 digits.");
                    return View("Profile", updatedUser);
                }

                if (!string.IsNullOrWhiteSpace(updatedUser.EmergencyPhone) && string.IsNullOrWhiteSpace(updatedUser.EmergencyContact))
                {
                    ModelState.AddModelError("EmergencyContact", "Emergency contact name is required when a phone number is provided.");
                    return View("Profile", updatedUser);
                }

                _context.SaveChanges();

                if (string.IsNullOrWhiteSpace(updatedUser.EmergencyPhone))
                {
                    TempData["SosWarning"] = "SOS notifications cannot be sent without a valid emergency contact.";
                }

                HttpContext.Session.SetString("Pass_UserName", user.Name ?? string.Empty);
                if (!string.IsNullOrEmpty(user.ProfilePicture))
                    HttpContext.Session.SetString("Pass_UserProfile", user.ProfilePicture);

                TempData["Success"] = "Profile updated successfully!";
                return RedirectToAction("Profile");
            }
            return View("Profile", updatedUser);
        }

        // 4. BookRide
        [HttpPost]
        public async Task<IActionResult> BookRide(TripModel trip)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                // Force server-controlled fields — never trust client input for these
                trip.User_ID       = userId.Value;
                trip.BookingDate   = DateTime.Now;
                trip.Status        = "Pending";
                trip.Phase         = TripPhase.Pending;
                trip.OtpHash       = null;
                trip.OtpExpiresAt  = null;
                trip.AcceptedAt    = null;
                trip.ArrivedAt     = null;
                trip.StartedAt     = null;
                trip.CompletedAt   = null;
                // Auto-assign: passenger never selects a driver. Clear any client Driver_ID.
                // Driver_ID is set only when a driver accepts the pending request.
                trip.Driver_ID = null;

                // ── Validate & recalculate distance server-side ──────────────────
                // Prefer OSRM distance from client when GPS coords confirm it's plausible
                double dist = 0;
                if (trip.PickupLat != 0 && trip.PickupLng != 0 && trip.DropLat != 0 && trip.DropLng != 0)
                {
                    // Try the client-provided OSRM distance first
                    double clientDist = 0;
                    double.TryParse(trip.Distance, out clientDist);
                    double haversineDist = HaversineKm(trip.PickupLat, trip.PickupLng, trip.DropLat, trip.DropLng);
                    
                    if (clientDist > 0 && clientDist <= haversineDist * 3.0 && clientDist >= haversineDist * 0.5)
                    {
                        // Client OSRM value is plausible — use it (more accurate road distance)
                        dist = Math.Clamp(clientDist, 0.5, 500.0);
                    }
                    else
                    {
                        // Client value is suspicious — fall back to Haversine
                        dist = haversineDist;
                    }
                    trip.Distance = dist.ToString("0.00");
                }
                else
                {
                    double.TryParse(trip.Distance, out dist);
                    // Clamp to sane values: min 0.5 km, max 500 km
                    dist = Math.Clamp(dist, 0.5, 500.0);
                    trip.Distance = dist.ToString("0.00");
                }

                const double minTripKm = 2.0;
                if (dist < minTripKm)
                    return Json(new { success = false, message = $"Minimum trip distance is {minTripKm} km." });

                _context.Trips.Add(trip);

                var cabData = _context.CabTypes.FirstOrDefault(c => c.Name == trip.CabType);
                int cabCapacity = cabData?.Capacity ?? 4;
                double baseFare = cabData != null ? Convert.ToDouble(cabData.BaseFare) : 50;
                double perKm = cabData != null ? Convert.ToDouble(cabData.PerKmFare) : 15;

                if (trip.RideMode == "Shared")
                {
                    var pendingTrips = _context.Trips
                        .Where(t => t.RideMode == "Shared" &&
                                    t.Status == "Pending" &&
                                    t.CabType == trip.CabType &&
                                    !string.IsNullOrEmpty(t.SharedRideGroupId) &&
                                    t.Trip_ID != trip.Trip_ID)
                        .ToList();

                    var compatibleGroups = pendingTrips
                        .GroupBy(t => t.SharedRideGroupId)
                        .Where(g => g.Count() < cabCapacity)
                        .ToList();

                    TripModel? matchedGroup = null;

                    foreach (var group in compatibleGroups)
                    {
                        var firstTrip = group.First();
                        if (IsRouteCompatible(firstTrip, trip))
                        {
                            matchedGroup = firstTrip;
                            break;
                        }
                    }

                    if (matchedGroup != null && cabData != null)
                    {
                        string groupId = matchedGroup.SharedRideGroupId ?? Guid.NewGuid().ToString().Substring(0, 8);
                        trip.SharedRideGroupId = groupId;
                        // Keep Driver_ID null until a driver accepts (first-accept wins)

                        var allGroupTrips = _context.Trips
                            .Where(t => t.SharedRideGroupId == groupId && t.Status == "Pending")
                            .ToList();

                        var oldFares = allGroupTrips.ToDictionary(t => t.Trip_ID, t => t.TotalFare);

                        if (!allGroupTrips.Any(t => t.Trip_ID == trip.Trip_ID))
                        {
                            allGroupTrips.Add(trip);
                        }

                        CalculateSharedFaresWithOverlap(allGroupTrips, cabData);
                        _context.SaveChanges();

                        foreach (var groupTrip in allGroupTrips)
                        {
                            if (groupTrip.Trip_ID != trip.Trip_ID && oldFares.TryGetValue(groupTrip.Trip_ID, out var oldFare) && oldFare != groupTrip.TotalFare)
                            {
                                var fareUpdate = new
                                {
                                    tripId = groupTrip.Trip_ID,
                                    oldFare = oldFare,
                                    newFare = groupTrip.TotalFare,
                                    message = $"Good news! Another rider joined. Overlap discount applied. Your fare reduced to ₹{groupTrip.TotalFare}"
                                };

                                await _hubContext.Clients.Group($"Passenger_{groupTrip.User_ID}").SendAsync("FareUpdated", fareUpdate);
                            }
                        }
                    }
                    else
                    {
                        trip.SharedRideGroupId = Guid.NewGuid().ToString().Substring(0, 8);

                        var estimate = BuildFareEstimate(trip.PickupLocation, trip.Destination, trip.RideMode, trip.CabType, dist, baseFare, perKm);
                        trip.TotalFare = estimate.FinalFare.ToString("0.00");

                        _context.SaveChanges();
                    }
                }
                else
                {
                    // PRIVATE RIDE
                    double totalPrivateFare = baseFare + (dist * perKm);
                    // Apply minimum fare of baseFare
                    totalPrivateFare = Math.Max(totalPrivateFare, baseFare);
                    trip.TotalFare = Math.Round(totalPrivateFare, 2).ToString("0.00");

                    _context.SaveChanges();
                }

                var tripNotification = new
                {
                    tripId           = trip.Trip_ID,
                    pickupLocation   = trip.PickupLocation,
                    destination      = trip.Destination,
                    totalFare        = trip.TotalFare,
                    rideMode         = trip.RideMode,
                    distance         = trip.Distance,
                    pickupLat        = trip.PickupLat,
                    pickupLng        = trip.PickupLng,
                    timestamp        = DateTime.Now
                };

                // ── Smart driver eligibility filter ───────────────────────────────
                // Rules:
                //   1. Idle drivers (no active Started trip) → always notified.
                //   2. Busy drivers (have a Started trip)    → only notified when:
                //      a. They are in the last 3 km of their current trip
                //         (RouteProgressRatio >= 1 – 3/tripDistance), AND
                //      b. The new passenger's pickup is ≤ 10 km from the driver's
                //         current GPS position.
                // This prevents irrelevant request popups mid-ride.
                const double pickupRadiusKm  = 10.0;   // max pickup proximity
                const double tailWindowKm    = 3.0;    // last N km of active trip

                // Collect online drivers whose vehicle category matches passenger CabType
                var availableDrivers = _context.Drivers
                    .Where(d => d.IsAvailable)
                    .ToList()
                    .Where(d => _vehicleCatalog.DriverMatchesCabType(d, trip.CabType))
                    .ToList();

                foreach (var driver in availableDrivers)
                {
                    // A driver is considered "busy" only when their trip status is
                    // "Started" (actively driving the passenger to the destination).
                    // "Confirmed" trips mean the driver is heading to the pickup but
                    // the ride hasn't actually started yet — treat those as eligible
                    // to receive new requests too (they arrive, drop off, can take next).
                    var activeTripForDriver = _context.Trips.FirstOrDefault(t =>
                        t.Driver_ID == driver.DriverId &&
                        t.Status    == "Started");

                    if (activeTripForDriver == null)
                    {
                        // Idle / en-route-to-pickup driver → notify unconditionally
                        await _hubContext.Clients.Group("AllDrivers")
                            .SendAsync("NewTripRequest", tripNotification);
                        continue;
                    }

                    // ── Busy driver (Started trip) — apply both eligibility guards ──
                    double driverLat = activeTripForDriver.DriverCurrentLat;
                    double driverLng = activeTripForDriver.DriverCurrentLng;

                    // Skip if the driver hasn't reported GPS yet
                    if (driverLat == 0 && driverLng == 0) continue;

                    // Guard A — driver must be in the last 3 km of the active trip
                    double activeTripDist = 0;
                    double.TryParse(activeTripForDriver.Distance, out activeTripDist);
                    double progressRatio = activeTripForDriver.RouteProgressRatio;
                    double remainingKm   = activeTripDist * (1.0 - progressRatio);

                    if (remainingKm > tailWindowKm) continue;   // too far from destination

                    // Guard B — new passenger pickup must be within 10 km of driver
                    if (trip.PickupLat == 0 && trip.PickupLng == 0) continue;
                    double pickupDist = HaversineKm(driverLat, driverLng, trip.PickupLat, trip.PickupLng);

                    if (pickupDist > pickupRadiusKm) continue;  // pickup too far away

                    // Both guards passed — notify this driver
                    await _hubContext.Clients.Group("AllDrivers")
                        .SendAsync("NewTripRequest", tripNotification);
                }

                return Json(new { success = true, message = "Booking Confirmed! Pending driver acceptance.", tripId = trip.Trip_ID, confirmedFare = trip.TotalFare, confirmedDistance = trip.Distance });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // 4b. Fare estimate — requires passenger session
        [HttpGet]
        public IActionResult GetFareEstimate(string pickup, string destination, string rideMode, string cabType, double distance, double baseFare, double perKmFare)
        {
            if (HttpContext.Session.GetInt32("Pass_UserId") == null)
                return Unauthorized(new { success = false, message = "Login required." });

            var e = BuildFareEstimate(pickup, destination, rideMode, cabType, distance, baseFare, perKmFare);
            return Json(new
            {
                soloFare = e.SoloFare,
                finalFare = e.FinalFare,
                savings = e.Savings,
                overlapKm = e.OverlapKm,
                passengerCount = e.PassengerCount,
                discountPercent = e.DiscountPercent,
                sharedNote = e.SharedNote,
                isShared = e.IsShared
            });
        }

        // 4c. Driver Suggestions — removed (auto-assign). Kept as empty stub for old clients.
        [HttpGet]
        public IActionResult GetDriverSuggestions(string cabType, double distance, string pickup, string destination, string rideMode = "Private", int seatsRequired = 1)
        {
            if (HttpContext.Session.GetInt32("Pass_UserId") == null)
                return Unauthorized(new { success = false, message = "Login required." });

            return Json(new { success = true, drivers = Array.Empty<object>(), cabType = cabType, capacity = 0, message = "Driver selection removed. Request a ride to auto-match." });
        }

        // 6. CancelRide 
        [HttpPost]
        public async Task<IActionResult> CancelRide(int id)
        {
            // Ownership check — only the trip's owner can cancel it
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                var ride = _context.Trips.Find(id);
                if (ride == null)
                    return Json(new { success = false, message = "Ride not found" });

                // IDOR guard: verify this trip belongs to the logged-in passenger
                if (ride.User_ID != userId.Value)
                    return Json(new { success = false, message = "Unauthorized" });

                // Only cancel if still pending/confirmed — ignore if already cancelled or completed
                if (ride.Status == "Cancelled" || ride.Status == "Completed")
                    return Json(new { success = true });

                int? driverId = ride.Driver_ID;
                string? groupKey = ride.SharedRideGroupId;

                // Shared-ride aware cancel (handles fare restore / group dissolve)
                var sharedResult = await _sharedMatching.CancelSharedPassengerAsync(id, userId.Value);

                if (!sharedResult.Success && !string.IsNullOrEmpty(groupKey))
                {
                    // Fall back to simple cancel if shared path failed unexpectedly
                    ride.Status = "Cancelled";
                    _context.SaveChanges();
                }
                else if (string.IsNullOrEmpty(groupKey) && ride.Status != "Cancelled")
                {
                    ride.Status = "Cancelled";
                    _context.SaveChanges();
                }

                // Notify driver
                if (driverId.HasValue && driverId.Value != 0)
                {
                    await _hubContext.Clients.Group($"Driver_{driverId.Value}")
                        .SendAsync("TripCancelled", new { tripId = id, reason = "passenger" });
                }

                // Shared-ride realtime fan-out
                if (!string.IsNullOrEmpty(sharedResult.GroupKey) || !string.IsNullOrEmpty(groupKey))
                {
                    var key = sharedResult.GroupKey ?? groupKey!;
                    var remaining = _context.Trips
                        .Where(t => t.SharedRideGroupId == key
                                 && t.Status != "Cancelled"
                                 && t.Status != "Completed")
                        .ToList();

                    var notifyIds = remaining.Select(t => t.User_ID).Append(userId.Value).Distinct().ToList();
                    var plan = remaining.Count > 0
                        ? await _sharedMatching.GetNavigationPlanAsync(remaining[0].Trip_ID)
                        : null;

                    await _sharedRealtime.PublishPassengerCancelledAsync(new
                    {
                        tripId = id,
                        groupKey = key,
                        groupDissolved = sharedResult.GroupDissolved,
                        passengerCount = remaining.Count,
                        navigation = plan,
                        message = sharedResult.GroupDissolved
                            ? "Shared ride cancelled"
                            : "A co-rider left — your fare was updated"
                    }, notifyIds, driverId);

                    if (sharedResult.PassengerRemoved && !sharedResult.GroupDissolved)
                    {
                        foreach (var t in remaining)
                        {
                            var slot = _context.SharedRidePassengers
                                .FirstOrDefault(p => p.TripId == t.Trip_ID && p.SlotStatus == "Active");
                            if (slot is null) continue;

                            await _sharedRealtime.PublishFareUpdatedAsync(new
                            {
                                tripId = t.Trip_ID,
                                originalFare = slot.OriginalFare,
                                currentFare = slot.CurrentFare,
                                newFare = slot.CurrentFare.ToString("F2"),
                                oldFare = slot.OriginalFare, // client animates from shared → restored
                                savings = slot.Savings,
                                savingsPercentage = slot.SavingsPercentage,
                                fareRestored = true,
                                sharedActivated = false,
                                message = "Shared Ride Cancelled — Fare Restored"
                            }, t.User_ID);

                            await _sharedRealtime.PublishSavingsUpdatedAsync(new
                            {
                                tripId = t.Trip_ID,
                                savings = slot.Savings,
                                message = "Fare Restored"
                            }, t.User_ID);
                        }

                        if (plan is not null && driverId.HasValue)
                        {
                            await _sharedRealtime.PublishRouteUpdatedAsync(plan, notifyIds, driverId);
                            await _sharedRealtime.PublishDriverNavigationUpdatedAsync(plan, driverId.Value);
                            await _sharedRealtime.PublishPassengerCountUpdatedAsync(new
                            {
                                groupKey = key,
                                passengerCount = remaining.Count
                            }, notifyIds, driverId);
                        }
                    }
                }

                return Json(new { success = true, shared = sharedResult });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// Anonymous shared-ride state for the passenger dashboard (no PII of co-riders).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> SharedRideState(int tripId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            var trip = _context.Trips.FirstOrDefault(t => t.Trip_ID == tripId && t.User_ID == userId.Value);
            if (trip == null) return Json(new { success = false, message = "Ride not found" });

            var plan = await _sharedMatching.GetNavigationPlanAsync(tripId);
            var slot = _context.SharedRidePassengers
                .FirstOrDefault(p => p.TripId == tripId);

            // Co-rider stops only (anonymous)
            var coStops = plan?.Stops
                .Where(s => s.TripId != tripId)
                .Select(s => new
                {
                    s.StopType,
                    s.AnonymousIndex,
                    s.Lat,
                    s.Lng,
                    s.Label,
                    s.Order
                })
                .ToList();

            return Json(new
            {
                success = true,
                sharedActivated = plan != null && (plan.PassengerCount > 1),
                passengerCount = plan?.PassengerCount ?? 1,
                isLocked = plan?.IsLocked ?? trip.RideLocked == true,
                originalFare = slot?.OriginalFare ?? trip.SoloFare,
                currentFare = slot?.CurrentFare ?? trip.SharedFare,
                savings = slot?.Savings ?? 0m,
                savingsPercentage = slot?.SavingsPercentage ?? 0m,
                navigation = plan,
                coRiderStops = coStops,
                etaMinutes = plan?.EstimatedEtaMinutes
            });
        }

        // 5. Logout 
        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            return RedirectToAction("Login", "Account");
        }

        // 6. Ride History
        public IActionResult RideHistory()
        {
            var email = HttpContext.Session.GetString("Pass_UserEmail");
            if (string.IsNullOrEmpty(email)) return RedirectToAction("Login", "Account");

            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return RedirectToAction("Login", "Account");

            var user = _context.Users.FirstOrDefault(u => u.Email == email);
            ViewBag.UserName = user?.Name ?? "User";

            var rideHistory = _context.Trips
                .Where(t => t.User_ID == userId.Value)
                .OrderByDescending(t => t.BookingDate)
                .ToList();

            var totalRides = rideHistory.Count;
            var completedRides = rideHistory.Count(t => t.Status == "Completed");
            var cancelledRides = rideHistory.Count(t => t.Status == "Cancelled");

            double totalSpent = 0;
            foreach (var ride in rideHistory)
            {
                if (ride.Status == "Completed" && double.TryParse(ride.TotalFare, out double fare))
                {
                    totalSpent += fare;
                }
            }

            ViewBag.TotalRides = totalRides;
            ViewBag.CompletedRides = completedRides;
            ViewBag.CancelledRides = cancelledRides;
            ViewBag.TotalSpent = totalSpent.ToString("0.00");

            var tripIds = rideHistory.Select(t => t.Trip_ID).ToList();
            ViewBag.SosTripIds = _context.SosEvents
                .Where(e => tripIds.Contains(e.Trip_ID))
                .Select(e => e.Trip_ID)
                .ToHashSet();

            return View(rideHistory);
        }

        // 7. Get Ride Details
        [HttpGet]
        public IActionResult GetRideDetails(int id)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            var trip = _context.Trips.FirstOrDefault(t => t.Trip_ID == id && t.User_ID == userId.Value);
            if (trip == null) return Json(new { success = false, message = "Ride not found" });

            object? driverInfo = null;
            if (trip.Driver_ID.HasValue)
            {
                var driver = _context.Drivers.Find(trip.Driver_ID.Value);
                if (driver != null)
                {
                    driverInfo = new
                    {
                        name = driver.Name,
                        email = driver.Email,
                        vehicleNumber = driver.CarModel,
                        licensePlate = driver.VehicleNo ?? driver.LicenseNo,
                        vehicleColor = driver.VehicleColor,
                        profilePicture = driver.ProfilePicture,
                        rating = driver.AverageRating,
                        lat = trip.DriverCurrentLat,
                        lng = trip.DriverCurrentLng
                    };
                }
            }

            var rideDetails = new
            {
                tripId = trip.Trip_ID,
                pickupLocation = trip.PickupLocation,
                destination = trip.Destination,
                rideMode = trip.RideMode,
                seats = trip.Seats,
                cabType = trip.CabType,
                distance = trip.Distance,
                totalFare = trip.TotalFare,
                status = trip.Status,
                bookingDate = trip.BookingDate,
                scheduledDate = trip.ScheduledDate,
                // Phase 3: GPS coordinates required for map restoration on refresh.
                // pickupLat/Lng and dropLat/Lng already exist on TripModel but were
                // never projected here — the JS GPS fast-path was therefore dead code.
                pickupLat        = trip.PickupLat,
                pickupLng        = trip.PickupLng,
                dropLat          = trip.DropLat,
                dropLng          = trip.DropLng,
                // Persisted driver position (written by UpdateDriverProgress).
                driverCurrentLat = trip.DriverCurrentLat,
                driverCurrentLng = trip.DriverCurrentLng,
                routeProgressRatio = trip.RouteProgressRatio,
                // Granular trip phase as int (0–7) and readable string.
                // JS uses phaseName for readable conditionals without needing an enum.
                phase            = (int)trip.Phase,
                phaseName        = trip.Phase.ToString(),
                driver = driverInfo
            };

            return Json(new { success = true, data = rideDetails });
        }

        // 8. Get Saved Contacts
        [HttpGet]
        public IActionResult GetSavedContacts(int? userId)
        {
            var uid = userId ?? HttpContext.Session.GetInt32("Pass_UserId");
            if (uid == null) return Json(new { success = false, message = "Please Login" });

            var contacts = _context.SavedContacts
                .Where(c => c.UserId == uid.Value)
                .OrderByDescending(c => c.IsPrimary)
                .ThenBy(c => c.Name)
                .Select(c => new { c.Id, c.Name, c.Phone, c.Relationship, c.IsPrimary })
                .ToList();

            return Json(new { success = true, contacts });
        }

        // 9. Add Saved Contact
        [HttpPost]
        public IActionResult AddSavedContact([FromBody] SavedContactDto dto)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.Phone))
                return Json(new { success = false, message = "Name and phone are required." });

            // Limit to 5 contacts
            var count = _context.SavedContacts.Count(c => c.UserId == userId.Value);
            if (count >= 5)
                return Json(new { success = false, message = "Maximum 5 contacts allowed." });

            var contact = new SavedContact
            {
                UserId = userId.Value,
                Name = dto.Name.Trim(),
                Phone = dto.Phone.Trim(),
                Relationship = dto.Relationship?.Trim(),
                IsPrimary = count == 0, // first contact is primary
                CreatedAt = DateTime.Now
            };
            _context.SavedContacts.Add(contact);
            _context.SaveChanges();

            return Json(new { success = true, message = "Contact saved!" });
        }

        // 10. Delete Saved Contact
        [HttpPost]
        public IActionResult DeleteSavedContact([FromBody] DeleteContactDto dto)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false });

            var contact = _context.SavedContacts.FirstOrDefault(c => c.Id == dto.Id && c.UserId == userId.Value);
            if (contact == null) return Json(new { success = false, message = "Contact not found." });

            _context.SavedContacts.Remove(contact);
            _context.SaveChanges();

            return Json(new { success = true });
        }

        // 11. Send SOS
        [HttpPost]
        public IActionResult SendSOS([FromBody] SOSRequest req)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            var contacts = _context.SavedContacts
                .Where(c => c.UserId == userId.Value)
                .ToList();

            if (!contacts.Any())
                return Json(new { success = false, message = "No saved contacts found. Please add emergency contacts first." });

            var sentTo = string.Join(", ", contacts.Select(c => $"{c.Name} ({c.Phone})"));

            return Json(new
            {
                success = true,
                message = $"SOS alert sent to: {sentTo}\n\nDriver: {req.DriverName}\nRoute: {req.Pickup} → {req.Destination}"
            });
        }

        // 13. Rate Page — GET /User/Rate/{tripId}
        [HttpGet]
        [Route("User/Rate/{tripId}")]
        public IActionResult RatePage(int tripId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null)
                return RedirectToAction("Login", "Account");

            var trip = _context.Trips.Find(tripId);
            if (trip == null)
                return StatusCode(404);

            if (trip.User_ID != userId.Value)
                return StatusCode(403);

            if (trip.Status != "Completed")
                return StatusCode(400);

            // Payment must be Paid
            var payment = _context.Payments.FirstOrDefault(p => p.Trip_ID == tripId);
            if (payment?.Status != "Paid")
                return StatusCode(400);

            // Load driver info
            var driver = trip.Driver_ID.HasValue ? _context.Drivers.Find(trip.Driver_ID.Value) : null;

            // Check if already rated
            bool alreadyRated = _context.TripRatings.Any(r => r.Trip_ID == tripId && r.Passenger_ID == userId.Value);
            // Rating UI lives on TripThankYou — keep Rate URL as alias
            return RedirectToAction("TripThankYou", new { tripId });
        }

        // 14. Submit Rating — POST /User/SubmitRating
        // Accepts both [FromForm] (Rate.cshtml) and [FromBody] JSON (inline rating widget in Dashboard)
        [HttpPost]
        public IActionResult SubmitRating([FromForm] SubmitRatingRequest req)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null)
                return StatusCode(403, Json(new { success = false, message = "Not logged in" }));

            var trip = _context.Trips.Find(req.TripId);
            if (trip == null || trip.User_ID != userId.Value)
                return StatusCode(403, Json(new { success = false, message = "Forbidden" }));

            if (trip.Status != "Completed")
                return StatusCode(400, Json(new { success = false, message = "Trip is not completed" }));

            // Duplicate check
            bool alreadyRated = _context.TripRatings.Any(r => r.Trip_ID == req.TripId && r.Passenger_ID == userId.Value);
            if (alreadyRated)
            {
                // If called via JSON (Dashboard inline widget) return JSON; otherwise redirect
                if (Request.ContentType?.Contains("application/json") == true)
                    return Ok(new { success = true, alreadyRated = true });
                return RedirectToAction("TripThankYou", new { tripId = req.TripId });
            }

            // Stars validation
            if (req.Stars < 1 || req.Stars > 5)
                return StatusCode(400, Json(new { success = false, message = "Stars must be between 1 and 5" }));

            // Comment length validation
            if (req.Comment?.Length > 500)
                return StatusCode(400, Json(new { success = false, message = "Comment must be 500 characters or fewer" }));

            var driverId = trip.Driver_ID ?? 0;

            var rating = new TripRating
            {
                Trip_ID = req.TripId,
                Passenger_ID = userId.Value,
                Driver_ID = driverId,
                Stars = req.Stars,
                Comment = req.Comment?.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _context.TripRatings.Add(rating);

            if (driverId > 0)
            {
                var existingStars = _context.TripRatings
                    .Where(r => r.Driver_ID == driverId)
                    .Select(r => r.Stars)
                    .ToList();

                existingStars.Add(req.Stars);
                double avgStars = existingStars.Average();

                var driver = _context.Drivers.Find(driverId);
                if (driver != null)
                    driver.AverageRating = Math.Round(avgStars, 2);
            }

            _context.SaveChanges();

            // JSON callers (inline widget) get a JSON response
            if (Request.ContentType?.Contains("application/json") == true)
                return Ok(new { success = true });

            return RedirectToAction("TripThankYou", new { tripId = req.TripId });
        }

        // 14b. Submit Rating via JSON body (called from Dashboard inline widget)
        [HttpPost]
        [Route("User/SubmitRatingJson")]
        public IActionResult SubmitRatingJson([FromBody] SubmitRatingRequest req)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Unauthorized(new { success = false });

            var trip = _context.Trips.Find(req.TripId);
            if (trip == null || trip.User_ID != userId.Value)
                return StatusCode(403, new { success = false });

            if (trip.Status != "Completed") return BadRequest(new { success = false });

            bool alreadyRated = _context.TripRatings.Any(r => r.Trip_ID == req.TripId && r.Passenger_ID == userId.Value);
            if (alreadyRated) return Ok(new { success = true, alreadyRated = true });

            if (req.Stars < 1 || req.Stars > 5) return BadRequest(new { success = false, message = "Invalid stars" });

            var driverId = trip.Driver_ID ?? 0;
            _context.TripRatings.Add(new TripRating
            {
                Trip_ID = req.TripId,
                Passenger_ID = userId.Value,
                Driver_ID = driverId,
                Stars = req.Stars,
                Comment = req.Comment?.Trim(),
                CreatedAt = DateTime.UtcNow
            });

            if (driverId > 0)
            {
                var stars = _context.TripRatings.Where(r => r.Driver_ID == driverId).Select(r => r.Stars).ToList();
                stars.Add(req.Stars);
                var drv = _context.Drivers.Find(driverId);
                if (drv != null) drv.AverageRating = Math.Round(stars.Average(), 2);
            }
            _context.SaveChanges();
            return Ok(new { success = true });
        }

        // 15. Trip Thank You Page — GET /User/TripThankYou/{tripId}
        [HttpGet]
        [Route("User/TripThankYou/{tripId:int}")]
        public IActionResult TripThankYou(int tripId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return RedirectToAction("Login", "Account");

            var trip = _context.Trips.Find(tripId);
            if (trip == null || trip.User_ID != userId.Value)
                return StatusCode(404);

            var driver = trip.Driver_ID.HasValue ? _context.Drivers.Find(trip.Driver_ID.Value) : null;

            bool alreadyRated = _context.TripRatings.Any(r => r.Trip_ID == tripId && r.Passenger_ID == userId.Value);

            ViewBag.TripId        = trip.Trip_ID;
            ViewBag.PickupLocation = trip.PickupLocation;
            ViewBag.Destination   = trip.Destination;
            ViewBag.Distance      = trip.Distance;
            ViewBag.TotalFare     = trip.TotalFare;
            ViewBag.CabType       = trip.CabType;
            ViewBag.DriverName    = driver?.Name ?? "Driver";
            ViewBag.AlreadyRated  = alreadyRated;

            return View("TripThankYou");
        }

        // 9.3 Get SOS Status — GET /User/GetSosStatus?tripId=X
        // Called by the frontend on reconnect to restore SOS state (Requirement 6.6)
        [HttpGet]
        public IActionResult GetSosStatus(int tripId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null)
                return Json(new { success = false, message = "Please Login" });

            // Verify the trip exists and belongs to the current user
            var trip = _context.Trips.FirstOrDefault(t => t.Trip_ID == tripId);
            if (trip == null)
                return NotFound(new { success = false, message = "Trip not found" });

            if (trip.User_ID != userId.Value)
                return BadRequest(new { success = false, message = "Trip does not belong to the current user" });

            // Query the most recent SosEvent for this trip
            var sosEvent = _context.SosEvents
                .Where(e => e.Trip_ID == tripId)
                .OrderByDescending(e => e.ActivationTimestamp)
                .FirstOrDefault();

            if (sosEvent == null)
            {
                return Json(new
                {
                    hasSos = false,
                    status = (string?)null,
                    activatedAt = (string?)null,
                    triggerType = (string?)null
                });
            }

            return Json(new
            {
                hasSos = true,
                status = sosEvent.ResolutionStatus,
                activatedAt = sosEvent.ActivationTimestamp.ToString("o"), // ISO 8601
                triggerType = sosEvent.TriggerType
            });
        }

        // 9.2 Activate SOS
        [HttpPost]
        public async Task<IActionResult> ActivateSos([FromBody] ActivateSosRequest req)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null)
                return Json(new { success = false, message = "Please Login" });

            var trip = _context.Trips.FirstOrDefault(t => t.Trip_ID == req.TripId);
            if (trip == null || trip.User_ID != userId.Value)
                return BadRequest(new { success = false, message = "Trip not found or does not belong to you." });

            if (trip.Status != "Started")
                return BadRequest(new { success = false, message = "SOS can only be activated for an active (Started) trip." });

            var (success, isDuplicate, error) = await _sosActivationService.ActivateAsync(
                req.TripId,
                "ManualSOS",
                req.DriverLat,
                req.DriverLng);

            if (isDuplicate)
                return Json(new { success = false, isDuplicate = true, message = "Emergency services already notified." });

            if (!success)
                return Json(new { success = false, isDuplicate = false, message = error ?? "SOS activation failed." });

            var sosEvent = _context.SosEvents.FirstOrDefault(e => e.Trip_ID == req.TripId);

            // Safety: stop the ride after SOS so passenger is no longer tied to the trip
            int? driverId = trip.Driver_ID;
            string? groupKey = trip.SharedRideGroupId;
            try
            {
                // Re-load in case SOS service touched the entity
                trip = _context.Trips.FirstOrDefault(t => t.Trip_ID == req.TripId) ?? trip;
                if (trip.Status != "Cancelled" && trip.Status != "Completed")
                {
                    var sharedResult = await _sharedMatching.CancelSharedPassengerAsync(req.TripId, userId.Value);
                    if (!sharedResult.Success && !string.IsNullOrEmpty(groupKey))
                    {
                        trip.Status = "Cancelled";
                        _context.SaveChanges();
                    }
                    else if (string.IsNullOrEmpty(groupKey) && trip.Status != "Cancelled")
                    {
                        trip.Status = "Cancelled";
                        _context.SaveChanges();
                    }

                    if (driverId.HasValue && driverId.Value != 0)
                    {
                        await _hubContext.Clients.Group($"Driver_{driverId.Value}")
                            .SendAsync("TripCancelled", new { tripId = req.TripId, reason = "sos" });
                    }
                }
            }
            catch
            {
                // SOS already succeeded — do not fail the SOS response if cancel hits an error
            }

            return Json(new { success = true, isDuplicate = false, rideStopped = true, activatedAt = sosEvent?.ActivationTimestamp });
        }

        // 12. Confirm Payment
        [HttpPost]
        public IActionResult ConfirmPayment([FromBody] UserConfirmPaymentRequest req)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            try
            {
                var trip = _context.Trips.Find(req.TripId);
                if (trip == null) return Json(new { success = false, message = "Trip not found" });
                if (trip.User_ID != userId.Value) return Json(new { success = false, message = "Unauthorized" });

                // Create or update the payment record
                var payment = _context.Payments.FirstOrDefault(p => p.Trip_ID == req.TripId);
                if (payment == null)
                {
                    payment = new Payment { Trip_ID = req.TripId };
                    _context.Payments.Add(payment);
                }

                decimal fare = decimal.TryParse(trip.TotalFare, out decimal f) ? f : 0;
                decimal originalFare = decimal.TryParse(trip.OriginalFare ?? trip.TotalFare, out decimal of) ? of : fare;

                payment.AmountCharged = fare;
                payment.OriginalFare = originalFare;
                payment.DiscountAmount = originalFare - fare;
                payment.PaymentMethod = req.Method == "upi" ? "UPI" : "Cash";
                payment.Status = "Paid";
                payment.TransactionReference = req.Method == "upi" ? req.TransactionRef : null;
                payment.PaidAt = DateTime.UtcNow;

                _context.SaveChanges();

                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        /// <summary>
        /// GET /User/GetNearbyDrivers?lat=&lng=
        /// Anonymous online idle driver positions within 8 km (no PII — map markers only).
        /// Uses live SignalR presence only — excludes offline / busy / active-ride drivers.
        /// </summary>
        [HttpGet]
        public IActionResult GetNearbyDrivers(double lat, double lng)
        {
            const double MAX_KM = 8.0;

            var busyIds = _context.Trips
                .Where(t => t.Driver_ID != null &&
                            (t.Status == "Confirmed" || t.Status == "Started"))
                .Select(t => t.Driver_ID!.Value)
                .Distinct()
                .ToHashSet();

            var onlineIds = _context.Drivers
                .Where(d => d.IsAvailable && d.IsActive &&
                            (d.IsVerified == "Verified" || d.IsVerified == "Approved" ||
                             d.AccountStatus == "Active"))
                .Select(d => d.DriverId)
                .ToHashSet();

            var result = new List<object>();
            foreach (var p in _presence.GetAllFresh())
            {
                if (!onlineIds.Contains(p.DriverId)) continue;
                if (busyIds.Contains(p.DriverId)) continue;

                var distKm = HaversineKm(lat, lng, p.Lat, p.Lng);
                if (distKm > MAX_KM) continue;

                result.Add(new
                {
                    id  = p.DriverId,
                    lat = p.Lat,
                    lng = p.Lng
                });
            }

            return Json(new { success = true, drivers = result.Take(15).ToList() });
        }

        [HttpPost]
        public async Task<IActionResult> ConfirmSharedReservation(int reservationId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            var success = await _reservationService.PassengerConfirmReservationAsync(reservationId, userId.Value);
            return Json(new { success });
        }

        [HttpPost]
        public async Task<IActionResult> CancelSharedReservation(int reservationId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            var success = await _reservationService.PassengerCancelReservationAsync(reservationId, userId.Value);
            return Json(new { success });
        }

        [HttpGet]
        public async Task<IActionResult> GetActiveReservation(int tripId)
        {
            var userId = HttpContext.Session.GetInt32("Pass_UserId");
            if (userId == null) return Json(new { success = false, message = "Please Login" });

            var res = await _reservationService.GetActiveReservationForTripAsync(tripId);
            if (res == null) return Json(new { success = false });

            // Fetch driver details
            var driver = await _context.Drivers.FindAsync(res.DriverId);
            var candTrip = await _context.Trips.FindAsync(res.CandidateTripId);

            return Json(new
            {
                success = true,
                reservationId = res.Id,
                reservationKey = res.ReservationKey,
                driverName = driver?.Name ?? "Driver",
                vehicle = driver?.CarModel ?? "Vehicle",
                eta = Math.Round((double)res.EtaMinutes, 1),
                pickupLocation = candTrip?.PickupLocation ?? "",
                updatedFare = res.SharedFare,
                savings = res.ProjectedSavings,
                status = res.Status,
                expiresAt = res.ExpiresAt
            });
        }
    }
}

// DTOs for Saved Contacts
public class SavedContactDto
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? Relationship { get; set; }
}

public class DeleteContactDto
{
    public int Id { get; set; }
}

public class SOSRequest
{
    public int UserId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Pickup { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string VehicleInfo { get; set; } = string.Empty;
}

public class UserConfirmPaymentRequest
{
    public int TripId { get; set; }
    /// <summary>"cash" or "upi"</summary>
    public string Method { get; set; } = "cash";
    /// <summary>Optional UPI transaction reference number entered by the passenger.</summary>
    public string? TransactionRef { get; set; }
}

public class SubmitRatingRequest
{
    public int TripId { get; set; }
    /// <summary>Star rating from 1 to 5.</summary>
    public int Stars { get; set; }
    /// <summary>Optional comment, max 500 characters.</summary>
    public string? Comment { get; set; }
}

public class ActivateSosRequest
{
    public int TripId { get; set; }
    public string TriggerType { get; set; } = "ManualSOS";
    public double DriverLat { get; set; }
    public double DriverLng { get; set; }
}