# Design Document: Admin & Account Features

## Overview

This feature adds three independently deliverable capabilities to the SmartRide ASP.NET Core MVC application:

1. **Forgot Password** — token-based password reset via SMTP email, BCrypt hashing on reset, and lazy BCrypt migration on login (plain-text fallback for accounts not yet reset).
2. **SOS Real-time Admin Notifications** — the Admin SignalR group in `TripHub` receives instant `SosAlert` broadcasts when any SOS is triggered; a badge tracks unacknowledged events; a dedicated SOS dashboard allows acknowledgement.
3. **Admin: View & Remove Ratings** — the Admin can list all `TripRating` records and permanently delete any entry, with automatic `AverageRating` recalculation (floor of 4.5 when no ratings remain).

All three sub-features share the same controller/service layer, use the existing `ApplicationDbContext` / EF Core stack, and are styled as server-rendered Razor MVC pages consistent with the existing admin views.

---

## Architecture

```
┌─────────────────────────────────────────────────────────────────────┐
│  Browser                                                            │
│                                                                     │
│  AccountController views         AdminController views             │
│  ForgotPassword / ResetPassword  SosDashboard / Ratings            │
│  Login (BCrypt fallback)                                            │
└────────────────────┬────────────────────────┬───────────────────────┘
                     │ HTTP                   │ HTTP + SignalR
┌────────────────────▼────────────────────────▼───────────────────────┐
│  ASP.NET Core MVC (net10.0)                                         │
│                                                                     │
│  AccountController          AdminController         TripHub         │
│  ├ ForgotPassword GET/POST  ├ SosDashboard GET      ├ JoinAdminGroup │
│  └ ResetPassword  GET/POST  ├ AcknowledgeSos POST   ├ LeaveAdminGroup│
│                             ├ Ratings GET            └ BroadcastSos  │
│  ISmtpService               └ DeleteRating POST                     │
│  IPasswordHashService                                               │
│                                                                     │
│  ApplicationDbContext (EF Core / SQL Server Express)                │
│  Users · Drivers · Trips · Payments · TripRatings (existing)        │
│  PasswordResetTokens (NEW)  ·  SosEvents (from SOS spec)           │
└─────────────────────────────────────────────────────────────────────┘
```

### Component Responsibilities

| Component | Responsibility |
|---|---|
| `AccountController` | Forgot-password pages, reset-password pages, login (BCrypt + fallback) |
| `AdminController` | SOS dashboard, ratings list, delete rating |
| `TripHub` | `JoinAdminGroup`, `LeaveAdminGroup`, `BroadcastSosAlert` |
| `ISmtpService` / `SmtpService` | Sends reset emails; reads config from `Smtp:*` |
| `IPasswordHashService` / `BCryptHashService` | Wraps `BCrypt.Net-Next`; hash and verify |
| `PasswordResetTokens` (new EF table) | Stores GUID tokens with expiry and IsUsed flag |

---

## Sequence Diagrams

### Forgot Password Flow

```
Passenger/Driver Browser          AccountController          SmtpService        DB
        │                                │                        │               │
        │  GET /Account/ForgotPassword   │                        │               │
        │───────────────────────────────►│                        │               │
        │◄───────────────────────────────│ ForgotPassword.cshtml  │               │
        │                                │                        │               │
        │  POST email                    │                        │               │
        │───────────────────────────────►│                        │               │
        │                                │ Lookup user/driver     │               │
        │                                │──────────────────────────────────────►│
        │                                │◄──────────────────────────────────────│
        │                                │ Generate GUID token                   │
        │                                │ Insert PasswordResetToken ────────────►│
        │                                │◄──────────────────────────────────────│
        │                                │ SendResetEmail(email,token)            │
        │                                │───────────────────────►│              │
        │                                │◄───────────────────────│              │
        │◄───────────────────────────────│ "Check your inbox"     │               │
```

### Reset Password Flow

```
Browser                  AccountController            DB
  │                             │                      │
  │  GET /ResetPassword?token=X │                      │
  │────────────────────────────►│                      │
  │                             │ Validate token ──────►│
  │                             │◄──────────────────────│
  │◄────────────────────────────│ ResetPassword.cshtml  │
  │                             │                      │
  │  POST newPassword+confirm   │                      │
  │────────────────────────────►│                      │
  │                             │ BCrypt.HashPassword   │
  │                             │ UPDATE User.Password ►│
  │                             │ SET token.IsUsed=true►│
  │◄────────────────────────────│ Redirect Login        │
```

### SOS Admin Notification Flow

```
SOS Trigger (any controller)    TripHub        Admin Browser
        │                          │                │
        │  BroadcastSosAlert(data) │                │
        │─────────────────────────►│                │
        │                          │ SosAlert event │
        │                          │───────────────►│
        │                          │                │ Increment badge
        │                          │                │ Prepend row to dashboard
```

---

## Data Models

### New: PasswordResetToken

```csharp
public class PasswordResetToken
{
    [Key]
    public int Id { get; set; }

    [Required]
    public Guid Token { get; set; } = Guid.NewGuid();

    // Exactly one of these is non-null
    public int? UserId { get; set; }
    [ForeignKey(nameof(UserId))]
    public UserModel? User { get; set; }

    public int? DriverId { get; set; }
    [ForeignKey(nameof(DriverId))]
    public DriverViewModel? Driver { get; set; }

    public DateTime ExpiresAt { get; set; }   // UTC
    public bool IsUsed { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

**Constraints**:
- `Token` is globally unique (unique index).
- Exactly one of `UserId` / `DriverId` is populated per row; a CHECK constraint enforces this in the migration.
- `ExpiresAt = CreatedAt + 30 minutes` at creation time.

### Existing: TripRating (from payment-and-rating spec — confirmed here)

```csharp
public class TripRating
{
    [Key]
    public int Rating_ID { get; set; }
    public int Trip_ID { get; set; }
    public int Passenger_ID { get; set; }   // FK → UserModel.User_ID
    public int Driver_ID { get; set; }      // FK → DriverViewModel.DriverId
    [Range(1, 5)]
    public int Stars { get; set; }
    [MaxLength(500)]
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

### Existing: SosEvent (from SOS Emergency Feature spec — referenced here)

```csharp
public class SosEvent
{
    [Key]
    public int SosEvent_ID { get; set; }
    public int Trip_ID { get; set; }
    public string TriggerType { get; set; } = ""; // "RouteDeviation" | "ManualSOS"
    public DateTime ActivationTimestamp { get; set; }
    public double DriverLatitude { get; set; }
    public double DriverLongitude { get; set; }
    public string ResolutionStatus { get; set; } = "Active"; // "Active" | "Acknowledged"
    public DateTime? ResolutionTimestamp { get; set; }
}
```

### ApplicationDbContext additions

```csharp
// Add to ApplicationDbContext:
public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
public DbSet<TripRating> TripRatings { get; set; }    // if not already present
public DbSet<SosEvent> SosEvents { get; set; }         // if not already present
```

### Database Schema Changes Summary

| Table | Change |
|---|---|
| `PasswordResetTokens` | New table per model above |
| `TripRatings` | Ensure present (added by payment-and-rating spec or this migration) |
| `SosEvents` | Ensure present (added by SOS Emergency Feature spec or this migration) |
| `Users` | No structural change |
| `Drivers` | No structural change (AverageRating already exists) |

---

## API Endpoints

### AccountController (new/modified endpoints)

| Method | Route | Auth | Description |
|--------|-------|------|-------------|
| `GET`  | `/Account/ForgotPassword` | None | Display forgot-password form |
| `POST` | `/Account/ForgotPassword` | None | Generate token, send email |
| `GET`  | `/Account/ResetPassword?token={guid}` | Token | Display reset form (if token valid) |
| `POST` | `/Account/ResetPassword` | Token | Hash password, consume token, redirect |
| `POST` | `/Account/Login` | None | Modified: BCrypt + plain-text fallback |

### AdminController (new endpoints)

| Method | Route | Auth | Description |
|--------|-------|------|-------------|
| `GET`  | `/Admin/SosDashboard` | Admin session | List all SosEvents descending |
| `POST` | `/Admin/AcknowledgeSos/{id}` | Admin session | Mark SosEvent Acknowledged |
| `GET`  | `/Admin/Ratings` | Admin session | List all TripRatings descending |
| `POST` | `/Admin/DeleteRating/{id}` | Admin session | Delete rating + recalculate average |

### TripHub (new methods)

| Method | Direction | Description |
|--------|-----------|-------------|
| `JoinAdminGroup()` | Client → Server | Add connection to `"Admin"` group |
| `LeaveAdminGroup()` | Client → Server | Remove connection from `"Admin"` group |
| `BroadcastSosAlert(payload)` | Client → Server (or server-side invoke) | Send `SosAlert` to all `"Admin"` group members |

`BroadcastSosAlert` payload shape:
```json
{
  "tripId": 42,
  "passengerId": 7,
  "passengerName": "Alice",
  "driverId": 3,
  "driverName": "Bob",
  "driverPhone": "9876543210",
  "vehicleNo": "MH12AB1234",
  "latitude": 18.5204,
  "longitude": 73.8567,
  "triggeredAt": "2025-07-01T10:30:00Z"
}
```

---

## Component Interfaces

### ISmtpService

```csharp
public interface ISmtpService
{
    /// <summary>
    /// Sends an email. Returns false (and logs) if SMTP is not configured or sending fails.
    /// Never throws to the caller.
    /// </summary>
    Task<bool> SendAsync(string toAddress, string subject, string htmlBody);
}
```

### IPasswordHashService

```csharp
public interface IPasswordHashService
{
    /// <summary>Hashes a plain-text password using BCrypt (work factor 12).</summary>
    string Hash(string plainText);

    /// <summary>
    /// Returns true if the submitted password matches the stored value.
    /// Tries BCrypt.Verify first; if stored value is not a BCrypt hash (does not
    /// start with $2a$, $2b$, or $2y$) falls back to plain-text equality.
    /// </summary>
    bool Verify(string submitted, string stored);

    /// <summary>
    /// Returns true if the stored value looks like a BCrypt hash
    /// (starts with $2a$, $2b$, or $2y$).
    /// </summary>
    bool IsBCryptHash(string stored);
}
```

### SmtpSettings (bound from appsettings.json)

```csharp
public class SmtpSettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public bool UseSsl { get; set; } = false;
}
```

Registered in `Program.cs`:
```csharp
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddScoped<ISmtpService, SmtpService>();
builder.Services.AddSingleton<IPasswordHashService, BCryptHashService>();
```

---

## Algorithmic Pseudocode

### Algorithm 1: ForgotPassword — Token Generation

```pascal
ALGORITHM ForgotPassword(email, dbContext, smtpService, baseUrl)
INPUT:  email      : string
        dbContext  : ApplicationDbContext
        smtpService: ISmtpService
        baseUrl    : string  (e.g. "https://smartride.example.com")
OUTPUT: HTTP response (always same success message)

BEGIN
    user   ← dbContext.Users.FirstOrDefault(u => u.Email = email)
    driver ← dbContext.Drivers.FirstOrDefault(d => d.Email = email)

    IF user = null AND driver = null THEN
        // No disclosure — fall through to show same success message
        RETURN View("ForgotPasswordConfirmation")
    END IF

    // Enforce 3-token cap
    activeCount ← dbContext.PasswordResetTokens
                    .Count(t => ((userId != null AND t.UserId = user?.User_ID)
                              OR (driverId != null AND t.DriverId = driver?.DriverId))
                             AND t.IsUsed = false
                             AND t.ExpiresAt > UtcNow)

    IF activeCount >= 3 THEN
        RETURN View("ForgotPassword") with error "Too many pending reset requests"
    END IF

    token ← new PasswordResetToken {
        Token     = Guid.NewGuid(),
        UserId    = user?.User_ID,
        DriverId  = driver?.DriverId,
        ExpiresAt = UtcNow + 30 minutes,
        IsUsed    = false
    }
    dbContext.PasswordResetTokens.Add(token)
    dbContext.SaveChanges()

    resetUrl  ← baseUrl + "/Account/ResetPassword?token=" + token.Token.ToString()
    maskedTo  ← "***@" + email.Split('@')[1]
    subject   ← "SmartRide Password Reset"
    body      ← "<p>Click <a href='" + resetUrl + "'>here</a> to reset your password.</p>"
              + "<p>Link expires in 30 minutes.</p>"

    ok ← AWAIT smtpService.SendAsync(email, subject, body)
    IF NOT ok THEN
        LOG Warning "Failed to send reset email to " + maskedTo
        // Do not change response — caller still sees success
    END IF

    RETURN View("ForgotPasswordConfirmation")
END
```

**Preconditions**: `email` is a non-null, non-empty string (validated client/server-side).

**Postconditions**:
- If email matched a user/driver: a `PasswordResetToken` row exists with `IsUsed=false` and `ExpiresAt = UtcNow+30m`.
- Response is identical whether or not the email was found (no enumeration).
- At most 3 active tokens exist per account at any moment.

### Algorithm 2: ResetPassword — Token Validation and Password Update

```pascal
ALGORITHM ResetPassword(tokenGuid, newPassword, confirmPassword, dbContext, hashService)
INPUT:  tokenGuid       : Guid
        newPassword     : string
        confirmPassword : string
        dbContext       : ApplicationDbContext
        hashService     : IPasswordHashService
OUTPUT: HTTP response

BEGIN
    // Validate token
    record ← dbContext.PasswordResetTokens
               .Include(t => t.User)
               .Include(t => t.Driver)
               .FirstOrDefault(t => t.Token = tokenGuid)

    IF record = null OR record.IsUsed = true OR record.ExpiresAt <= UtcNow THEN
        RETURN View("ResetPasswordInvalid") with message "Link is invalid or has expired"
    END IF

    // Validate passwords
    IF newPassword ≠ confirmPassword THEN
        RETURN View("ResetPassword") with error "Passwords do not match"
    END IF

    IF newPassword.Length < 8 THEN
        RETURN View("ResetPassword") with error "Password must be at least 8 characters"
    END IF

    // Hash and persist
    hashed ← hashService.Hash(newPassword)

    IF record.UserId ≠ null THEN
        record.User!.Password ← hashed
    ELSE
        record.Driver!.Password ← hashed
    END IF

    record.IsUsed ← true
    dbContext.SaveChanges()

    RETURN RedirectToAction("Login") with success "Password reset. Please log in."
END
```

**Preconditions**: `tokenGuid` is parsed from query string before calling (return 400 on parse failure).

**Postconditions**:
- Stored password is a valid BCrypt hash (`$2b$12$…`).
- `PasswordResetToken.IsUsed = true` — cannot be reused.
- Plain-text password is never persisted.

### Algorithm 3: Login — BCrypt + Plain-Text Fallback

```pascal
ALGORITHM VerifyPassword(submitted, stored, hashService)
INPUT:  submitted  : string
        stored     : string
        hashService: IPasswordHashService
OUTPUT: bool

BEGIN
    IF hashService.IsBCryptHash(stored) THEN
        RETURN BCrypt.Verify(submitted, stored)
        // Plain-text comparison NEVER executed for BCrypt-hashed values
    ELSE
        RETURN submitted = stored
    END IF
END

ALGORITHM LoginPassenger(email, password, dbContext, hashService)
BEGIN
    user ← dbContext.Users.FirstOrDefault(u => u.Email = email)
    IF user = null THEN RETURN false END IF
    RETURN VerifyPassword(password, user.Password, hashService)
END

ALGORITHM LoginDriver(email, password, dbContext, hashService)
BEGIN
    driver ← dbContext.Drivers.FirstOrDefault(d => d.Email = email)
    IF driver = null THEN RETURN false END IF
    RETURN VerifyPassword(password, driver.Password, hashService)
END
```

**IsBCryptHash** predicate:
```csharp
bool IsBCryptHash(string stored) =>
    stored != null &&
    (stored.StartsWith("$2a$") || stored.StartsWith("$2b$") || stored.StartsWith("$2y$"));
```

**Postconditions**:
- A plain-text password is **never** mutated (no auto-rehash on login).
- A BCrypt-hashed password is **never** compared as plain text.

### Algorithm 4: BroadcastSosAlert (TripHub)

```pascal
ALGORITHM BroadcastSosAlert(payload, hubContext)
INPUT:  payload    : SosAlertPayload (see interface above)
        hubContext : IHubContext<TripHub>
OUTPUT: (void — sends to Admin_Group)

BEGIN
    AWAIT hubContext.Clients.Group("Admin").SendAsync("SosAlert", payload)
END
```

Can be called:
1. Directly from the SOS activation path in any controller via `IHubContext<TripHub>`.
2. As a Hub method invocable from a trusted server-side client (not from the public browser).

The `TripHub` method signature:
```csharp
public async Task BroadcastSosAlert(SosAlertPayload payload)
{
    await Clients.Group("Admin").SendAsync("SosAlert", payload);
}
```

### Algorithm 5: AcknowledgeSos

```pascal
ALGORITHM AcknowledgeSos(sosEventId, dbContext, hubContext)
INPUT:  sosEventId : int
        dbContext  : ApplicationDbContext
        hubContext : IHubContext<TripHub>
OUTPUT: HTTP response

BEGIN
    event ← dbContext.SosEvents.Find(sosEventId)

    IF event = null THEN
        RETURN HTTP 404 "SOS event not found"
    END IF

    IF event.ResolutionStatus = "Acknowledged" THEN
        RETURN HTTP 400 "Event already acknowledged"
    END IF

    event.ResolutionStatus    ← "Acknowledged"
    event.ResolutionTimestamp ← UtcNow
    dbContext.SaveChanges()

    // Decrement admin badge count for all connected admin clients
    newCount ← dbContext.SosEvents.Count(e => e.ResolutionStatus = "Active")
    AWAIT hubContext.Clients.Group("Admin")
        .SendAsync("SosBadgeUpdate", new { count: newCount })

    RETURN RedirectToAction("SosDashboard") with success
END
```

**Postconditions**:
- `SosEvent.ResolutionStatus = "Acknowledged"` exactly once.
- All connected admin clients receive updated badge count.

### Algorithm 6: DeleteRating — AverageRating Recalculation

```pascal
ALGORITHM DeleteRating(ratingId, dbContext)
INPUT:  ratingId  : int
        dbContext : ApplicationDbContext
OUTPUT: HTTP response

BEGIN
    rating ← dbContext.TripRatings.Find(ratingId)

    IF rating = null THEN
        RETURN HTTP 404 "Rating not found"
    END IF

    driverId ← rating.Driver_ID
    dbContext.TripRatings.Remove(rating)
    dbContext.SaveChanges()

    // Recalculate average
    remaining ← dbContext.TripRatings
                    .Where(r => r.Driver_ID = driverId)
                    .Select(r => r.Stars)
                    .ToList()

    driver ← dbContext.Drivers.Find(driverId)
    IF driver ≠ null THEN
        IF remaining.Count = 0 THEN
            driver.AverageRating ← 4.5
        ELSE
            driver.AverageRating ← Math.Round(remaining.Average(), 2)
        END IF
        dbContext.SaveChanges()
    END IF

    newAvg ← driver?.AverageRating ?? 4.5
    RETURN RedirectToAction("Ratings")
        with success "Rating removed. Driver's new average: " + newAvg
END
```

**Preconditions**: Admin is authenticated (checked via `IsAdmin()`).

**Postconditions**:
- The deleted `TripRating` row no longer exists in the database.
- `DriverViewModel.AverageRating = Round(AVG(remaining stars), 2)` or `4.5` if no ratings remain.
- The operation is permanent — no soft-delete flag.

---

## Views (Razor MVC)

All new views follow the existing admin layout (`_Layout.cshtml`) and Bootstrap styling.

| View | Route | Description |
|---|---|---|
| `Views/Account/ForgotPassword.cshtml` | `/Account/ForgotPassword` | Email input form |
| `Views/Account/ForgotPasswordConfirmation.cshtml` | (rendered after POST) | "Check your inbox" |
| `Views/Account/ResetPassword.cshtml` | `/Account/ResetPassword?token=…` | New password + confirm |
| `Views/Account/ResetPasswordInvalid.cshtml` | (rendered on invalid token) | Error page |
| `Views/Admin/SosDashboard.cshtml` | `/Admin/SosDashboard` | SosEvent list + acknowledge |
| `Views/Admin/Ratings.cshtml` | `/Admin/Ratings` | TripRating list + delete |

### Admin Navigation Badge

The admin layout (`_Layout.cshtml`) includes a SignalR-connected badge:

```html
<span id="sos-badge" class="badge bg-danger">@ViewBag.ActiveSosCount</span>
```

Client-side JavaScript listens for `SosAlert` (increment) and `SosBadgeUpdate` (set to exact count):

```javascript
connection.on("SosAlert", () => {
    const badge = document.getElementById("sos-badge");
    badge.textContent = parseInt(badge.textContent || "0") + 1;
});

connection.on("SosBadgeUpdate", (data) => {
    document.getElementById("sos-badge").textContent = data.count;
});
```

---

## Error Handling

### SMTP Failure on Password Reset Request
**Condition**: `SmtpService.SendAsync` throws (unreachable host, auth failure, timeout).
**Response**: Exception is caught inside `SmtpService`; method returns `false`. `AccountController` logs the masked address and returns the same "Check your inbox" view. No unhandled exception surfaces to the user.
**Recovery**: User retries. Admin can check the application log for the masked address to diagnose config issues.

### Invalid / Expired Reset Token
**Condition**: User follows an old link or token has `IsUsed = true`.
**Response**: `ResetPasswordInvalid.cshtml` shown with message "This link is invalid or has expired. Request a new one."
**Recovery**: User returns to ForgotPassword page to request a fresh token.

### Password Mismatch / Too Short
**Condition**: Form validation failure on ResetPassword POST.
**Response**: Form re-rendered with inline error; token is NOT consumed; password is NOT changed.
**Recovery**: User corrects input and re-submits (same token is still valid if not expired).

### Token Rate-Limit Exceeded
**Condition**: 3 active tokens already exist for the requested email.
**Response**: ForgotPassword page re-rendered with error "Too many pending requests. Please check your inbox or wait for them to expire."
**Recovery**: User checks email or waits 30 minutes for tokens to expire.

### SOS Acknowledge — Already Acknowledged
**Condition**: Admin clicks Acknowledge on a row already acknowledged (e.g., two tabs open).
**Response**: HTTP 400 returned; dashboard shows toast "This event has already been acknowledged."
**Recovery**: No action needed; page reflects current state.

### Rating Delete — Not Found
**Condition**: Rating was already deleted (concurrent admin sessions) or invalid ID in URL.
**Response**: HTTP 404; redirect to Ratings list with error message.
**Recovery**: Ratings list reloads with current state.

### BCrypt Library Exception
**Condition**: `BCrypt.Net.BCrypt.Verify` throws for a malformed hash string.
**Response**: `BCryptHashService.Verify` wraps the call in try/catch; on exception treats it as `false` (auth fails). No unhandled exception.
**Recovery**: User must reset their password via the Forgot Password flow to get a valid BCrypt hash stored.

---

## Security Considerations

- **No email enumeration**: ForgotPassword always returns the same success view regardless of whether the email is registered (Requirements 1.3).
- **Token secrecy**: GUID tokens are cryptographically random (128-bit entropy). Tokens are stored in the database, not in cookies or URL-accessible session state.
- **Single-use tokens**: `IsUsed = true` after first valid consumption; subsequent use is rejected.
- **BCrypt work factor 12**: Suitable for the current user scale. Resistant to GPU brute-force.
- **No plain-text comparison for hashed passwords**: `IsBCryptHash` check prevents the fallback branch from running on hashed accounts (Requirement 3.4).
- **Masked email in logs**: All-characters-before-`@` replaced with `***` before logging (Requirement 1.6).
- **Admin-only endpoints**: `IsAdmin()` helper checks session + DB role on every admin action; unauthenticated requests are redirected to Login.
- **SMTP credentials in config only**: `Smtp:Password` should be stored in environment variables or `appsettings.Development.json` (excluded from source control) in production.
- **SOS payload trust**: `BroadcastSosAlert` is invoked server-side via `IHubContext<TripHub>`, not via a public client message — prevents clients from fabricating SOS alerts.
- **Rating delete is POST-only**: Prevents CSRF via GET; a confirmation dialog is shown in the Razor view before form submission.

---

## Performance Considerations

- **AverageRating recalculation**: `AVG(Stars)` over `TripRatings WHERE Driver_ID = X` is a single aggregate SQL query; fast at typical driver scale (hundreds of ratings). An index on `TripRatings(Driver_ID)` is included in the migration.
- **Active token count query**: The 3-token cap check is a `COUNT` query filtered by `UserId`/`DriverId` and `IsUsed = false` — indexed via the FK columns.
- **SOS dashboard query**: `SosEvents ORDER BY ActivationTimestamp DESC` — add an index on `ActivationTimestamp` in the migration.
- **BCrypt.Verify**: ~100 ms per call at work factor 12 — acceptable for login; does not affect read-only pages.
- **SMTP send is async**: `SmtpService.SendAsync` uses `SmtpClient.SendMailAsync`; the ForgotPassword POST awaits it but does not block the thread pool. The 10-second requirement (Requirement 1.2) is met for normal SMTP hosts.
- **Ratings list**: Full table scan on `TripRatings ORDER BY CreatedAt DESC`. Add index on `CreatedAt`. Pagination can be added in a future iteration; the MVP renders all records.

---

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

**Property Reflection**: After prework analysis, the following consolidations were made:
- Requirements 3.1 and 3.2 (BCrypt fallback for passengers vs. drivers) are unified into a single property over both account types.
- Requirements 3.3 and 3.4 (no auto-rehash; no plain-text for hashed accounts) are unified into one "stored value unchanged" property.
- Requirements 8.2 and 8.3 (average recalculation and reset to 4.5) are captured in a single property whose formula handles the empty-list case.
- Requirements 6.1 and 6.2 (SOS dashboard fields and ordering) are combined into one field-presence property; ordering is a separate property.

---

### Property 1: Token creation fields are correct

*For any* valid registered email address, calling `ForgotPassword` (when fewer than 3 active tokens already exist) must produce exactly one new `PasswordResetToken` row where `IsUsed = false`, `ExpiresAt` is between 29 and 31 minutes after the call's UTC time, and exactly one of `UserId` / `DriverId` is populated (matching the account that owns that email).

**Validates: Requirements 1.2**

---

### Property 2: Token rate-limit enforcement

*For any* email address that already has exactly 3 active (unused, non-expired) `PasswordResetToken` records, submitting a new ForgotPassword request must return an error response and must not insert a fourth token record.

**Validates: Requirements 1.7**

---

### Property 3: Reset email URL format

*For any* generated `PasswordResetToken` GUID, the body of the email sent by `SmtpService` must contain a URL that matches the pattern `{BaseUrl}/Account/ResetPassword?token={guid}` exactly, where `{guid}` is the string representation of the token.

**Validates: Requirements 1.5**

---

### Property 4: Short password rejection

*For any* string `p` with `p.Length < 8`, submitting `p` as the new password on the ResetPassword form must return a validation error, must not modify the stored password, and must not set `PasswordResetToken.IsUsed = true`.

**Validates: Requirements 2.5**

---

### Property 5: Password reset round-trip (BCrypt)

*For any* valid password string `p` with `p.Length >= 8`, after a successful `ResetPassword` call the stored password field must be a valid BCrypt hash such that `BCrypt.Verify(p, storedHash)` returns `true`, and the token must have `IsUsed = true`.

**Validates: Requirements 2.3**

---

### Property 6: Login BCrypt/plain-text fallback correctness

*For any* account (Passenger or Driver) and any stored password value `s`:
- If `s` starts with `$2a$`, `$2b$`, or `$2y$` (a valid BCrypt hash), then `VerifyPassword(submitted, s)` must return `true` if and only if `BCrypt.Verify(submitted, s)` returns `true`, and the plain-text branch must never execute.
- If `s` does not start with any of those prefixes, then `VerifyPassword(submitted, s)` must return `true` if and only if `submitted == s` (exact string equality).

**Validates: Requirements 3.1, 3.2, 3.4**

---

### Property 7: No auto-rehash on plain-text fallback login

*For any* account whose stored password is a plain-text string (does not begin with a BCrypt prefix), after a successful login via the plain-text fallback the stored password value in the database must remain unchanged (not rehashed).

**Validates: Requirements 3.3**

---

### Property 8: BroadcastSosAlert payload completeness

*For any* SOS activation event, the `SosAlert` SignalR message delivered to the `"Admin"` group must contain all of the following fields with non-null values: `tripId`, `passengerId`, `passengerName`, `driverId`, `driverName`, `driverPhone`, `vehicleNo`, `latitude`, `longitude`, and `triggeredAt`.

**Validates: Requirements 4.5, 5.1**

---

### Property 9: SOS dashboard sort order

*For any* set of `SosEvent` records in the database, the list returned by `GET /Admin/SosDashboard` must be ordered by `ActivationTimestamp` descending (most recent first), with no gaps or duplicates.

**Validates: Requirements 6.1**

---

### Property 10: SOS dashboard row field completeness

*For any* `SosEvent` record, the rendered row on the SOS dashboard must display all of: trip ID, passenger name, driver name, trigger type, formatted activation timestamp, and resolution status.

**Validates: Requirements 6.2**

---

### Property 11: SOS acknowledge state transition

*For any* `SosEvent` with `ResolutionStatus = "Active"`, after the Admin calls `AcknowledgeSos` the record's `ResolutionStatus` must equal `"Acknowledged"`, and the count of Active events broadcast via `SosBadgeUpdate` must equal the previous count minus one.

**Validates: Requirements 6.3**

---

### Property 12: Admin badge pre-population correctness

*For any* database state with `N` `SosEvent` records where `ResolutionStatus = "Active"`, the Unacknowledged_Count badge rendered by the admin layout must equal `N`.

**Validates: Requirements 6.5**

---

### Property 13: Ratings list field completeness

*For any* `TripRating` record, the rendered row on the Admin Ratings page must display: passenger name (resolved from `UserModel`), driver name (resolved from `DriverViewModel`), star count, comment text (empty string if null), and `CreatedAt` formatted as local server time.

**Validates: Requirements 7.2**

---

### Property 14: Ratings list sort order

*For any* set of `TripRating` records, the list returned by `GET /Admin/Ratings` must be ordered by `CreatedAt` descending.

**Validates: Requirements 7.3**

---

### Property 15: Rating deletion and average recalculation

*For any* driver `d` and any list of `TripRating` records `[r₁, r₂, …, rₙ]` associated with `d`, after deleting rating `rᵢ`:
- If `n > 1`: `d.AverageRating` must equal `Round(AVG(stars of remaining ratings), 2)`.
- If `n = 1` (last rating deleted): `d.AverageRating` must equal `4.5`.
- The deleted record must no longer exist in `TripRatings`.

**Validates: Requirements 8.1, 8.2, 8.3**

---

## Dependencies

| Dependency | Source | Notes |
|---|---|---|
| `BCrypt.Net-Next` NuGet package | `BCrypt.Net.BCrypt` | Work factor 12; hash + verify |
| `Microsoft.AspNetCore.SignalR` | Already in project | Extended with 3 new hub methods |
| `System.Net.Mail.SmtpClient` | .NET BCL | Used inside `SmtpService`; consider `MailKit` for production |
| `Entity Framework Core` | Already in project | New `PasswordResetTokens` migration |
| `TripRating` entity | payment-and-rating spec | Ensure `DbSet<TripRating>` present |
| `SosEvent` entity | SOS Emergency Feature spec | Ensure `DbSet<SosEvent>` present |
