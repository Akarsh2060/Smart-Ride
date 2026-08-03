using Microsoft.AspNetCore.Mvc;
using SmartRide.Models;
using SmartRide.Services;
using System.Linq;
using System.IO;
using Microsoft.AspNetCore.Hosting;
using System;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace SmartRide.Controllers
{
    public class AccountController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _environment;
        private readonly ISmtpService _smtpService;
        private readonly IPasswordHashService _passwordHashService;
        private readonly IVehicleCatalogService _vehicleCatalog;

        public AccountController(ApplicationDbContext context, IWebHostEnvironment environment, ISmtpService smtpService, IPasswordHashService passwordHashService, IVehicleCatalogService vehicleCatalog)
        {
            _context = context;
            _environment = environment;
            _smtpService = smtpService;
            _passwordHashService = passwordHashService;
            _vehicleCatalog = vehicleCatalog;
        }

        // ── Email OTP helpers ─────────────────────────────────────────────────

        private static string GenerateOtp()
        {
            // Use cryptographically secure random — System.Random is clock-seeded and predictable
            int code = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000);
            return code.ToString();
        }

        // Session keys
        private const string OtpCodeKey        = "EmailOtp_Code";
        private const string OtpEmailKey        = "EmailOtp_Email";
        private const string OtpExpiresKey      = "EmailOtp_Expires";
        private const string OtpPurposeKey      = "EmailOtp_Purpose"; // "register_pass" | "register_driver"
        private const string OtpAttemptsKey     = "EmailOtp_Attempts"; // brute-force counter

        // ── Send OTP endpoint (called by JS) ──────────────────────────────────
        [HttpPost]
        public async Task<IActionResult> SendEmailOtp([FromBody] SendOtpRequest req)
        {
            if (string.IsNullOrWhiteSpace(req?.Email) || !req.Email.Contains('@'))
                return Json(new { success = false, message = "Enter a valid email address." });

            // Check email not already in use
            bool taken = _context.Users.Any(u => u.Email == req.Email) ||
                         _context.Drivers.Any(d => d.Email == req.Email);
            if (taken)
                return Json(new { success = false, message = "An account with this email already exists." });

            var code = GenerateOtp();
            HttpContext.Session.SetString(OtpCodeKey,    code);
            HttpContext.Session.SetString(OtpEmailKey,   req.Email);
            HttpContext.Session.SetString(OtpExpiresKey, DateTime.UtcNow.AddMinutes(10).ToString("O"));
            HttpContext.Session.SetString(OtpPurposeKey, req.Purpose ?? "register_pass");
            HttpContext.Session.SetInt32(OtpAttemptsKey, 0); // reset counter on new OTP

            var subject = "SmartRide — Email Verification Code";
            var body = $@"
<div style='font-family:Inter,sans-serif;max-width:480px;margin:auto;padding:32px;border:1px solid #e0e0e0;border-radius:16px'>
  <h2 style='font-size:1.3rem;font-weight:700;margin-bottom:8px'>Verify your email</h2>
  <p style='color:#616161;font-size:.9rem;margin-bottom:24px'>Use the code below to complete your SmartRide registration. It expires in <strong>10 minutes</strong>.</p>
  <div style='background:#f8f8f8;border-radius:12px;padding:20px;text-align:center;margin-bottom:24px'>
    <span style='font-size:2.4rem;font-weight:700;letter-spacing:10px;color:#000'>{code}</span>
  </div>
  <p style='color:#9e9e9e;font-size:.78rem'>If you didn't request this, ignore this email.</p>
</div>";

            var sent = await _smtpService.SendAsync(req.Email, subject, body);
            if (!sent)
            {
                // SMTP not configured (dev mode) — return the OTP directly in the response
                // so developers can complete registration without email setup
                if (string.IsNullOrWhiteSpace(_context.GetType().Assembly.GetName().Name)) { }
                var smtpHost = HttpContext.RequestServices
                    .GetRequiredService<Microsoft.Extensions.Options.IOptions<SmartRide.Models.SmtpSettings>>()
                    .Value.Host;
                if (string.IsNullOrWhiteSpace(smtpHost))
                    return Json(new { success = true, message = "Dev mode: OTP is " + code + " (SMTP not configured)", devOtp = code });

                return Json(new { success = false, message = "Could not send email. Please check your email address and try again." });
            }

            return Json(new { success = true, message = "OTP sent to your email." });
        }

        // ── Verify OTP endpoint (called by JS) ────────────────────────────────
        [HttpPost]
        public IActionResult VerifyEmailOtp([FromBody] VerifyOtpRequest req)
        {
            var stored   = HttpContext.Session.GetString(OtpCodeKey);
            var email    = HttpContext.Session.GetString(OtpEmailKey);
            var expires  = HttpContext.Session.GetString(OtpExpiresKey);
            var attempts = HttpContext.Session.GetInt32(OtpAttemptsKey) ?? 0;

            if (stored == null || email == null || expires == null)
                return Json(new { success = false, message = "No OTP found. Please request a new one." });

            // Brute-force guard: max 5 attempts per OTP
            if (attempts >= 5)
            {
                // Invalidate the OTP so a new one must be requested
                HttpContext.Session.Remove(OtpCodeKey);
                return Json(new { success = false, message = "Too many incorrect attempts. Please request a new code." });
            }

            if (DateTime.TryParse(expires, out var exp) && DateTime.UtcNow > exp)
                return Json(new { success = false, message = "OTP expired. Please request a new one." });

            if (!string.Equals(stored, req?.Code?.Trim(), StringComparison.Ordinal))
            {
                // Increment attempt counter
                HttpContext.Session.SetInt32(OtpAttemptsKey, attempts + 1);
                int remaining = 5 - (attempts + 1);
                return Json(new { success = false, message = $"Invalid OTP. {remaining} attempt(s) remaining." });
            }

            // Mark as verified and clear attempt counter
            HttpContext.Session.SetString(OtpCodeKey, "VERIFIED");
            HttpContext.Session.SetInt32(OtpAttemptsKey, 0);
            return Json(new { success = true, message = "Email verified." });
        }

        // --- PASSENGER REGISTER ---
        [HttpGet]
        public IActionResult Register()
        {
            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
            return View();
        }

        [HttpPost]
        public IActionResult Register(UserModel user)
        {
            ModelState.Remove("Role");
            ModelState.Remove("ProfilePicture");

            // Require email to be verified
            var verifiedCode = HttpContext.Session.GetString(OtpCodeKey);
            var verifiedEmail = HttpContext.Session.GetString(OtpEmailKey);
            if (verifiedCode != "VERIFIED" || verifiedEmail != user.Email)
            {
                ModelState.AddModelError("", "Please verify your email address before registering.");
                return View(user);
            }

            if (ModelState.IsValid)
            {
                user.Role = "Passenger";
                user.ProfilePicture = string.IsNullOrEmpty(user.ProfilePicture) ? "default.jpg" : user.ProfilePicture;
                // Hash password before storing
                user.Password = _passwordHashService.Hash(user.Password ?? "");
                _context.Users.Add(user);
                _context.SaveChanges();

                // Clear OTP session
                HttpContext.Session.Remove(OtpCodeKey);
                HttpContext.Session.Remove(OtpEmailKey);
                HttpContext.Session.Remove(OtpExpiresKey);
                HttpContext.Session.Remove(OtpPurposeKey);

                return RedirectToAction("Login");
            }

            return View(user);
        }

        // --- DRIVER REGISTER ---
        [HttpGet]
        public IActionResult RegisterDriver()
        {
            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
            return View("Register");
        }

        [HttpPost]
        public IActionResult RegisterDriver(DriverViewModel driver, IFormFile LicenseImage)
        {
            ModelState.Remove("LicenseFileName");
            ModelState.Remove("IsVerified");
            ModelState.Remove("AccountStatus");
            ModelState.Remove("CarModel");
            ModelState.Remove("VehicleModel");
            // CabTypeId may be set manually when model not in catalog

            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();

            // Require email to be verified
            var verifiedCode = HttpContext.Session.GetString(OtpCodeKey);
            var verifiedEmail = HttpContext.Session.GetString(OtpEmailKey);
            if (verifiedCode != "VERIFIED" || verifiedEmail != driver.Email)
            {
                ModelState.AddModelError("", "Please verify your email address before registering.");
                return View("Register", driver);
            }

            if (ModelState.IsValid)
            {
                try
                {
                    if (LicenseImage != null && LicenseImage.Length > 0)
                    {
                        string fileName = Guid.NewGuid().ToString() + Path.GetExtension(LicenseImage.FileName);
                        string uploadPath = Path.Combine(_environment.WebRootPath, "Uploads");
                        if (!Directory.Exists(uploadPath)) Directory.CreateDirectory(uploadPath);
                        using var stream = new FileStream(Path.Combine(uploadPath, fileName), FileMode.Create);
                        LicenseImage.CopyTo(stream);
                        driver.LicenseFileName = fileName;
                    }

                    driver.IsVerified = "Pending";
                    driver.AccountStatus = "Active";
                    driver.IsAvailable = true;
                    driver.IsActive = true;

                    var customName = (driver.CarModel ?? driver.VehicleModel ?? "").Trim();
                    if (driver.VehicleModelId.HasValue && driver.VehicleModelId.Value > 0)
                    {
                        try
                        {
                            _vehicleCatalog.ApplyModelToDriver(driver, driver.VehicleModelId.Value);
                        }
                        catch (InvalidOperationException ex)
                        {
                            ModelState.AddModelError("", ex.Message);
                            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
                            return View("Register", driver);
                        }
                    }
                    else if (driver.CabTypeId.HasValue && driver.CabTypeId.Value > 0 && !string.IsNullOrWhiteSpace(customName))
                    {
                        var cab = _context.CabTypes.FirstOrDefault(c => c.Id == driver.CabTypeId.Value && c.Status == "Active");
                        if (cab == null)
                        {
                            ModelState.AddModelError("", "Please select a valid cab type.");
                            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
                            return View("Register", driver);
                        }
                        driver.VehicleModelId = null;
                        driver.CarModel = customName;
                        driver.VehicleModel = customName;
                        driver.CabTypeId = cab.Id;
                    }
                    else
                    {
                        ModelState.AddModelError("", "Select a vehicle model from the list, or enter a name and choose a cab type.");
                        ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
                        return View("Register", driver);
                    }

                    if (string.IsNullOrWhiteSpace(driver.VehicleNo))
                    {
                        ModelState.AddModelError("", "Vehicle number is required.");
                        ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
                        return View("Register", driver);
                    }

                    // Hash password before storing
                    driver.Password = _passwordHashService.Hash(driver.Password ?? "");
                    _context.Drivers.Add(driver);
                    _context.SaveChanges();

                    // Clear OTP session
                    HttpContext.Session.Remove(OtpCodeKey);
                    HttpContext.Session.Remove(OtpEmailKey);
                    HttpContext.Session.Remove(OtpExpiresKey);
                    HttpContext.Session.Remove(OtpPurposeKey);

                    return RedirectToAction("Login");
                }
                catch (Exception ex)
                {
                    ModelState.AddModelError("", "Database error: " + ex.Message);
                }
            }

            ViewBag.VehicleModels = _vehicleCatalog.GetActiveModels();
            return View("Register", driver);
        }

        /// <summary>Public catalog for registration / profile searchable dropdown.</summary>
        [HttpGet]
        public IActionResult GetVehicleModels(string? q = null)
        {
            var models = _vehicleCatalog.GetActiveModels();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                models = models
                    .Where(m => m.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            var cabNames = _context.CabTypes.ToDictionary(c => c.Id, c => c.Name);
            var cabTypes = _context.CabTypes
                .Where(c => c.Status == "Active")
                .OrderBy(c => c.Name)
                .Select(c => new { id = c.Id, name = c.Name })
                .ToList();
            return Json(new
            {
                success = true,
                models = models.Select(m => new
                {
                    id = m.Id,
                    name = m.Name,
                    category = cabNames.TryGetValue(m.CabTypeId, out var n) ? n : ""
                }),
                cabTypes
            });
        }

        // --- LOGIN ---
        [HttpGet]
        public IActionResult Login(string? pickup = null, string? destination = null,
                                   double? pickupLat = null, double? pickupLng = null,
                                   double? dropLat = null, double? dropLng = null)
        {
            // Carry pre-filled route data through the login form via ViewBag
            ViewBag.PendingPickup     = pickup;
            ViewBag.PendingDest       = destination;
            ViewBag.PendingPickupLat  = pickupLat;
            ViewBag.PendingPickupLng  = pickupLng;
            ViewBag.PendingDropLat    = dropLat;
            ViewBag.PendingDropLng    = dropLng;
            return View();
        }

        [HttpPost]
        public IActionResult Login(LoginViewModel model,
                                   string? pendingPickup = null, string? pendingDest = null,
                                   double? pendingPickupLat = null, double? pendingPickupLng = null,
                                   double? pendingDropLat = null, double? pendingDropLng = null)
        {
            // ── JSON fetch-based login (from the SPA login form) ──────────────
            if (Request.ContentType?.Contains("application/json") == true)
            {
                using var reader = new System.IO.StreamReader(Request.Body);
                var bodyTask = reader.ReadToEndAsync();
                bodyTask.Wait();
                try
                {
                    var dto = System.Text.Json.JsonSerializer.Deserialize<JsonLoginDto>(
                        bodyTask.Result,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (dto == null)
                        return Json(new { success = false, message = "Invalid request." });

                    model = new LoginViewModel { Email = dto.Email, Password = dto.Password, Role = dto.Role ?? "Passenger" };
                    pendingPickup    = dto.PendingPickup;
                    pendingDest      = dto.PendingDest;
                    pendingPickupLat = dto.PendingPickupLat;
                    pendingPickupLng = dto.PendingPickupLng;
                    pendingDropLat   = dto.PendingDropLat;
                    pendingDropLng   = dto.PendingDropLng;
                }
                catch
                {
                    return Json(new { success = false, message = "Invalid request body." });
                }

                return _HandleLogin(model, pendingPickup, pendingDest,
                    pendingPickupLat, pendingPickupLng, pendingDropLat, pendingDropLng, jsonMode: true);
            }

            // ── Standard form-post login ──────────────────────────────────────
            return _HandleLogin(model, pendingPickup, pendingDest,
                pendingPickupLat, pendingPickupLng, pendingDropLat, pendingDropLng, jsonMode: false);
        }

        private IActionResult _HandleLogin(
            LoginViewModel model,
            string? pendingPickup, string? pendingDest,
            double? pendingPickupLat, double? pendingPickupLng,
            double? pendingDropLat, double? pendingDropLng,
            bool jsonMode)
        {
            if (string.IsNullOrWhiteSpace(model.Email) || string.IsNullOrWhiteSpace(model.Password))
            {
                if (jsonMode) return Json(new { success = false, message = "Email and password are required." });
                ModelState.AddModelError("", "Email and password are required.");
                return View("Login", model);
            }

            if (model.Role == "Passenger")
            {
                var candidate = _context.Users.FirstOrDefault(u => u.Email == model.Email);
                var user = (candidate != null && _passwordHashService.Verify(model.Password, candidate.Password ?? "")) ? candidate : null;

                if (user != null)
                {
                    if (user.Role == "Admin")
                    {
                        HttpContext.Session.SetInt32("Adm_UserId", user.User_ID);
                        HttpContext.Session.SetString("Adm_UserEmail", user.Email!);
                        HttpContext.Session.SetString("Adm_UserName", user.Name!);
                        if (jsonMode) return Json(new { success = true, redirectUrl = "/Admin/Dashboard", token = Guid.NewGuid().ToString("N") });
                        return RedirectToAction("Dashboard", "Admin");
                    }

                    HttpContext.Session.SetInt32("Pass_UserId", user.User_ID);
                    HttpContext.Session.SetString("Pass_UserEmail", user.Email!);
                    HttpContext.Session.SetString("Pass_UserName", user.Name!);

                    if (!string.IsNullOrWhiteSpace(pendingPickup))    TempData["PendingPickup"]    = pendingPickup;
                    if (!string.IsNullOrWhiteSpace(pendingDest))      TempData["PendingDest"]      = pendingDest;
                    if (pendingPickupLat.HasValue) TempData["PendingPickupLat"] = pendingPickupLat.Value.ToString();
                    if (pendingPickupLng.HasValue) TempData["PendingPickupLng"] = pendingPickupLng.Value.ToString();
                    if (pendingDropLat.HasValue)   TempData["PendingDropLat"]   = pendingDropLat.Value.ToString();
                    if (pendingDropLng.HasValue)   TempData["PendingDropLng"]   = pendingDropLng.Value.ToString();

                    if (jsonMode) return Json(new { success = true, redirectUrl = "/User/Dashboard", token = Guid.NewGuid().ToString("N") });
                    return RedirectToAction("Dashboard", "User");
                }

                // Wrong role: credentials match a driver account
                var driverAsPassenger = _context.Drivers.FirstOrDefault(d => d.Email == model.Email);
                if (driverAsPassenger != null && _passwordHashService.Verify(model.Password, driverAsPassenger.Password ?? ""))
                {
                    var roleMsg = "This is a driver account. Please login as Driver.";
                    if (jsonMode) return Json(new { success = false, message = roleMsg });
                    ModelState.AddModelError("", roleMsg);
                    return View("Login", model);
                }
            }
            else if (model.Role == "Driver")
            {
                var candidateDriver = _context.Drivers.FirstOrDefault(d => d.Email == model.Email);
                var driver = (candidateDriver != null && _passwordHashService.Verify(model.Password, candidateDriver.Password ?? "")) ? candidateDriver : null;

                if (driver != null)
                {
                    if (driver.IsVerified == "Pending")
                    {
                        var msg = "Your account is pending admin approval. Please wait.";
                        if (jsonMode) return Json(new { success = false, message = msg });
                        ModelState.AddModelError("", msg);
                        return View("Login", model);
                    }
                    if (driver.IsVerified == "Rejected" || driver.AccountStatus == "Inactive")
                    {
                        var msg = "Your account has been rejected or deactivated. Contact support.";
                        if (jsonMode) return Json(new { success = false, message = msg });
                        ModelState.AddModelError("", msg);
                        return View("Login", model);
                    }

                    HttpContext.Session.SetInt32("Drv_DriverId", driver.DriverId);
                    HttpContext.Session.SetString("Drv_DriverName", driver.Name!);
                    HttpContext.Session.SetString("Drv_UserEmail", driver.Email!);

                    if (jsonMode) return Json(new { success = true, redirectUrl = "/Driver/Dashboard", token = Guid.NewGuid().ToString("N") });
                    return RedirectToAction("Dashboard", "Driver");
                }

                // Wrong role: credentials match a passenger account
                var passengerAsDriver = _context.Users.FirstOrDefault(u => u.Email == model.Email);
                if (passengerAsDriver != null && _passwordHashService.Verify(model.Password, passengerAsDriver.Password ?? ""))
                {
                    var roleMsg = "This is a passenger account. Please login as Passenger.";
                    if (jsonMode) return Json(new { success = false, message = roleMsg });
                    ModelState.AddModelError("", roleMsg);
                    return View("Login", model);
                }
            }

            var errorMsg = "Invalid Email or Password";
            if (jsonMode) return Json(new { success = false, message = errorMsg });
            ModelState.AddModelError("", errorMsg);
            return View("Login", model);
        }

        // --- LOGOUT ---
        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            return RedirectToAction("Login");
        }

        // --- FORGOT PASSWORD ---
        [HttpGet]
        public IActionResult ForgotPassword() => View();

        [HttpPost]
        public async Task<IActionResult> ForgotPassword(string email)
        {
            if (string.IsNullOrWhiteSpace(email))
            {
                ModelState.AddModelError("", "Please enter your email address.");
                return View();
            }

            var user   = _context.Users.FirstOrDefault(u => u.Email == email);
            var driver = _context.Drivers.FirstOrDefault(d => d.Email == email);

            if (user != null || driver != null)
            {
                // Enforce 3-token cap
                int userId   = user?.User_ID ?? 0;
                int driverId = driver?.DriverId ?? 0;
                int activeCount = _context.PasswordResetTokens.Count(t =>
                    ((userId > 0 && t.UserId == userId) || (driverId > 0 && t.DriverId == driverId))
                    && !t.IsUsed && t.ExpiresAt > DateTime.UtcNow);

                if (activeCount >= 3)
                {
                    ModelState.AddModelError("", "Too many pending reset requests. Please check your inbox or wait for them to expire.");
                    return View();
                }

                var token = new PasswordResetToken
                {
                    Token     = Guid.NewGuid(),
                    UserId    = user?.User_ID,
                    DriverId  = driver?.DriverId,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(30),
                    IsUsed    = false
                };
                _context.PasswordResetTokens.Add(token);
                _context.SaveChanges();

                var baseUrl  = $"{Request.Scheme}://{Request.Host}";
                var resetUrl = $"{baseUrl}/Account/ResetPassword?token={token.Token}";
                var subject  = "SmartRide – Password Reset Request";
                var body     = $"<p>Click <a href='{resetUrl}'>here</a> to reset your SmartRide password.</p><p>This link expires in 30 minutes.</p>";

                await _smtpService.SendAsync(email, subject, body);
            }

            return View("ForgotPasswordConfirmation");
        }

        // --- RESET PASSWORD ---
        [HttpGet]
        public IActionResult ResetPassword(string token)
        {
            if (!Guid.TryParse(token, out var guid))
                return View("ResetPasswordInvalid");

            var record = _context.PasswordResetTokens
                .FirstOrDefault(t => t.Token == guid);

            if (record == null || record.IsUsed || record.ExpiresAt <= DateTime.UtcNow)
                return View("ResetPasswordInvalid");

            ViewBag.Token = token;
            return View();
        }

        [HttpPost]
        public IActionResult ResetPassword(string token, string newPassword, string confirmPassword)
        {
            if (!Guid.TryParse(token, out var guid))
                return View("ResetPasswordInvalid");

            var record = _context.PasswordResetTokens
                .Include(t => t.User)
                .Include(t => t.Driver)
                .FirstOrDefault(t => t.Token == guid);

            if (record == null || record.IsUsed || record.ExpiresAt <= DateTime.UtcNow)
                return View("ResetPasswordInvalid");

            if (newPassword != confirmPassword)
            {
                ModelState.AddModelError("", "Passwords do not match.");
                ViewBag.Token = token;
                return View();
            }

            if (newPassword.Length < 8)
            {
                ModelState.AddModelError("", "Password must be at least 8 characters.");
                ViewBag.Token = token;
                return View();
            }

            var hashed = _passwordHashService.Hash(newPassword);
            if (record.UserId.HasValue && record.User != null)
                record.User.Password = hashed;
            else if (record.DriverId.HasValue && record.Driver != null)
                record.Driver.Password = hashed;

            record.IsUsed = true;
            _context.SaveChanges();

            TempData["SuccessMessage"] = "Password reset successfully. Please log in.";
            return RedirectToAction("Login");
        }
    }
}

public class JsonLoginDto
{
    public string? Email           { get; set; }
    public string? Password        { get; set; }
    public string? Role            { get; set; }
    public string? PendingPickup   { get; set; }
    public string? PendingDest     { get; set; }
    public double? PendingPickupLat { get; set; }
    public double? PendingPickupLng { get; set; }
    public double? PendingDropLat  { get; set; }
    public double? PendingDropLng  { get; set; }
}

// ── DTOs for email OTP ────────────────────────────────────────────────────────
public class SendOtpRequest
{
    public string? Email   { get; set; }
    public string? Purpose { get; set; } // "register_pass" | "register_driver"
}

public class VerifyOtpRequest
{
    public string? Code { get; set; }
}