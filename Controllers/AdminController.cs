using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SmartRide.Hubs;
using SmartRide.Models;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace SmartRide.Controllers
{
    public class AdminController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<TripHub> _hubContext;
        private readonly ILogger<AdminController> _logger;

        public AdminController(ApplicationDbContext context, IHubContext<TripHub> hubContext, ILogger<AdminController> logger)
        {
            _context = context;
            _hubContext = hubContext;
            _logger = logger;
        }

        private bool IsAdmin()
        {
            var email = HttpContext.Session.GetString("Adm_UserEmail");
            var name = HttpContext.Session.GetString("Adm_UserName");
            return name != null && _context.Users.Any(u => u.Email == email && u.Role == "Admin");
        }

        private int CountActiveSos() =>
            _context.SosEvents.Count(e => e.ResolutionStatus == "Active");

        // --- DASHBOARD ---
        public IActionResult Dashboard()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            int passengerCount = _context.Users.Count(u => u.Role == "Passenger");
            int driverCount = _context.Drivers.Count();

            ViewBag.TotalUsers = passengerCount + driverCount;
            ViewBag.ActiveDrivers = _context.Drivers.Count(d => d.AccountStatus == "Active");
            ViewBag.PendingRequests = _context.Drivers.Count(d => d.IsVerified == "Pending");
            ViewBag.DailyRides = _context.Trips.Count(t => t.BookingDate.Date == DateTime.Today);
            ViewBag.ActiveSosCount = CountActiveSos();

            var pendingDrivers = _context.Drivers
                                         .Where(d => d.IsVerified == "Pending")
                                         .ToList();

            return View(pendingDrivers);
        }

        // --- DRIVER MANAGEMENT ---
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ApproveDriver(int id, string? returnUrl = null)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.Find(id);
            if (driver != null)
            {
                driver.IsVerified = "Approved";
                driver.AccountStatus = "Active";
                _context.SaveChanges();
            }
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);
            return RedirectToAction("Dashboard");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult RejectDriver(int id, string? returnUrl = null)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var driver = _context.Drivers.Find(id);
            if (driver != null)
            {
                driver.IsVerified = "Rejected";
                driver.AccountStatus = "Inactive";
                _context.SaveChanges();
            }
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);
            return RedirectToAction("Dashboard");
        }

        public IActionResult Drivers()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            ViewBag.ActiveSosCount = CountActiveSos();
            var allDrivers = _context.Drivers.ToList();
            return View(allDrivers);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteDriver(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var driver = _context.Drivers.Find(id);
            if (driver != null)
            {
                _context.Drivers.Remove(driver);
                _context.SaveChanges();
            }
            return RedirectToAction("Drivers");
        }

        // --- PASSENGER MANAGEMENT ---
        public IActionResult Passengers()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            ViewBag.ActiveSosCount = CountActiveSos();
            var passengers = _context.Users.Where(u => u.Role == "Passenger").ToList();
            return View(passengers);
        }

        // --- CAB TYPES + VEHICLE MODELS (same page) ---
        public IActionResult CabTypes()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var cabList = _context.CabTypes.ToList();
            ViewBag.VehicleModels = _context.VehicleModels.OrderBy(m => m.Name).ToList();
            ViewBag.ActiveSosCount = CountActiveSos();
            return View(cabList);
        }

        // Legacy URL → Cab Types (models live there now)
        public IActionResult VehicleModels()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            return RedirectToAction("CabTypes");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddVehicleModel(string Name, int CabTypeId)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            if (string.IsNullOrWhiteSpace(Name) || CabTypeId <= 0)
                return RedirectToAction("CabTypes");

            Name = Name.Trim();
            if (_context.VehicleModels.Any(m => m.Name == Name))
                return RedirectToAction("CabTypes");

            if (!_context.CabTypes.Any(c => c.Id == CabTypeId))
                return RedirectToAction("CabTypes");

            _context.VehicleModels.Add(new VehicleModel
            {
                Name = Name,
                CabTypeId = CabTypeId,
                IsActive = true
            });
            _context.SaveChanges();
            return RedirectToAction("CabTypes");
        }

        public IActionResult EditVehicleModel(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var model = _context.VehicleModels.Find(id);
            if (model == null) return NotFound();
            ViewBag.CabTypes = _context.CabTypes.OrderBy(c => c.Name).ToList();
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult EditVehicleModel(int Id, string Name, int CabTypeId, bool IsActive)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var model = _context.VehicleModels.Find(Id);
            if (model == null) return NotFound();

            Name = (Name ?? "").Trim();
            if (string.IsNullOrEmpty(Name) || CabTypeId <= 0)
            {
                ViewBag.CabTypes = _context.CabTypes.OrderBy(c => c.Name).ToList();
                return View(model);
            }

            if (_context.VehicleModels.Any(m => m.Name == Name && m.Id != Id))
            {
                ViewBag.Error = "A model with that name already exists.";
                ViewBag.CabTypes = _context.CabTypes.OrderBy(c => c.Name).ToList();
                return View(model);
            }

            model.Name = Name;
            model.CabTypeId = CabTypeId;
            model.IsActive = IsActive;
            _context.SaveChanges();

            // Sync drivers that use this model
            var drivers = _context.Drivers.Where(d => d.VehicleModelId == Id).ToList();
            foreach (var d in drivers)
            {
                d.CarModel = model.Name;
                d.VehicleModel = model.Name;
                d.CabTypeId = model.CabTypeId;
            }
            _context.SaveChanges();

            return RedirectToAction("CabTypes");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteVehicleModel(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var model = _context.VehicleModels.Find(id);
            if (model != null)
            {
                var inUse = _context.Drivers.Any(d => d.VehicleModelId == id);
                if (inUse)
                {
                    model.IsActive = false;
                }
                else
                {
                    _context.VehicleModels.Remove(model);
                }
                _context.SaveChanges();
            }
            return RedirectToAction("CabTypes");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AddCabType(CabType model)
        {
            if (ModelState.IsValid)
            {
                model.Status = "Active";
                _context.CabTypes.Add(model);
                _context.SaveChanges();
                return RedirectToAction("CabTypes");
            }
            ViewBag.VehicleModels = _context.VehicleModels.OrderBy(m => m.Name).ToList();
            return View("CabTypes", _context.CabTypes.ToList());
        }

        public IActionResult EditCabType(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var cab = _context.CabTypes.Find(id);
            if (cab == null) return NotFound();
            return View(cab);
        }

        [HttpPost]
        public IActionResult EditCabType(CabType model)
        {
            if (ModelState.IsValid)
            {
                _context.CabTypes.Update(model);
                _context.SaveChanges();
                return RedirectToAction("CabTypes");
            }
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ToggleCabStatus(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var cab = _context.CabTypes.Find(id);
            if (cab != null)
            {
                cab.Status = (cab.Status == "Active") ? "Disabled" : "Active";
                _context.SaveChanges();
            }
            return RedirectToAction("CabTypes");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteCabType(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");
            var cab = _context.CabTypes.Find(id);
            if (cab != null)
            {
                _context.CabTypes.Remove(cab);
                _context.SaveChanges();
            }
            return RedirectToAction("CabTypes");
        }

        // --- RIDE LOGS & EXPORT ---
        public IActionResult RideLogs()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var allTrips = _context.Trips.OrderByDescending(t => t.BookingDate).ToList();

           
            var driverNames = _context.Drivers
                .ToDictionary(d => d.DriverId, d => d.Name);
            ViewBag.DriverNames = driverNames;
            ViewBag.ActiveSosCount = CountActiveSos();

            return View(allTrips);
        }

        public IActionResult ExportRideLogsCsv()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var trips = _context.Trips.OrderBy(t => t.BookingDate).ToList();
            var csvLines = new List<string>
            {
                "Trip_ID,Pickup,Destination,Driver_ID,CabType,RideMode,Distance,TotalFare,Status,BookingDate"
            };
            foreach (var t in trips)
            {
                var line = $"{t.Trip_ID},\"{t.PickupLocation}\",\"{t.Destination}\",{(t.Driver_ID.HasValue ? t.Driver_ID.Value.ToString() : "")} ,{t.CabType},{t.RideMode},{t.Distance},{t.TotalFare},{t.Status},{t.BookingDate:O}";
                csvLines.Add(line);
            }
            var csvContent = string.Join("\n", csvLines);
            var bytes = System.Text.Encoding.UTF8.GetBytes(csvContent);
            return File(bytes, "text/csv", "RideLogs.csv");
        }

        // --- STATS API FOR CHART ---
        [HttpGet]
        public IActionResult GetRideStats()
        {
            if (!IsAdmin()) return Unauthorized();

            var dates = new List<string>();
            var rideCounts = new List<int>();

            for (int i = 6; i >= 0; i--)
            {
                var date = DateTime.Today.AddDays(-i);
                dates.Add(date.ToString("MMM dd"));

                int dailyRides = _context.Trips
                    .Count(t => t.BookingDate.Date == date);

                rideCounts.Add(dailyRides);
            }

            return Json(new { dates = dates, counts = rideCounts });
        }

        // --- PENDING STATS API (polled by admin dashboard JS) ---
        [HttpGet]
        public IActionResult GetPendingStats()
        {
            if (!IsAdmin()) return Unauthorized();
            int pending = _context.Drivers.Count(d => d.IsVerified == "Pending");
            return Json(new { pending = pending, verificationQueue = pending, activeSos = CountActiveSos() });
        }

        // --- SOS DASHBOARD ---

        // Task 10.1
        public IActionResult SosDashboard()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var events = _context.SosEvents
                .OrderByDescending(e => e.ActivationTimestamp)
                .ToList();

            // Resolve passenger/driver names via trips
            var tripIds    = events.Select(e => e.Trip_ID).Distinct().ToList();
            var trips      = _context.Trips.Where(t => tripIds.Contains(t.Trip_ID)).ToList();
            var userIds    = trips.Select(t => t.User_ID).Distinct().ToList();
            var driverIds  = trips.Where(t => t.Driver_ID.HasValue).Select(t => t.Driver_ID!.Value).Distinct().ToList();
            var users      = _context.Users.Where(u => userIds.Contains(u.User_ID))
                .ToDictionary(u => u.User_ID, u => u);
            var drivers    = _context.Drivers.Where(d => driverIds.Contains(d.DriverId))
                .ToDictionary(d => d.DriverId, d => d);
            var tripLookup = trips.ToDictionary(t => t.Trip_ID);

            ViewBag.Trips      = tripLookup;
            ViewBag.Users      = users;
            ViewBag.Drivers    = drivers;
            ViewBag.ActiveSosCount = events.Count(e => e.ResolutionStatus == "Active");

            return View(events);
        }

        // Task 10.2
        [HttpPost]
        public async Task<IActionResult> AcknowledgeSos(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var sosEvent = _context.SosEvents.Find(id);
            if (sosEvent == null)
                return NotFound("SOS event not found.");

            if (sosEvent.ResolutionStatus == "Acknowledged")
            {
                TempData["ErrorMessage"] = "This event has already been acknowledged.";
                return RedirectToAction("SosDashboard");
            }

            sosEvent.ResolutionStatus    = "Acknowledged";
            sosEvent.ResolutionTimestamp = DateTime.UtcNow;
            _context.SaveChanges();

            int newCount = _context.SosEvents.Count(e => e.ResolutionStatus == "Active");
            await _hubContext.Clients.Group("Admin").SendAsync("SosBadgeUpdate", new { count = newCount });

            // Notify the passenger that their SOS has been resolved
            var trip = _context.Trips.Find(sosEvent.Trip_ID);
            if (trip != null)
            {
                var resolvedAt = sosEvent.ResolutionTimestamp!.Value.ToString("O");
                try
                {
                    await _hubContext.Clients
                        .Group($"Passenger_{trip.User_ID}")
                        .SendAsync("SosResolved", new { tripId = trip.Trip_ID, resolvedAt });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "AcknowledgeSos: failed to send SosResolved to Passenger_{UserId} for trip {TripId}",
                        trip.User_ID, trip.Trip_ID);
                }
            }

            TempData["SuccessMessage"] = "SOS event acknowledged.";
            return RedirectToAction("SosDashboard");
        }

        // --- RATINGS ---

        // Task 14.1
        public IActionResult Ratings()
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var ratings = _context.TripRatings
                .OrderByDescending(r => r.CreatedAt)
                .ToList();

            var passengerIds = ratings.Select(r => r.Passenger_ID).Distinct().ToList();
            var driverIds    = ratings.Select(r => r.Driver_ID).Distinct().ToList();
            var passengers   = _context.Users.Where(u => passengerIds.Contains(u.User_ID))
                                             .ToDictionary(u => u.User_ID, u => u.Name ?? "");
            var drivers      = _context.Drivers.Where(d => driverIds.Contains(d.DriverId))
                                               .ToDictionary(d => d.DriverId, d => d.Name ?? "");

            ViewBag.Passengers = passengers;
            ViewBag.Drivers    = drivers;
            ViewBag.ActiveSosCount = CountActiveSos();

            return View(ratings);
        }

        // Task 14.2
        [HttpPost]
        public IActionResult DeleteRating(int id)
        {
            if (!IsAdmin()) return RedirectToAction("Login", "Account");

            var rating = _context.TripRatings.Find(id);
            if (rating == null)
            {
                TempData["ErrorMessage"] = "Rating not found.";
                return RedirectToAction("Ratings");
            }

            int driverId = rating.Driver_ID;
            _context.TripRatings.Remove(rating);
            _context.SaveChanges();

            var remaining = _context.TripRatings
                .Where(r => r.Driver_ID == driverId)
                .Select(r => r.Stars)
                .ToList();

            var driver = _context.Drivers.Find(driverId);
            if (driver != null)
            {
                // When no ratings remain, reset to 0 (not the fake 4.5 default)
                driver.AverageRating = remaining.Count > 0 ? Math.Round(remaining.Average(), 2) : 0;
                _context.SaveChanges();
            }

            double displayAvg = driver?.AverageRating ?? 0;
            TempData["SuccessMessage"] = remaining.Count > 0
                ? $"Rating removed. Driver's new average: {displayAvg:F1} ★"
                : "Rating removed. Driver has no remaining ratings.";
            return RedirectToAction("Ratings");
        }
    }
}