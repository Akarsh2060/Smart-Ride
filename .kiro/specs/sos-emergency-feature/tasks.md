# Implementation Plan: SOS Emergency Feature

## Overview

Implement the SOS Emergency Feature for SmartRide on top of existing infrastructure. The SosEvent model, database table, SosDashboard view, AcknowledgeSos action, and TripHub admin group methods are already complete. This plan covers the remaining work: emergency contact validation, route deviation detection service, the SOS activation service, SMS notification, the manual SOS button wiring, passenger UI feedback, and ride history labelling.

## Tasks

- [x] 1. Add Twilio NuGet package and configuration
  - Add `Twilio` NuGet package to `SmartRide.csproj` (e.g., `Twilio` version `7.x`)
  - Add `"Twilio": { "AccountSid": "", "AuthToken": "", "FromNumber": "" }` and `"Sos": { "DeviationThresholdMetres": 500 }` sections to `appsettings.json`
  - _Requirements: 5.4_

- [x] 2. Implement `ISmsService` with Twilio and stub implementations
  - [x] 2.1 Create `Services/ISmsService.cs` with `Task<bool> SendAsync(string toPhone, string message)`
    - _Requirements: 5.4_
  - [x] 2.2 Create `Services/TwilioSmsService.cs` implementing `ISmsService`
    - Read `Twilio:AccountSid`, `Twilio:AuthToken`, `Twilio:FromNumber` from `IConfiguration`
    - If any credential is empty, fall back to logging (stub behaviour) rather than throwing
    - Mask all but the last 4 digits of the phone number in log messages per Requirement 5.6
    - Catch `TwilioException` and log; return `false` on failure
    - _Requirements: 5.4, 5.6_
  - [x] 2.3 Register `ISmsService` → `TwilioSmsService` in `Program.cs` as `AddScoped`
    - _Requirements: 5.4_
  - [ ]* 2.4 Write unit tests for `TwilioSmsService` stub fallback
    - Test: when credentials are empty, the service logs and returns true without calling Twilio
    - Test: when `SendAsync` fails, it logs the masked phone number and returns false
    - _Requirements: 5.6_

- [x] 3. Implement `IRouteDeviationService` (Haversine point-to-segment)
  - [x] 3.1 Create `Services/RouteDeviationService.cs` implementing `IRouteDeviationService`
    - Implement `PointToSegmentMetres((lat,lng) driver, (lat,lng) start, (lat,lng) end) → double`
    - Use the Haversine formula for all great-circle distances
    - Project the driver position onto the segment; if the projection falls outside [0,1], clamp to the nearest endpoint
    - Implement `IsDeviation(...)` using the configured threshold (default 500 m from `Sos:DeviationThresholdMetres`)
    - Register as `AddSingleton<IRouteDeviationService, RouteDeviationService>` in `Program.cs`
    - _Requirements: 2.1, 2.5_
  - [ ]* 3.2 Write property-based test for `PointToSegmentMetres` — points on the segment
    - **Property 2: Points on the route segment have near-zero deviation**
    - Generate random segment endpoints; parameterise points along the segment; verify distance < 1 m
    - **Feature: sos-emergency-feature, Property 2: Points on the route segment have near-zero deviation**
    - _Requirements: 2.5_
  - [ ]* 3.3 Write property-based test for `IsDeviation` — correct threshold behaviour
    - **Property 3: Points 500 m+ away from the route are flagged as deviation**
    - Generate random segments and positions at known distances (via inverse Haversine); verify `IsDeviation` returns expected boolean
    - **Feature: sos-emergency-feature, Property 3: Points 500 m+ away from the route are flagged as deviation**
    - _Requirements: 2.1, 2.5_

- [x] 4. Implement `ISosActivationService`
  - [x] 4.1 Create `Services/SosActivationService.cs` implementing `ISosActivationService`
    - Inject `ApplicationDbContext`, `IHubContext<TripHub>`, `ISmsService`, `ILogger<SosActivationService>`
    - Step 1: Check `_context.SosEvents.Any(e => e.Trip_ID == tripId)` — if true, return `(false, true, null)` (duplicate guard)
    - Step 2: Persist new `SosEvent` with `TriggerType`, `ActivationTimestamp = DateTime.UtcNow`, `DriverLatitude`, `DriverLongitude`, `ResolutionStatus = "Active"`
    - Step 3: Load `TripModel`, `UserModel` (passenger), `DriverViewModel` from DB; build `SosAlertPayload`; call `_hubContext.Clients.Group("Admin").SendAsync("SosAlert", payload)` — catch and log on failure; do not abort
    - Step 4: Send `"SosActivated"` to `Passenger_{userId}` group with `{ tripId, activatedAt, triggerType }` — catch and log on failure
    - Step 5: Build SMS message per Requirement 5.1 (driver name, phone, vehicle, Google Maps link, passenger name, pickup); if `DriverLatitude == 0 && DriverLongitude == 0` omit link and add "location unavailable" note; call `ISmsService.SendAsync` — catch and log with masked phone; do not abort
    - If `EmergencyPhone` is null or empty, log the absence and skip SMS (Req 5.2)
    - Register as `AddScoped<ISosActivationService, SosActivationService>` in `Program.cs`
    - _Requirements: 4.1, 4.2, 4.5, 5.1, 5.2, 5.3, 5.6, 6.1_
  - [ ]* 4.2 Write property-based test: SOS activation is idempotent per trip
    - **Property 5: SOS activation is idempotent per trip**
    - Use in-memory EF Core; call `ActivateAsync` twice for the same `tripId`; verify exactly one `SosEvent` record; second call returns `IsDuplicate = true`
    - **Feature: sos-emergency-feature, Property 5: SOS activation is idempotent per trip**
    - _Requirements: 4.7, 3.6_
  - [ ]* 4.3 Write property-based test: SOS persistence round-trip
    - **Property 6: SOS persistence round-trip preserves all fields**
    - Generate arbitrary `(tripId, triggerType, lat, lng)` tuples; call `ActivateAsync`; query DB; verify all fields match
    - **Feature: sos-emergency-feature, Property 6: SOS persistence round-trip preserves all fields**
    - _Requirements: 4.2_
  - [ ]* 4.4 Write unit test: SMS failure does not abort SOS activation
    - Mock `ISmsService.SendAsync` to throw; verify `ActivateAsync` still returns `(true, false, null)` and `SosEvent` is persisted
    - _Requirements: 5.6_

- [x] 5. Add emergency contact validation to `UserController.UpdateProfile`
  - [x] 5.1 Add server-side validation in `UpdateProfile` (POST) before calling `_context.SaveChanges()`
    - Strip non-numeric characters from `updatedUser.EmergencyPhone`; count digits
    - IF `EmergencyPhone` is non-empty AND digit count < 7 or > 15: add `ModelState` error "Emergency phone must contain between 7 and 15 digits" and return the profile view without saving
    - IF `EmergencyPhone` is non-empty AND `EmergencyContact` is null or whitespace: add `ModelState` error "Emergency contact name is required when a phone number is provided" and return the profile view without saving
    - IF `EmergencyPhone` is empty/null: save null and set `TempData["SosWarning"] = "SOS notifications cannot be sent without a valid emergency contact."`
    - _Requirements: 1.2, 1.3, 1.6_
  - [ ]* 5.2 Write property-based test for phone digit-count validation logic
    - **Property 1: Phone digit-count validation is correct for all inputs**
    - Extract the validation logic into a static helper `ValidateEmergencyPhone(string? input) → (bool isValid, int digitCount)`
    - Generate arbitrary strings (digits, spaces, dashes, letters, parentheses); verify accept/reject matches digit count in [7, 15]
    - **Feature: sos-emergency-feature, Property 1: Phone digit-count validation is correct for all inputs**
    - _Requirements: 1.2_

- [x] 6. Update `Views/User/Profile.cshtml` to display validation errors and warnings
  - Add `asp-validation-summary="ModelOnly"` or per-field `<span asp-validation-for="EmergencyPhone">` tags below the emergency contact inputs
  - Display `TempData["SosWarning"]` as a yellow warning banner below the emergency contact section when `EmergencyPhone` is empty after save
  - _Requirements: 1.3, 1.5, 1.6_

- [x] 7. Integrate route deviation detection into `TripHub.SendLocationUpdate`
  - [x] 7.1 Inject `IRouteDeviationService`, `ISosActivationService`, and `ApplicationDbContext` into `TripHub` constructor
    - _Requirements: 2.1_
  - [x] 7.2 Augment `SendLocationUpdate(int passengerId, object locationData)` to:
    - Deserialize `locationData` to extract `latitude`, `longitude`, `tripId` fields (use `JsonElement` or a typed DTO)
    - Look up the `TripModel` for the given `passengerId` (where `Status == "Started"` and `User_ID == passengerId`)
    - Call `IRouteDeviationService.IsDeviation(driverPos, (trip.PickupLat, trip.PickupLng), (trip.DropLat, trip.DropLng))`
    - If deviation detected: check DB for an existing `SosEvent` for that trip; if none exists, call `ISosActivationService.ActivateAsync(tripId, "RouteDeviation", lat, lng)` and send `"RouteDeviationAlert"` to `Passenger_{passengerId}` group with `{ tripId, timestamp = DateTime.UtcNow }`
    - Do not throw on failure; wrap in try/catch and log errors with trip ID
    - Existing `SendLocationUpdate` forwarding to passenger group must still happen regardless
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.6_
  - [ ]* 7.3 Write property-based test: route deviation detection is idempotent per trip
    - **Property 4: Route deviation detection is idempotent per trip**
    - Simulate two consecutive `SendLocationUpdate` calls both with deviation; verify exactly one `SosEvent` record in DB
    - **Feature: sos-emergency-feature, Property 4: Route deviation detection is idempotent per trip**
    - _Requirements: 2.4, 4.7_

- [x] 8. Checkpoint — Ensure all back-end services build and tests pass
  - Run `dotnet build` and fix any compilation errors
  - Run `dotnet test` and ensure all unit and property tests pass
  - Ask the user if questions arise.

- [x] 9. Add `ActivateSos` and `GetSosStatus` endpoints to `UserController`
  - [x] 9.1 Add `ActivateSosRequest` DTO (if not already present) with `TripId`, `TriggerType`, `DriverLat`, `DriverLng` fields
    - _Requirements: 3.3, 4.2_
  - [x] 9.2 Add `[HttpPost] ActivateSos([FromBody] ActivateSosRequest req)` action
    - Validate session; load `TripModel`; verify `trip.User_ID == userId` and `trip.Status == "Started"`
    - Call `ISosActivationService.ActivateAsync(req.TripId, "ManualSOS", req.DriverLat, req.DriverLng)`
    - Return `{ success, isDuplicate }` JSON; on `IsDuplicate = true` return a 200 with `isDuplicate: true` (not an error)
    - If trip not found or status != "Started": return 400 with error message; do not persist partial data
    - _Requirements: 3.3, 3.4, 4.7_
  - [x] 9.3 Add `[HttpGet] GetSosStatus(int tripId)` action
    - Validate session; verify trip belongs to the current user
    - Query `_context.SosEvents.FirstOrDefault(e => e.Trip_ID == tripId)`
    - Return `{ hasSos: bool, status: string|null, activatedAt: string|null }`
    - _Requirements: 6.6_

- [x] 10. Wire up the SOS button in `Views/User/Dashboard.cshtml`
  - [x] 10.1 Replace `confirmSOS()` JavaScript function to call `POST /User/ActivateSos` instead of `POST /User/SendSOS`
    - Body: `{ tripId: currentTripId, triggerType: "ManualSOS", driverLat: lastDriverLat || 0, driverLng: lastDriverLng || 0 }`
    - On success: close modal; call `showSosActivatedBanner(activatedAt)` (see 10.3)
    - On `isDuplicate: true`: close modal; show "Emergency services already notified" message; disable button
    - On network error: show "SOS could not be sent" message per Requirement 3.4
    - _Requirements: 3.2, 3.3, 3.4_
  - [x] 10.2 Track the driver's last-known GPS coordinates in a `lastDriverLat` / `lastDriverLng` JS variable
    - Update these variables each time `"DriverLocationUpdate"` is received via SignalR
    - Use these values when building the `ActivateSos` request body
    - _Requirements: 4.1, 5.1_
  - [x] 10.3 Add `showSosActivatedBanner(activatedAt)` JS function
    - Renders a red fixed banner at the top of the panel: "🚨 SOS Activated — Help is on the way" with the UTC timestamp
    - Disables the SOS button and sets its label to "SOS Sent"
    - Stores `{ activated: true, activatedAt }` in `sessionStorage` keyed by `tripId` for reconnect restoration
    - _Requirements: 6.1, 6.2_
  - [x] 10.4 Add `"RouteDeviationAlert"` SignalR event handler in the passenger SignalR listener
    - On receipt: show a non-dismissible orange banner "⚠️ Route Deviation Detected — Emergency services notified"
    - Call `showSosActivatedBanner(data.timestamp)` to activate the SOS state UI
    - _Requirements: 2.2, 6.1_
  - [x] 10.5 Add `"SosActivated"` SignalR event handler
    - On receipt: call `showSosActivatedBanner(data.activatedAt)` if the banner is not already shown
    - _Requirements: 6.1_
  - [x] 10.6 Add `"SosResolved"` SignalR event handler
    - On receipt: update the banner text to "✅ SOS Resolved by Admin"; change banner colour to green
    - Update `sessionStorage` entry for the trip to `{ resolved: true }`
    - _Requirements: 6.3_
  - [x] 10.7 Call `GET /User/GetSosStatus?tripId=X` after `tripAccepted` event and after `restoreActiveRide` to restore SOS state on reconnect
    - If `hasSos && status == "Active"`: call `showSosActivatedBanner`; disable SOS button
    - If `hasSos && status == "Acknowledged"`: show resolved banner
    - _Requirements: 6.6_
  - [x] 10.8 Enforce SOS button visibility: only show `#sosSection` when `status == "Started"`; hide it for `"Confirmed"` and `"Completed"` states
    - In `restoreActiveRide`, already conditionally renders `sosSection` only when `status !== 'Completed'` — extend to also require `status === 'Started'`
    - _Requirements: 3.1, 3.5_
  - [x] 10.9 Add 30-second auto-dismiss to the SOS confirmation modal
    - Start a countdown on `triggerSOS()`; if no action in 30 seconds, close modal and re-enable button
    - _Requirements: 3.2_

- [x] 11. Send `SosResolved` SignalR message to passenger from `AdminController.AcknowledgeSos`
  - After `_context.SaveChanges()` in `AcknowledgeSos`, look up the `Trip_ID` → `User_ID`; send `"SosResolved"` to `Passenger_{userId}` group via `_hubContext`
  - _Requirements: 6.3_

- [ ] 12. Add SOS label to ride history
  - [x] 12.1 In `UserController.RideHistory`, after loading `rideHistory`, query `_context.SosEvents.Where(e => tripIds.Contains(e.Trip_ID)).Select(e => e.Trip_ID).ToHashSet()` and assign to `ViewBag.SosTripIds`
    - _Requirements: 6.5_
  - [ ]* 12.2 Write property-based test: ride history SOS label matches SosEvent presence
    - **Property 7: Ride history SOS label matches SosEvent presence**
    - Generate arbitrary lists of trips and SosEvent trip IDs; verify label is assigned iff trip ID is in SosEvent set
    - **Feature: sos-emergency-feature, Property 7: Ride history SOS label matches SosEvent presence**
    - _Requirements: 6.5_
  - [x] 12.3 In `Views/User/RideHistory.cshtml`, render `<span class="badge bg-danger ms-1">SOS</span>` next to each trip row whose `Trip_ID` is in `ViewBag.SosTripIds`
    - _Requirements: 6.5_

- [x] 13. Final checkpoint — Ensure all tests pass
  - Run `dotnet build`; resolve any compilation errors
  - Run `dotnet test`; resolve any failing tests
  - Verify the Twilio stub log output appears correctly when credentials are absent
  - Ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for a faster MVP delivery.
- The SOS button UI (`triggerSOS()`, the SOS modal HTML, and `#sosSection` rendering) already exist in `Dashboard.cshtml`; tasks in step 10 wire the button to the real back-end without re-building the UI from scratch.
- `AdminController.AcknowledgeSos` uses `"Acknowledged"` as the resolution status (already in DB); the requirements use `"Resolved"` — the implementation correctly uses `"Acknowledged"` and the SignalR message to the passenger should say "SOS Resolved by Admin" as the user-facing label regardless.
- Property tests should use **FsCheck** (available as `FsCheck.Xunit` on NuGet) or **CsCheck**; a test project (`SmartRide.Tests`) may need to be created if one does not already exist.
- All SMS phone numbers in log messages must have all but the last 4 digits replaced with `*` to comply with Requirement 5.6.

## Task Dependency Graph

```json
{
  "waves": [
    { "wave": 1, "tasks": ["1"] },
    { "wave": 2, "tasks": ["2", "3", "5"] },
    { "wave": 3, "tasks": ["4", "6", "7"] },
    { "wave": 4, "tasks": ["8"] },
    { "wave": 5, "tasks": ["9", "11"] },
    { "wave": 6, "tasks": ["10", "12"] },
    { "wave": 7, "tasks": ["13"] }
  ]
}
```
