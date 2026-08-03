# Implementation Plan: Admin & Account Features

## Overview

Three independently deliverable sub-features are implemented in sequence, each building on shared infrastructure:

1. **Forgot Password via SMTP** — `PasswordResetToken` model + EF migration, `ISmtpService`/`SmtpService`, `IPasswordHashService`/`BCryptHashService`, `AccountController` forgot/reset actions and views, login BCrypt+fallback update, `appsettings.json` Smtp config.
2. **SOS Real-time Admin Notifications** — `TripHub` admin group methods and `BroadcastSosAlert`, `AdminController` SOS dashboard + acknowledge, `SosDashboard.cshtml` with live SignalR updates, admin layout nav badge.
3. **Admin: View & Remove Ratings** — `AdminController` ratings list + delete with average recalculation, `Ratings.cshtml`, `TripRatings` and `SosEvents` DbSet guards in `ApplicationDbContext`.

> **Package note**: Before starting, install `BCrypt.Net-Next` via NuGet:
> ```
> dotnet add package BCrypt.Net-Next --version 4.0.3
> ```
> This provides `BCrypt.Net.BCrypt.HashPassword` and `BCrypt.Net.BCrypt.Verify` used throughout sub-feature 1.

---

## Tasks

- [x] 1. Install dependencies and add SMTP configuration skeleton
  - Install `BCrypt.Net-Next` NuGet package (version 4.0.3)
  - Add `Smtp` section to `appsettings.json` with keys: `Host`, `Port`, `Username`, `Password`, `FromAddress`, `UseSsl`
  - Add placeholder `SmtpSettings` POCO class to `Models/SmtpSettings.cs`
  - Register `builder.Services.Configure<SmtpSettings>(...)` in `Program.cs`
  - _Requirements: 9.1, 9.2_

- [x] 2. Implement password hashing and SMTP services
  - [x] 2.1 Create `IPasswordHashService` interface and `BCryptHashService` implementation
    - Create `Services/IPasswordHashService.cs` with `Hash`, `Verify`, and `IsBCryptHash` signatures
    - Implement `Services/BCryptHashService.cs` using work factor 12; wrap `BCrypt.Verify` in try/catch returning `false` on exception
    - Register as `AddSingleton<IPasswordHashService, BCryptHashService>()` in `Program.cs`
    - _Requirements: 3.1, 3.2, 3.3, 3.4_

  - [ ]* 2.2 Write property test for BCrypt/plain-text fallback correctness (Property 6)
    - **Property 6: Login BCrypt/plain-text fallback correctness**
    - Generate arbitrary stored-value strings; branch on `IsBCryptHash`; assert plain-text branch never fires for BCrypt-prefixed values
    - **Validates: Requirements 3.1, 3.2, 3.4**

  - [ ]* 2.3 Write property test for no auto-rehash on fallback login (Property 7)
    - **Property 7: No auto-rehash on plain-text fallback login**
    - After `Verify(submitted, plainText)` succeeds, assert stored value reference is unchanged
    - **Validates: Requirements 3.3**

  - [x] 2.4 Create `ISmtpService` interface and `SmtpService` implementation
    - Create `Services/ISmtpService.cs` with `Task<bool> SendAsync(string to, string subject, string htmlBody)`
    - Implement `Services/SmtpService.cs` using `System.Net.Mail.SmtpClient`; read all config from `IOptions<SmtpSettings>`; return `false` (never throw) on any failure; log masked recipient address on failure
    - Validate `Smtp:Host` at send time; log "SMTP host is not configured" and return `false` if empty
    - Register as `AddScoped<ISmtpService, SmtpService>()` in `Program.cs`
    - _Requirements: 1.4, 1.6, 9.1, 9.3, 9.4, 9.5_

  - [ ]* 2.5 Write property test for reset email URL format (Property 3)
    - **Property 3: Reset email URL format**
    - For any `Guid` token value, assert email body contains `{BaseUrl}/Account/ResetPassword?token={guid}`
    - **Validates: Requirements 1.5**

- [x] 3. Create `PasswordResetToken` model and EF migration
  - [x] 3.1 Add `PasswordResetToken` model to `Models/PasswordResetToken.cs`
    - Fields: `Id` (PK), `Token` (Guid, unique index), `UserId` (nullable FK → `UserModel.User_ID`), `DriverId` (nullable FK → `DriverViewModel.DriverId`), `ExpiresAt` (DateTime UTC), `IsUsed` (bool, default false), `CreatedAt` (DateTime UTC default)
    - Add CHECK constraint in migration ensuring exactly one of `UserId`/`DriverId` is non-null
    - _Requirements: 1.2_

  - [x] 3.2 Register `PasswordResetTokens` DbSet in `ApplicationDbContext` and scaffold migration
    - Add `public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }` to `ApplicationDbContext`
    - Add unique index on `PasswordResetTokens.Token` in `OnModelCreating`
    - Add index on FK columns (`UserId`, `DriverId`) for the 3-token cap query
    - Run `dotnet ef migrations add AddPasswordResetTokens` to generate migration file; review and commit
    - _Requirements: 1.2_

  - [ ]* 3.3 Write property test for token creation fields (Property 1)
    - **Property 1: Token creation fields are correct**
    - For any valid registered email, assert new token has `IsUsed = false`, `ExpiresAt` in `[UtcNow+29m, UtcNow+31m]`, and exactly one of `UserId`/`DriverId` populated
    - **Validates: Requirements 1.2**

  - [ ]* 3.4 Write property test for token rate-limit enforcement (Property 2)
    - **Property 2: Token rate-limit enforcement**
    - When 3 active tokens exist for an email, assert no fourth token is inserted and an error is returned
    - **Validates: Requirements 1.7**

- [x] 4. Implement `AccountController` forgot-password and reset-password actions
  - [x] 4.1 Add `ForgotPassword` GET and POST actions to `AccountController`
    - Inject `ISmtpService` and `IPasswordHashService` via constructor
    - `GET /Account/ForgotPassword` returns `ForgotPassword.cshtml` (no auth required)
    - `POST /Account/ForgotPassword`: look up user/driver by email; enforce 3-token cap (return error if exceeded); generate `PasswordResetToken`; call `SmtpService.SendAsync`; always return `ForgotPasswordConfirmation.cshtml` regardless of email existence (no enumeration)
    - _Requirements: 1.1, 1.2, 1.3, 1.6, 1.7_

  - [x] 4.2 Add `ResetPassword` GET and POST actions to `AccountController`
    - `GET /Account/ResetPassword?token={guid}`: parse GUID; look up token with includes; show `ResetPasswordInvalid.cshtml` for null/used/expired; show `ResetPassword.cshtml` otherwise
    - `POST /Account/ResetPassword`: validate passwords match and length >= 8; hash with `BCryptHashService`; update `User.Password` or `Driver.Password`; set `token.IsUsed = true`; save; redirect to Login with success message
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6_

  - [ ]* 4.3 Write property test for short password rejection (Property 4)
    - **Property 4: Short password rejection**
    - For any string `p` with `p.Length < 8`, assert stored password unchanged and `IsUsed` remains `false`
    - **Validates: Requirements 2.5**

  - [ ]* 4.4 Write property test for password reset round-trip BCrypt (Property 5)
    - **Property 5: Password reset round-trip (BCrypt)**
    - For any valid password `p` (length >= 8), after successful reset assert `BCrypt.Verify(p, storedHash)` is `true` and `token.IsUsed == true`
    - **Validates: Requirements 2.3**

- [x] 5. Update `AccountController.Login` with BCrypt + plain-text fallback
  - [x] 5.1 Modify `Login` POST in `AccountController` to use `IPasswordHashService.Verify`
    - Replace direct `u.Password == model.Password` equality checks with `_passwordHashService.Verify(model.Password, u.Password)` for both Passenger and Driver login branches
    - Do NOT auto-rehash on successful fallback (plain-text stored value must remain unchanged after login)
    - _Requirements: 3.1, 3.2, 3.3, 3.4_

- [x] 6. Create forgot-password and reset-password Razor views
  - [x] 6.1 Create `Views/Account/ForgotPassword.cshtml`
    - Email input form with Bootstrap styling; "Back to Login" link; displays validation error if rate-limit exceeded
    - _Requirements: 1.1_

  - [x] 6.2 Create `Views/Account/ForgotPasswordConfirmation.cshtml`
    - Static "Check your inbox" success page with link back to Login
    - _Requirements: 1.1, 1.3_

  - [x] 6.3 Create `Views/Account/ResetPassword.cshtml`
    - New-password + confirm-password inputs; hidden token field; inline validation errors for mismatch and length
    - _Requirements: 2.1, 2.4, 2.5_

  - [x] 6.4 Create `Views/Account/ResetPasswordInvalid.cshtml`
    - Error page: "This link is invalid or has expired. Request a new one." with link to ForgotPassword
    - _Requirements: 2.2_

  - [x] 6.5 Add "Forgot Password?" link to `Views/Account/Login.cshtml`
    - Add anchor pointing to `GET /Account/ForgotPassword`
    - _Requirements: 1.1_

- [ ] 7. Checkpoint — Ensure all tests pass, ask the user if questions arise.
  - Verify BCrypt package resolves, migrations apply cleanly, and login BCrypt fallback works end-to-end

- [x] 8. Extend `TripHub` with Admin group methods
  - [x] 8.1 Add `JoinAdminGroup`, `LeaveAdminGroup`, and `BroadcastSosAlert` to `TripHub`
    - `JoinAdminGroup()`: `Groups.AddToGroupAsync(ConnectionId, "Admin")`
    - `LeaveAdminGroup()`: `Groups.RemoveFromGroupAsync(ConnectionId, "Admin")`
    - `BroadcastSosAlert(SosAlertPayload payload)`: `Clients.Group("Admin").SendAsync("SosAlert", payload)`
    - Add `SosAlertPayload` record/class with all 10 required fields (`tripId`, `passengerId`, `passengerName`, `driverId`, `driverName`, `driverPhone`, `vehicleNo`, `latitude`, `longitude`, `triggeredAt`)
    - _Requirements: 4.1, 4.2, 4.5, 5.1_

  - [ ]* 8.2 Write property test for BroadcastSosAlert payload completeness (Property 8)
    - **Property 8: BroadcastSosAlert payload completeness**
    - For any `SosAlertPayload` generated by FsCheck, assert all 10 fields are non-null on the captured `SendAsync` call
    - **Validates: Requirements 4.5, 5.1**

- [x] 9. Add `SosEvent` model and ensure DbSet is registered
  - [x] 9.1 Add `SosEvent` model to `Models/SosEvent.cs` (if not already present from SOS spec)
    - Fields: `SosEvent_ID` (PK), `Trip_ID`, `TriggerType`, `ActivationTimestamp`, `DriverLatitude`, `DriverLongitude`, `ResolutionStatus` (default `"Active"`), `ResolutionTimestamp` (nullable)
    - _Requirements: 6.1, 6.2_

  - [x] 9.2 Add `DbSet<SosEvent> SosEvents` to `ApplicationDbContext` with migration
    - Guard: only add if not already present from SOS Emergency Feature migration
    - Add index on `SosEvents(ActivationTimestamp)` in `OnModelCreating`
    - Run `dotnet ef migrations add AddSosEventsIfMissing` (or fold into prior migration) and verify
    - _Requirements: 6.1_

- [x] 10. Implement `AdminController` SOS dashboard and acknowledge actions
  - [x] 10.1 Add `SosDashboard` GET action to `AdminController`
    - Inject `IHubContext<TripHub>` via constructor
    - Query `SosEvents ORDER BY ActivationTimestamp DESC`; join with `Trips` to resolve passenger/driver names
    - Set `ViewBag.ActiveSosCount` to count of `ResolutionStatus == "Active"` records
    - Return `Views/Admin/SosDashboard.cshtml` with the ordered list
    - _Requirements: 6.1, 6.2, 6.5_

  - [x] 10.2 Add `AcknowledgeSos` POST action to `AdminController`
    - `POST /Admin/AcknowledgeSos/{id}`: find `SosEvent` by ID; return HTTP 400 if already `"Acknowledged"`; set `ResolutionStatus = "Acknowledged"` and `ResolutionTimestamp = UtcNow`; save; broadcast `SosBadgeUpdate` with new active count via `IHubContext<TripHub>`; redirect to `SosDashboard`
    - _Requirements: 6.3, 6.4_

  - [ ]* 10.3 Write property test for SOS dashboard sort order (Property 9)
    - **Property 9: SOS dashboard sort order**
    - For any list of `SosEvent` records with arbitrary `ActivationTimestamp` values, assert the controller returns them in strictly descending order
    - **Validates: Requirements 6.1**

  - [ ]* 10.4 Write property test for SOS dashboard row field completeness (Property 10)
    - **Property 10: SOS dashboard row field completeness**
    - For any `SosEvent`, assert all required display fields (trip ID, passenger name, driver name, trigger type, formatted timestamp, resolution status) are non-null in the view model
    - **Validates: Requirements 6.2**

  - [ ]* 10.5 Write property test for SOS acknowledge state transition (Property 11)
    - **Property 11: SOS acknowledge state transition**
    - For any `SosEvent` with `ResolutionStatus = "Active"`, after `AcknowledgeSos`, assert `ResolutionStatus == "Acknowledged"` and broadcast count equals previous active count minus 1
    - **Validates: Requirements 6.3**

  - [ ]* 10.6 Write property test for admin badge pre-population correctness (Property 12)
    - **Property 12: Admin badge pre-population correctness**
    - For any database state with N active SosEvents, assert `ViewBag.ActiveSosCount == N`
    - **Validates: Requirements 6.5**

- [x] 11. Create `Views/Admin/SosDashboard.cshtml` with SignalR updates
  - [x] 11.1 Create `Views/Admin/SosDashboard.cshtml`
    - Table with columns: Trip ID, Passenger, Driver, Trigger Type, Activated At, Status, Action
    - Acknowledge button posts to `POST /Admin/AcknowledgeSos/{id}`; styled with Bootstrap
    - _Requirements: 6.1, 6.2, 6.3_

  - [x] 11.2 Add client-side SignalR script to `SosDashboard.cshtml`
    - Connect to `/triphub`; call `JoinAdminGroup()` on connect; call `LeaveAdminGroup()` on `beforeunload`
    - On `SosAlert` event: prepend a new row to the table with the incoming payload (Requirements 6.6); call `LeaveAdminGroup()` and disconnect on page unload
    - _Requirements: 4.3, 4.4, 5.3, 6.6_

  - [x] 11.3 Update admin layout `Views/Shared/_Layout.cshtml` to add SOS badge
    - Add `<span id="sos-badge" class="badge bg-danger">@ViewBag.ActiveSosCount</span>` to admin nav link
    - Add inline `<script>` that connects to `/triphub` and listens for `SosAlert` (increment badge) and `SosBadgeUpdate` (set badge to exact count)
    - _Requirements: 5.3, 6.5_

- [ ] 12. Checkpoint — Ensure all tests pass, ask the user if questions arise.
  - Verify SOS hub methods register, admin badge renders correct count on load, and acknowledge POST updates DB

- [x] 13. Ensure `TripRating` model and DbSet are present
  - [x] 13.1 Add `TripRating` model to `Models/TripRating.cs` (if not already present from payment-and-rating spec)
    - Fields: `Rating_ID` (PK), `Trip_ID`, `Passenger_ID` (FK → `UserModel.User_ID`), `Driver_ID` (FK → `DriverViewModel.DriverId`), `Stars` (int, Range 1–5), `Comment` (string?, MaxLength 500), `CreatedAt` (DateTime UTC)
    - _Requirements: 7.4_

  - [x] 13.2 Add `DbSet<TripRating> TripRatings` to `ApplicationDbContext` with migration
    - Guard: only add if not already present; add index on `TripRatings(Driver_ID)` and on `TripRatings(CreatedAt)`
    - Run `dotnet ef migrations add AddTripRatingsIfMissing` and verify
    - _Requirements: 7.4_

- [x] 14. Implement `AdminController` ratings list and delete actions
  - [x] 14.1 Add `Ratings` GET action to `AdminController`
    - Query all `TripRatings` joined with `Users` (for passenger name) and `Drivers` (for driver name), ordered by `CreatedAt` descending
    - Return `Views/Admin/Ratings.cshtml` with the joined list
    - _Requirements: 7.1, 7.2, 7.3_

  - [x] 14.2 Add `DeleteRating` POST action to `AdminController`
    - `POST /Admin/DeleteRating/{id}`: find `TripRating` by ID; return HTTP 404 redirect with error if not found; remove from DB; recalculate `AverageRating` for `Driver_ID` as `Round(AVG(Stars), 2)` over remaining rows, or `4.5` if none remain; save; redirect to `Ratings` with success message showing new average
    - _Requirements: 8.1, 8.2, 8.3, 8.4, 8.5, 8.6_

  - [ ]* 14.3 Write property test for ratings list sort order (Property 14)
    - **Property 14: Ratings list sort order**
    - For any set of `TripRating` records with arbitrary `CreatedAt` values, assert the controller returns them in strictly descending `CreatedAt` order
    - **Validates: Requirements 7.3**

  - [ ]* 14.4 Write property test for ratings list field completeness (Property 13)
    - **Property 13: Ratings list field completeness**
    - For any `TripRating`, assert passenger name, driver name, star count, comment (empty string if null), and formatted `CreatedAt` are all non-null in the view model
    - **Validates: Requirements 7.2**

  - [ ]* 14.5 Write property test for rating deletion and average recalculation (Property 15)
    - **Property 15: Rating deletion and average recalculation**
    - Generate arbitrary lists of ratings for a driver; delete one; assert `AverageRating == Round(AVG(remaining), 2)` or `4.5` when list was length 1; assert deleted record no longer exists
    - **Validates: Requirements 8.1, 8.2, 8.3**

- [x] 15. Create `Views/Admin/Ratings.cshtml`
  - Table with columns: Passenger, Driver, Stars, Comment, Date; delete button per row posts to `POST /Admin/DeleteRating/{id}` with a client-side confirmation dialog; styled with Bootstrap consistent with existing admin views
  - _Requirements: 7.1, 7.2, 7.3, 8.1_

- [ ] 16. Final checkpoint — Ensure all tests pass, ask the user if questions arise.
  - Verify all three sub-features work end-to-end: password reset email flow, SOS real-time badge, and ratings delete with average recalculation

---

## Notes

- Tasks marked with `*` are optional and can be skipped for a faster MVP
- **BCrypt.Net-Next install**: Run `dotnet add package BCrypt.Net-Next --version 4.0.3` before task 2.1; the namespace is `BCrypt.Net` and the type is `BCrypt.Net.BCrypt`
- FsCheck property tests are placed in a separate test project (e.g., `SmartRide.Tests`); use `FsCheck.Xunit` or `FsCheck.NUnit` depending on the existing test runner
- `appsettings.Development.json` (gitignored) should hold real SMTP credentials; `appsettings.json` should only contain placeholder values or empty strings for `Smtp:Password`
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation after each sub-feature
- Property tests validate universal correctness properties; unit tests validate specific examples and edge cases
- All 15 correctness properties from `design.md` are covered by property test sub-tasks (Properties 1–15)

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["3.1", "8.1", "13.1"] },
    { "id": 1, "tasks": ["2.1", "2.4", "3.2", "9.1"] },
    { "id": 2, "tasks": ["2.2", "2.3", "2.5", "3.3", "3.4", "8.2", "9.2", "13.2"] },
    { "id": 3, "tasks": ["4.1", "4.2", "5.1", "10.1", "10.2", "14.1", "14.2"] },
    { "id": 4, "tasks": ["4.3", "4.4", "6.1", "6.2", "6.3", "6.4", "6.5", "10.3", "10.4", "10.5", "10.6", "14.3", "14.4", "14.5"] },
    { "id": 5, "tasks": ["11.1", "11.2", "15"] },
    { "id": 6, "tasks": ["11.3"] }
  ]
}
```
