using Microsoft.AspNetCore.Mvc;
using SmartRide.Models;
using System;
using System.Linq;

namespace SmartRide.Controllers.Api
{
    /// <summary>
    /// Lightweight API for the dev-only "Testing Location" GPS override.
    /// GET    /api/testinglocation        — returns the current override or {active:false}
    /// POST   /api/testinglocation        — upsert (body: { placeName, latitude, longitude })
    /// DELETE /api/testinglocation        — clears the override
    ///
    /// Session detection mirrors every other controller in the project:
    ///   Pass_UserId  → passenger session
    ///   Drv_DriverId → driver session
    /// </summary>
    [Route("api/testinglocation")]
    [ApiController]
    public class TestingLocationController : ControllerBase
    {
        private readonly ApplicationDbContext _context;

        public TestingLocationController(ApplicationDbContext context)
        {
            _context = context;
        }

        // ── Session helpers (same pattern as UserController / DriverController) ──

        private int? PassengerId() => HttpContext.Session.GetInt32("Pass_UserId");
        private int? DriverId()    => HttpContext.Session.GetInt32("Drv_DriverId");

        // ── GET /api/testinglocation ──────────────────────────────────────────

        [HttpGet]
        public IActionResult Get()
        {
            var passId   = PassengerId();
            var driverId = DriverId();

            if (passId == null && driverId == null)
                return Ok(new { active = false, message = "Login required." });

            TestingLocation? record = passId != null
                ? _context.TestingLocations.FirstOrDefault(t => t.UserId == passId.Value)
                : _context.TestingLocations.FirstOrDefault(t => t.DriverId == driverId!.Value);

            if (record == null)
                return Ok(new { active = false });

            return Ok(new
            {
                active    = true,
                placeName = record.PlaceName,
                latitude  = record.Latitude,
                longitude = record.Longitude,
                updatedAt = record.UpdatedAt.ToString("o")
            });
        }

        // ── POST /api/testinglocation ─────────────────────────────────────────

        [HttpPost]
        public IActionResult Upsert([FromBody] TestingLocationDto dto)
        {
            var passId   = PassengerId();
            var driverId = DriverId();

            if (passId == null && driverId == null)
                return Ok(new { success = false, message = "Session expired — please refresh and try again." });

            // Basic coordinate validation
            if (dto.Latitude < -90 || dto.Latitude > 90 ||
                dto.Longitude < -180 || dto.Longitude > 180)
                return Ok(new { success = false, message = "Invalid coordinates." });

            if (string.IsNullOrWhiteSpace(dto.PlaceName))
                return Ok(new { success = false, message = "PlaceName is required." });

            TestingLocation? record;

            if (passId != null)
            {
                record = _context.TestingLocations.FirstOrDefault(t => t.UserId == passId.Value);
                if (record == null)
                {
                    record = new TestingLocation { UserId = passId.Value };
                    _context.TestingLocations.Add(record);
                }
            }
            else
            {
                record = _context.TestingLocations.FirstOrDefault(t => t.DriverId == driverId!.Value);
                if (record == null)
                {
                    record = new TestingLocation { DriverId = driverId!.Value };
                    _context.TestingLocations.Add(record);
                }
            }

            record.PlaceName  = dto.PlaceName.Trim()[..Math.Min(dto.PlaceName.Trim().Length, 400)];
            record.Latitude   = dto.Latitude;
            record.Longitude  = dto.Longitude;
            record.UpdatedAt  = DateTime.UtcNow;

            _context.SaveChanges();
            return Ok(new { success = true });
        }

        // ── DELETE /api/testinglocation ───────────────────────────────────────

        [HttpDelete]
        public IActionResult Delete()
        {
            var passId   = PassengerId();
            var driverId = DriverId();

            if (passId == null && driverId == null)
                return Ok(new { success = false, message = "Session expired." });

            TestingLocation? record = passId != null
                ? _context.TestingLocations.FirstOrDefault(t => t.UserId == passId.Value)
                : _context.TestingLocations.FirstOrDefault(t => t.DriverId == driverId!.Value);

            if (record != null)
            {
                _context.TestingLocations.Remove(record);
                _context.SaveChanges();
            }

            return Ok(new { success = true });
        }
    }

    /// <summary>Input DTO for the POST upsert endpoint.</summary>
    public class TestingLocationDto
    {
        public string PlaceName { get; set; } = string.Empty;
        public double Latitude  { get; set; }
        public double Longitude { get; set; }
    }
}
