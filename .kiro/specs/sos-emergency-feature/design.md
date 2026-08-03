# Design Document: SOS Emergency Feature

## Overview

The SOS Emergency Feature adds a safety layer on top of SmartRide's existing real-time trip infrastructure. It delivers two complementary emergency pathways: **automatic route-deviation detection** that fires without passenger input, and a **manual SOS button** the passenger can press at any time during an active trip. Both pathways share the same SOS activation sequence — persist a `SosEvent`, notify the Admin via the existing `TripHub` SignalR hub, and dispatch an SMS to the passenger's pre-registered emergency contact.

The feature is built entirely on top of existing infrastructure:
- **`TripHub`** (SignalR) — already has `JoinAdminGroup`, `LeaveAdminGroup`, `BroadcastSosAlert`, and passenger group methods
- **`SosEvent` model + `DbSet<SosEvent> SosEvents`** — already migrated and registered
- **`UserModel.EmergencyContact` / `EmergencyPhone`** — already in the schema
- **`AdminController.SosDashboard` + `AcknowledgeSos`** — already implemented
- **`Views/Admin/SosDashboard.cshtml`** — already implemented with live SignalR updates
- **`UserController.SendSOS`** — stub exists; needs to be replaced with real logic

---

## Architecture

```
┌─────────────────────────────────────────────────────────────────┐
│                         Passenger Browser                        │
│  Dashboard.cshtml                                               │
│  ┌─────────────────┐  ┌────────────────────┐                   │
│  │  SOS Button UI  │  │  Route Deviation   │                   │
│  │  (Req 3)        │  │  SignalR listener  │                   │
│  └────────┬────────┘  └─────────┬──────────┘                   │
│           │ POST /User/         │ "RouteDeviationAlert"         │
│           │ ActivateSos         │ "SosActivated"                │
└───────────┼─────────────────────┼────────────────────────────────┘
            │                     │
            ▼                     ▼
┌─────────────────────────────────────────────────────────────────┐
│                    ASP.NET Core MVC Server                       │
│                                                                  │
│  UserController.ActivateSos (POST)                               │
│   └─► SosActivationService.ActivateAsync(tripId, triggerType,   │
│         driverLat, driverLng)                                    │
│         ├─ 1. Guard: check for existing SosEvent (Req 4.7)      │
│         ├─ 2. Persist SosEvent to DB (Req 4.2)                  │
│         ├─ 3. Broadcast SosAlert to Admin group (Req 4.1)       │
│         ├─ 4. Notify Passenger group "SosActivated" (Req 6.1)   │
│         └─ 5. Dispatch SMS via ISmsService (Req 5.1)            │
│                                                                  │
│  TripHub.SendLocationUpdate ─► RouteDeviationService            │
│   └─ PointToSegmentHaversineMetres(driverPos, pickup, drop)     │
│      if > 500 m AND no prior deviation for trip:                 │
│      ├─ Notify Passenger "RouteDeviationAlert"                  │
│      └─ Call SosActivationService.ActivateAsync(...)            │
│                                                                  │
│  AdminController.AcknowledgeSos (POST)  [DONE]                  │
│   └─ Sets ResolutionStatus = "Acknowledged"                      │
│   └─ Notifies Passenger group "SosResolved"  [needs adding]     │
│                                                                  │
│  ISmsService                                                     │
│   ├─ TwilioSmsService (real — reads Twilio config)              │
│   └─ StubSmsService (fallback — logs only)                       │
└────────────────────┬──────────────────────────────────────────--─┘
                     │
            ┌────────┴────────┐
            │   TripHub        │  (SignalR)
            │  /tripHub        │
            └────────┬────────┘
                     │
       ┌─────────────┼────────────────┐
       ▼             ▼                ▼
  Admin Browser   Passenger Browser  (future clients)
  SosDashboard    Dashboard
  (receives       (receives
  "SosAlert")     "RouteDeviationAlert",
                  "SosActivated",
                  "SosResolved")
```

---

## Components and Interfaces

### 1. `RouteDeviationService`
**File:** `Services/RouteDeviationService.cs`

Stateless service responsible for the Haversine point-to-segment calculation and deviation decision.

```csharp
public interface IRouteDeviationService
{
    /// <summary>
    /// Returns the shortest distance in metres from driverPos to the
    /// line segment defined by segmentStart → segmentEnd.
    /// Uses the Haversine formula. If the driver projects beyond either
    /// endpoint, returns distance to the nearest endpoint.
    /// </summary>
    double PointToSegmentMetres(
        (double Lat, double Lng) driverPos,
        (double Lat, double Lng) segmentStart,
        (double Lat, double Lng) segmentEnd);

    /// <summary>
    /// Returns true when the driver is more than 500 m from the segment.
    /// </summary>
    bool IsDeviation(
        (double Lat, double Lng) driverPos,
        (double Lat, double Lng) segmentStart,
        (double Lat, double Lng) segmentEnd);
}
```

### 2. `SosActivationService`
**File:** `Services/SosActivationService.cs`

Orchestrates the full SOS activation sequence. Called both from the manual SOS endpoint (`UserController.ActivateSos`) and from the route deviation path inside `TripHub.SendLocationUpdate`.

```csharp
public interface ISosActivationService
{
    /// <summary>
    /// Executes the full SOS activation sequence:
    ///   1. Guard against duplicate SosEvent for the trip.
    ///   2. Persist a new SosEvent.
    ///   3. Broadcast SosAlert to the Admin SignalR group.
    ///   4. Send "SosActivated" to the Passenger SignalR group.
    ///   5. Dispatch SMS to the emergency contact.
    /// Returns (success, isDuplicate, errorMessage).
    /// </summary>
    Task<(bool Success, bool IsDuplicate, string? Error)> ActivateAsync(
        int tripId,
        string triggerType,   // "ManualSOS" | "RouteDeviation"
        double driverLat,
        double driverLng);
}
```

### 3. `ISmsService` / `TwilioSmsService` / `StubSmsService`
**Files:** `Services/ISmsService.cs`, `Services/TwilioSmsService.cs`, `Services/StubSmsService.cs`

```csharp
public interface ISmsService
{
    /// <summary>
    /// Sends an SMS message to the given E.164-compatible phone number.
    /// Returns true on success; throws or returns false on failure.
    /// </summary>
    Task<bool> SendAsync(string toPhone, string message);
}
```

`TwilioSmsService` reads `Twilio:AccountSid`, `Twilio:AuthToken`, `Twilio:FromNumber` from configuration. If any of these are absent or empty, the service falls back to logging (stub behaviour) so the app runs without a real Twilio account.

`StubSmsService` is registered for testing or when Twilio is explicitly not configured; it logs the message to `ILogger` and returns `true`.

### 4. `UserController` additions
**File:** `Controllers/UserController.cs`

- **`UpdateProfile` (POST)** — add `EmergencyPhone` + `EmergencyContact` pair validation before saving (Requirements 1.2, 1.3, 1.6).
- **`ActivateSos` (POST)** — new endpoint that calls `ISosActivationService.ActivateAsync`. Replaces the stub `SendSOS`.
- **`GetSosStatus` (GET)** — returns the current `SosEvent` for a given `tripId` (if any), so the client can restore SOS state on reconnect (Requirement 6.6).
- **`RideHistory`** — pass a `HashSet<int>` of `Trip_ID`s that have SosEvents to the view (Requirement 6.5).

### 5. `TripHub` additions
**File:** `Hubs/TripHub.cs`

- **`SendLocationUpdate`** — augmented to: look up the active trip for the given `passengerId`, call `IRouteDeviationService.IsDeviation`, and (if deviated and not already triggered) call `ISosActivationService.ActivateAsync` and dispatch `RouteDeviationAlert` to the passenger group.
- **`JoinPassengerGroup` / `JoinAdminGroup`** — already exist, no change.

### 6. `AdminController.AcknowledgeSos` addition
**File:** `Controllers/AdminController.cs`

After updating `ResolutionStatus` to `"Acknowledged"`, the existing implementation already sends `SosBadgeUpdate`. It needs to also send a `"SosResolved"` SignalR message to the Passenger's group so the passenger UI can update (Requirement 6.3).

### 7. Dashboard SOS UI
**File:** `Views/User/Dashboard.cshtml`

- The SOS button (`triggerSOS()`) and SOS modal already exist in the HTML and JavaScript.
- **Needs:** replace `confirmSOS()` → call `POST /User/ActivateSos` instead of the old stub `SendSOS`.
- **Needs:** listen for `"SosActivated"` SignalR event → show "SOS Activated — Help is on the way" banner.
- **Needs:** listen for `"SosResolved"` SignalR event → update banner to "SOS Resolved by Admin".
- **Needs:** call `GET /User/GetSosStatus?tripId=X` on reconnect and after `TripAccepted` to restore SOS state.
- **Needs:** after SOS is activated, disable the SOS button and show the appropriate message per Requirement 3.6.
- **Needs:** handle `"RouteDeviationAlert"` SignalR event → show a non-dismissible banner and visually update the SOS button state.

### 8. Profile Validation UI
**File:** `Views/User/Profile.cshtml`

- Currently the form has `EmergencyContact` and `EmergencyPhone` inputs but no client-side or server-side validation beyond saving.
- **Needs:** display validation errors returned by `UpdateProfile` under the relevant fields.
- **Needs:** display a warning if `EmergencyPhone` is empty after save (Requirement 1.5).

### 9. Ride History SOS Label
**File:** `Views/User/RideHistory.cshtml`

- **Needs:** accept a `ViewBag.SosTripIds` (a `HashSet<int>`) and render a `<span class="badge bg-danger">SOS</span>` beside any ride row whose `Trip_ID` is in that set (Requirement 6.5).

---

## Data Models

### Existing `SosEvent` (no changes needed)
```csharp
public class SosEvent
{
    public int SosEvent_ID { get; set; }
    public int Trip_ID { get; set; }
    public string TriggerType { get; set; }       // "ManualSOS" | "RouteDeviation"
    public DateTime ActivationTimestamp { get; set; }
    public double DriverLatitude { get; set; }
    public double DriverLongitude { get; set; }
    public string ResolutionStatus { get; set; }  // "Active" | "Acknowledged"
    public DateTime? ResolutionTimestamp { get; set; }
}
```

### Configuration additions (`appsettings.json`)
```json
{
  "Twilio": {
    "AccountSid": "",
    "AuthToken": "",
    "FromNumber": ""
  },
  "Sos": {
    "DeviationThresholdMetres": 500
  }
}
```

### New DTOs
```csharp
// UserController — POST /User/ActivateSos
public class ActivateSosRequest
{
    public int TripId { get; set; }
    public string TriggerType { get; set; } = "ManualSOS";
    public double DriverLat { get; set; }
    public double DriverLng { get; set; }
}

// GET /User/GetSosStatus
// Response: { hasSos: bool, status: "Active"|"Acknowledged"|null, activatedAt: string|null }
```

---

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Phone digit-count validation is correct for all inputs

*For any* phone string, after stripping all non-numeric characters, the validation function SHALL accept the string if and only if the resulting digit count is between 7 and 15 inclusive.

**Validates: Requirements 1.2**

---

### Property 2: Points on the route segment have near-zero deviation

*For any* two distinct GPS coordinates defining a route segment, any point that lies on the segment (parameterised by t ∈ [0,1] via linear interpolation on the unit sphere) SHALL have a point-to-segment distance less than 1 metre as computed by `PointToSegmentMetres`.

**Validates: Requirements 2.5**

---

### Property 3: Points 500 m+ away from the route are flagged as deviation

*For any* route segment and any driver position whose perpendicular distance or nearest-endpoint distance from the segment exceeds 500 metres, `IsDeviation` SHALL return `true`; for any position whose distance is less than 500 metres, `IsDeviation` SHALL return `false`.

**Validates: Requirements 2.1, 2.5**

---

### Property 4: Route deviation detection is idempotent per trip

*For any* trip that has already had a `SosEvent` persisted with `TriggerType = "RouteDeviation"`, subsequent calls to the deviation evaluation path for that same trip SHALL NOT create an additional `SosEvent` record (the database count of `SosEvent` records for that trip remains 1).

**Validates: Requirements 2.4, 4.7**

---

### Property 5: SOS activation is idempotent per trip

*For any* trip, calling the SOS activation sequence twice (manual or automatic, any combination) SHALL result in exactly one `SosEvent` record for that trip in the database. The second call SHALL return `IsDuplicate = true` without creating a new record.

**Validates: Requirements 4.7, 3.6**

---

### Property 6: SOS persistence round-trip preserves all fields

*For any* valid `(tripId, triggerType, driverLat, driverLng)` combination, after `SosActivationService.ActivateAsync` completes successfully, querying the database for the resulting `SosEvent` SHALL return a record where `Trip_ID`, `TriggerType`, `DriverLatitude`, `DriverLongitude`, `ResolutionStatus = "Active"`, and `ActivationTimestamp` (within 5 seconds of the call) all match the input values.

**Validates: Requirements 4.2**

---

### Property 7: Ride history SOS label matches SosEvent presence

*For any* set of trips and their associated `SosEvent` records, the ride history rendering function SHALL attach an SOS label to a trip entry if and only if the trip has at least one associated `SosEvent` record; trips with no `SosEvent` records SHALL NOT receive the label.

**Validates: Requirements 6.5**

---

## Error Handling

| Failure Scenario | Handling |
|---|---|
| `ISmsService.SendAsync` throws | Log error with masked phone number; SOS activation still returns success to client; `SosEvent` is still persisted |
| `IHubContext.SendAsync` to Admin group throws | Log failure with trip ID + timestamp; proceed with SMS dispatch; `SosEvent` still persisted |
| `IHubContext.SendAsync` to Passenger group throws | Log failure; do not surface to user; SOS activation considered partially successful |
| No Admin clients connected | `SosEvent` is persisted so Admin sees it on next login (Req 4.5) |
| Duplicate SOS activation attempt | Return `{success: false, isDuplicate: true}` to client; client disables SOS button |
| Trip not found when `ActivateSos` is called | Return 400 Bad Request; do not persist anything |
| Driver GPS coordinates are (0, 0) or unavailable | SMS message omits the Google Maps link and includes "location unavailable" note (Req 5.3) |
| Twilio credentials not configured | `TwilioSmsService` falls back to logging (stub mode); logs clearly indicate SMS was not sent |
| Profile update with invalid phone | Server-side validation rejects the entire update; `ModelState` errors are returned to the view; previously saved values are preserved |

---

## Testing Strategy

### Unit Tests

Verify specific examples and edge cases for:
- `RouteDeviationService.PointToSegmentMetres` — known coordinate pairs with expected distances
- `SosActivationService.ActivateAsync` — mock `ApplicationDbContext`, `IHubContext<TripHub>`, and `ISmsService`; verify all side effects
- `UserController.UpdateProfile` — valid phone, invalid phone (too short, too long, non-numeric), phone without name
- `UserController.ActivateSos` — happy path, duplicate, trip not found, SMS failure isolation
- `AdminController.AcknowledgeSos` — happy path sends `SosResolved` to passenger group, already-resolved returns error

### Property-Based Tests

Use **FsCheck** (or **CsCheck**) for .NET. Each property test runs a minimum of 100 iterations with randomly generated inputs.

Tag format: `// Feature: sos-emergency-feature, Property {N}: {property_text}`

- **Property 1** — Generate arbitrary phone strings (mix of digits, dashes, spaces, parentheses, letters); verify `ValidateEmergencyPhone(input)` returns the correct accept/reject decision based on extracted digit count.
- **Property 2 & 3** — Generate random segment endpoints and driver positions at known distances (computed via inverse Haversine); verify `PointToSegmentMetres` and `IsDeviation` return the expected values.
- **Property 4 & 5** — Generate random trip IDs and call `ActivateAsync` twice; verify exactly one `SosEvent` record exists and second call sets `IsDuplicate = true`.
- **Property 6** — Generate arbitrary `(tripId, triggerType, lat, lng)` tuples; call `ActivateAsync` and query the database; verify all fields round-trip correctly.
- **Property 7** — Generate arbitrary lists of trips with and without SosEvents; pass to the ride history ViewData builder; verify label assignment matches SosEvent presence.

### Integration Tests

- End-to-end: book a trip, start it, send a location update that triggers deviation, verify `SosEvent` is persisted and Admin SignalR group receives `SosAlert`.
- Manual SOS flow: call `POST /User/ActivateSos`, verify `SosEvent` record and SignalR messages.
- Resolve flow: call `POST /Admin/AcknowledgeSos`, verify `ResolutionStatus` and passenger SignalR `SosResolved` message.
