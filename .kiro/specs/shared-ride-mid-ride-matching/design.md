# Shared Ride Mid-Ride Matching — Bugfix Design

## Overview

This bugfix addresses three interconnected defects in the shared-ride mid-ride matching feature:

1. **UI regression** — `showDriverReservationOpportunity()` fires a `Swal.fire()` full-screen modal that blocks the driver's active navigation view. The fix replaces it with an inline green card rendered below `#arPassList` in the Active Rides left panel.

2. **Server-side matching gates** — `FindMatchesAsync` in `SharedRideMatchingService` does not enforce a stop-count cap or filter previously-rejected candidates, allowing stale or excess matches to surface.

3. **Transactional race condition** — `CreateReservationAsync` in `SharedRideReservationService` does not re-verify the candidate trip's `Status == "Pending"` inside a DB transaction, creating a window for double-reservation on the same candidate trip.

The fix is minimal and surgical: no data model changes, no migration, no new endpoints beyond what already exists. The existing `/Driver/AcceptSharedReservation` and `/Driver/DeclineSharedReservation` HTTP POST endpoints are reused unchanged.

---

## Glossary

- **Bug_Condition (C)**: A `ReservationCreated` SignalR event arriving on the driver's dashboard and being handled by the existing `showDriverReservationOpportunity()` function.
- **Property (P)**: After the fix, the same event must render an inline green card inside `#arPassList` in the Active Rides left panel — no Swal modal, no overlay, no navigation interruption.
- **Preservation**: All other `Swal.fire()` usages (ride cancellation, commission due, SOS, OTP overlay, online toggle) must remain unchanged.
- **`showDriverReservationOpportunity(data)`**: The JavaScript function in `Views/Driver/Dashboard.cshtml` (~line 2519) that currently opens a Swal modal. **This function is the primary fix target.**
- **`#arPassList`**: The `<div id="arPassList">` element rendered by `_rebuildPassList()` inside the Active Rides left panel (`<div class="ar-panel">`). The inline reservation card is injected **after** this element.
- **`#arReservationCard`**: The new singleton `<div>` element (id `arReservationCard`) that will hold the inline green card. Only one reservation card exists at a time.
- **`FindMatchesAsync`**: Method in `SharedRideMatchingService` (~line 85) that queries candidate trips and calls `ScoreCandidate`. The stop-count gate and rejection filter are added here.
- **`CreateReservationAsync`**: Method in `SharedRideReservationService` (~line 54) that persists a new `SharedRideReservation` row. The transactional re-check is added here.
- **`StopLimit`**: New `int` property added to `SharedRideMatchingOptions` (default 4). Reads from `appsettings.json` key `SharedRideMatching:StopLimit`.
- **`isBugCondition(X)`**: `X.eventName == "ReservationCreated"` — the driver dashboard receives this SignalR event while in an active shared ride session.

---

## Bug Details

### Bug Condition

The primary bug manifests when the driver is mid-ride (an active `Shared` trip in `Confirmed` or `Started` status) and the background matching worker broadcasts a `ReservationCreated` SignalR event. The current handler (`showDriverReservationOpportunity`) calls `Swal.fire()` with `allowOutsideClick: false` and `allowEscapeKey: false`, which locks the driver out of the navigation map, passenger list, and all ride controls until they manually interact with the modal.

Secondary bugs manifest server-side:
- `FindMatchesAsync` may return candidates whose stop count would exceed the ride limit.
- `FindMatchesAsync` may re-surface candidates the driver already rejected (`DriverCancelled`).
- `CreateReservationAsync` reads the candidate's `Status` outside a transaction, so two concurrent scan ticks can both create a reservation for the same candidate trip.

**Formal Specification:**

```
FUNCTION isBugCondition(X)
  INPUT: X of type DriverDashboardEvent
  OUTPUT: boolean

  RETURN X.eventName = "ReservationCreated"
         AND currentHandler(X) = showDriverReservationOpportunity_swal_version
END FUNCTION
```

### Examples

- **Example 1 (Primary)**: Driver is navigating P1's route. Background worker finds a matching P2 trip and fires `ReservationCreated`. The screen goes dark with a Swal modal. The driver cannot see the map, cannot confirm P1's OTP, cannot use navigation. Expected: a small green card appears below the passenger list without any overlay.

- **Example 2 (Stop overflow)**: Driver already has 4 stops queued in the group (e.g., 2 pickups + 2 drops). `FindMatchesAsync` scores a 5th candidate and returns it. The worker calls `CreateReservationAsync` and sends a `ReservationCreated` event. Expected: `FindMatchesAsync` returns an empty list when active stops ≥ `StopLimit`.

- **Example 3 (Re-surfaced rejection)**: Driver clicked Decline on candidate trip #42 one scan tick ago (status `DriverCancelled`). Next scan tick, trip #42 is still `Pending` and `FindMatchesAsync` scores it again and returns it. Expected: trip #42 is skipped because a `DriverCancelled` reservation exists for the same `DriverId + CandidateTripId`.

- **Example 4 (Race condition)**: Two concurrent scan ticks both pass the `GetActiveReservationForTripAsync` check (returns null for both), then both attempt `_db.SharedRideReservations.Add(...)`. Result: two `DriverReviewing` rows for the same candidate trip. Expected: the second insert is aborted inside a transaction after re-reading.

---

## Expected Behavior

### Preservation Requirements

**Unchanged Behaviors:**
- All other `Swal.fire()` calls on the dashboard (ride cancellation notice, commission-due block, SOS confirmation, offline-toggle block, OTP approach overlay) must remain exactly as they are — only the `showDriverReservationOpportunity` function is changed.
- `ReservationConfirmed` handler continues to call `Swal.close()` then show a success toast.
- `ReservationExpired` and `ReservationCancelled` handlers continue to show their toast notifications — but they must also call `_removeArReservationCard()` to clear the inline card if present.
- The existing `/Driver/AcceptSharedReservation` and `/Driver/DeclineSharedReservation` HTTP POST endpoints in `DriverController` are not modified.
- `_rebuildPassList(trips)` continues to render `#arPassList` exactly as before. The reservation card area is a separate sibling element injected after `#arPassList`, not inside it.
- The `IsEligibleForMatchingAsync` lock check (`RideLocked == true → return false`) is not changed.
- `EnrollPassengerAsync`, `LockGroupAsync`, `PassengerConfirmReservationAsync`, and all other matching service methods are not changed.

**Scope:**
All inputs that do NOT trigger `isBugCondition` (i.e., all SignalR events other than `ReservationCreated`, all HTTP endpoints, all background workers) behave identically before and after this fix.

---

## Hypothesized Root Cause

1. **UI — Wrong interaction paradigm**: `showDriverReservationOpportunity` was written using the same Swal pattern as the initial ride-request flow, where blocking the driver is acceptable (driver is idle). Mid-ride, the driver must remain in the navigation view at all times. The fix is to replace the entire function with inline DOM manipulation that never opens an overlay.

2. **Server — Missing stop-count gate**: `FindMatchesAsync` queries only on `Seats <= seatsAvailable` (capacity check on the cab model), but does not count the number of stops already queued in the group. A shared cab can have enough seat capacity but still have too many sequential pickup/drop stops to be operationally sensible. The fix adds a stop count query (`SharedRidePassengers` with `SlotStatus == "Active"`) before the candidate loop.

3. **Server — Missing rejection memory**: `FindMatchesAsync` has no filter for prior `DriverCancelled` reservations. Every 15-second scan tick re-scores all `Pending` candidates from scratch. The fix adds a subquery that excludes any candidate trip where a `DriverCancelled` record exists for the same `(DriverId, CandidateTripId)` pair.

4. **Server — Non-transactional reservation creation**: `CreateReservationAsync` calls `GetActiveReservationForTripAsync` (status `DriverReviewing` or `PassengerPending`) then adds the row — both steps outside a transaction. Two concurrent calls can pass the existence check simultaneously. The fix wraps the entire check-and-insert in `BeginTransactionAsync`, re-reads the candidate trip status and active reservation existence inside the transaction before committing.

---

## Correctness Properties

Property 1: Bug Condition — Inline card replaces Swal modal for ReservationCreated

_For any_ `ReservationCreated` SignalR event arriving on the driver's dashboard while an active shared ride is in progress, the fixed `showDriverReservationOpportunity'(data)` function SHALL render exactly one `<div id="arReservationCard">` element inside the Active Rides left panel (below `#arPassList`), SHALL NOT call `Swal.fire()`, and the card SHALL contain a live countdown timer, Accept button, and Decline button that operate without opening any overlay.

**Validates: Requirements 2.1, 2.2, 2.3, 2.4, 2.5, 2.6**

Property 2: Preservation — All non-ReservationCreated flows unchanged

_For any_ driver dashboard event where `isBugCondition` returns false (i.e., all SignalR events other than `ReservationCreated`, plus all HTTP actions and background workers), the fixed dashboard and services SHALL produce exactly the same observable behavior as the original code, preserving all existing Swal usage, endpoint logic, and SignalR handler behavior.

**Validates: Requirements 3.1, 3.2, 3.3, 3.4, 3.5, 3.6, 3.7, 3.8**

Property 3: Server gate — Stop-count cap prevents over-matching

_For any_ anchor trip whose `SharedRidePassengers` active slot count (seats or stops) equals or exceeds `SharedRideMatchingOptions.StopLimit`, `FindMatchesAsync` SHALL return an empty list without evaluating any candidates.

**Validates: Requirements 2.8**

Property 4: Server gate — Previously-rejected candidates are not re-surfaced

_For any_ candidate trip T where a `SharedRideReservation` with `Status == "DriverCancelled"` exists for the same `(DriverId, T.Trip_ID)` pair, `FindMatchesAsync` SHALL exclude T from the returned candidate list on every subsequent scan tick within the same session.

**Validates: Requirements 2.9**

Property 5: Transactional re-verification prevents double-reservation

_For any_ concurrent pair of `CreateReservationAsync` calls for the same candidate trip, at most one reservation row SHALL be committed; the second call SHALL abort and return `null` without throwing an unhandled exception.

**Validates: Requirements 2.10**

---

## Fix Implementation

### Change 1 — Add `StopLimit` to `SharedRideMatchingOptions`

**File**: `Services/SharedRideMatchingOptions.cs`

**After** the `AverageSpeedKmh` property, add:

```csharp
/// <summary>
/// Maximum number of active passenger slots (stops) allowed in a shared group
/// before further matching is suppressed. Default 4 (2 pickups + 2 drops).
/// Reads from appsettings.json key "SharedRideMatching:StopLimit".
/// </summary>
public int StopLimit { get; set; } = 4;
```

**appsettings.json** — add inside `"SharedRideMatching"`:

```json
"StopLimit": 4
```

---

### Change 2 — Stop-count gate and rejection filter in `FindMatchesAsync`

**File**: `Services/SharedRideMatchingService.cs`

**Method**: `FindMatchesAsync(int anchorTripId, CancellationToken ct)`

**Location**: Immediately after the `seatsAvailable <= 0` early-return check (current ~line 120), insert the two new gates **before** the candidates LINQ query.

**Specific Changes:**

**Gate A — Stop count:**
```csharp
// ── Gate A: stop-count cap ────────────────────────────────────────────────
int activeStops = await _db.SharedRidePassengers
    .Where(p => _db.SharedRideGroups
        .Where(g => g.GroupKey == anchor.SharedRideGroupId)
        .Select(g => g.Id)
        .Contains(p.SharedRideGroupId)
     && p.SlotStatus == "Active")
    .CountAsync(ct);

if (activeStops >= _opts.StopLimit)
{
    _log.LogDebug(
        "FindMatchesAsync: anchor {Id} has {Stops} active stops — at StopLimit {Limit}. Skipping scan.",
        anchorTripId, activeStops, _opts.StopLimit);
    return Array.Empty<MatchCandidate>();
}
```

**Gate B — Previously-rejected candidates:** Replace the candidates LINQ query with:
```csharp
// Collect candidate trip IDs already rejected by this driver
var rejectedIds = await _db.SharedRideReservations
    .Where(r => r.DriverId == anchor.Driver_ID.Value
             && r.Status == "DriverCancelled")
    .Select(r => r.CandidateTripId)
    .Distinct()
    .ToListAsync(ct);

// Find candidate trips: Shared, Pending, same cab type, within window,
// not previously rejected by this driver
var candidates = await _db.Trips
    .Where(t => t.RideMode == "Shared"
             && t.Status == "Pending"
             && t.CabType == anchor.CabType
             && t.Trip_ID != anchorTripId
             && t.RideLocked != true
             && t.Seats <= seatsAvailable
             && t.BookingDate >= cutoff.ToLocalTime()
             && !rejectedIds.Contains(t.Trip_ID))
    .ToListAsync(ct);
```

No other changes to `FindMatchesAsync` or `ScoreCandidate`.

---

### Change 3 — Transactional re-verification in `CreateReservationAsync`

**File**: `Services/SharedRideReservationService.cs`

**Method**: `CreateReservationAsync(int anchorTripId, MatchCandidate candidate, CancellationToken ct)`

**Specific Changes:**

Replace the current beginning of `CreateReservationAsync` (the non-transactional existence check through `_db.SharedRideReservations.Add(res); await _db.SaveChangesAsync(ct);`) with the following transactional block:

```csharp
public async Task<SharedRideReservation?> CreateReservationAsync(
    int anchorTripId, MatchCandidate candidate, CancellationToken ct = default)
{
    using var tx = _db.Database.IsRelational()
        ? await _db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, ct)
        : null;
    try
    {
        // ── Re-verify inside transaction ──────────────────────────────────
        // 1. Check no active reservation already exists for this candidate
        var existing = await _db.SharedRideReservations
            .Where(r => r.CandidateTripId == candidate.CandidateTripId
                     && (r.Status == "DriverReviewing" || r.Status == "PassengerPending"))
            .FirstOrDefaultAsync(ct);

        if (existing != null)
        {
            _log.LogInformation(
                "Reservation already active for CandidateTripId={TripId}. Skipping.",
                candidate.CandidateTripId);
            if (tx != null) await tx.RollbackAsync(ct);
            return existing;
        }

        // 2. Re-verify candidate trip is still Pending
        var candTrip = await _db.Trips.FindAsync(
            new object[] { candidate.CandidateTripId }, ct);
        if (candTrip == null || candTrip.Status != "Pending")
        {
            _log.LogWarning(
                "Candidate trip {CandId} is no longer Pending (status={Status}). Aborting reservation.",
                candidate.CandidateTripId, candTrip?.Status ?? "null");
            if (tx != null) await tx.RollbackAsync(ct);
            return null;
        }

        // 3. Load anchor
        var anchor = await _db.Trips.FindAsync(
            new object[] { anchorTripId }, ct);
        if (anchor == null || !anchor.Driver_ID.HasValue)
        {
            if (tx != null) await tx.RollbackAsync(ct);
            return null;
        }

        // 4. Build and persist reservation
        int seatsInGroup = await _db.Trips
            .Where(t => t.SharedRideGroupId == anchor.SharedRideGroupId
                     && t.Status != "Cancelled"
                     && t.Status != "Completed")
            .SumAsync(t => t.Seats, ct);

        var res = new SharedRideReservation
        {
            ReservationKey   = Guid.NewGuid().ToString("N")[..8],
            AnchorTripId     = anchorTripId,
            CandidateTripId  = candidate.CandidateTripId,
            CandidateUserId  = candidate.CandidateUserId,
            DriverId         = anchor.Driver_ID.Value,
            Status           = "DriverReviewing",
            CreatedAt        = DateTime.UtcNow,
            ExpiresAt        = DateTime.UtcNow.AddSeconds(
                                   _opts.SharedRideReservationTimeoutSeconds),
            DetourKm         = (decimal)candidate.DetourKm,
            EtaMinutes       = (decimal)candidate.EtaMinutes,
            SoloFare         = candidate.SoloFare,
            SharedFare       = candidate.SharedFare,
            ProjectedSavings = candidate.ProjectedSavings,
            Score            = candidate.Score
        };

        _db.SharedRideReservations.Add(res);
        await _db.SaveChangesAsync(ct);

        if (tx != null) await tx.CommitAsync(ct);

        // ── Broadcast (outside transaction) ──────────────────────────────
        var payload = new
        {
            reservationId    = res.Id,
            reservationKey   = res.ReservationKey,
            tripId           = candidate.CandidateTripId,
            pickupLocation   = candTrip.PickupLocation ?? "",
            destination      = candTrip.Destination ?? "",
            pickupLat        = candTrip.PickupLat,
            pickupLng        = candTrip.PickupLng,
            dropLat          = candTrip.DropLat,
            dropLng          = candTrip.DropLng,
            extraDistance    = Math.Round(candidate.DetourKm, 2),
            extraEta         = Math.Round(candidate.EtaMinutes, 1),
            expectedSavings  = Math.Round(candidate.ProjectedSavings, 2),
            driverBonus      = Math.Round(candidate.SharedFare * 0.1m, 2),
            occupancy        = seatsInGroup,
            timeoutSeconds   = _opts.SharedRideReservationTimeoutSeconds
        };

        await _realtime.PublishReservationCreatedAsync(payload, res.DriverId, ct);

        _log.LogInformation(
            "Created SharedRideReservation ID={Id} DriverReviewing for Driver={DriverId}",
            res.Id, res.DriverId);
        return res;
    }
    catch (Exception ex)
    {
        if (tx != null) await tx.RollbackAsync(ct);
        _log.LogError(ex, "CreateReservationAsync failed for candidate {CandId}",
            candidate.CandidateTripId);
        return null;
    }
}
```

Key differences from the original:
- Entire check-and-insert is wrapped in `BeginTransactionAsync(ReadCommitted)`.
- `candTrip.Status != "Pending"` is checked inside the transaction before inserting.
- `anchor` is loaded inside the transaction (was loaded before in a separate check).
- `seatsInGroup` and `payload` construction are unchanged in substance.

---

### Change 4 — Replace `showDriverReservationOpportunity` with inline green card

**File**: `Views/Driver/Dashboard.cshtml`

#### 4a — Add CSS for the inline reservation card

**Location**: Inside the `<style>` block, after the last rule (before `</style>`).

```css
/* ── Inline Shared Reservation Card ─────────────────────────────── */
#arReservationCard {
  display: none;
  border: 1.5px solid #16a34a;
  background: #f0fdf4;
  border-radius: 12px;
  padding: 14px 14px 12px;
  margin-top: 10px;
  font-size: .82rem;
  color: #111;
}
#arReservationCard .arc-kicker {
  font-size: .65rem;
  font-weight: 800;
  text-transform: uppercase;
  letter-spacing: .08em;
  color: #16a34a;
  margin-bottom: 8px;
  display: flex;
  align-items: center;
  gap: 6px;
}
#arReservationCard .arc-kicker::before {
  content: '';
  width: 7px; height: 7px;
  border-radius: 50%;
  background: #16a34a;
  animation: arcPulse 1.4s infinite;
}
@keyframes arcPulse {
  0%,100% { opacity: 1; transform: scale(1); }
  50%      { opacity: .4; transform: scale(1.4); }
}
#arReservationCard .arc-row {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 7px;
  margin: 8px 0;
}
#arReservationCard .arc-cell {
  background: rgba(22,163,74,.08);
  border-radius: 8px;
  padding: 7px 9px;
}
#arReservationCard .arc-cell-lbl {
  font-size: .63rem;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: .04em;
  color: #15803d;
}
#arReservationCard .arc-cell-val {
  font-size: .88rem;
  font-weight: 700;
  margin-top: 2px;
  color: #111;
}
#arReservationCard .arc-loc {
  font-size: .78rem;
  font-weight: 600;
  margin-bottom: 2px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
#arReservationCard .arc-loc-sub {
  font-size: .72rem;
  color: #4b7a5a;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
#arReservationCard .arc-countdown {
  font-size: .78rem;
  font-weight: 700;
  color: #dc2626;
  text-align: right;
  margin-bottom: 8px;
}
#arReservationCard .arc-actions {
  display: flex;
  gap: 8px;
  margin-top: 10px;
}
#arReservationCard .arc-btn-accept {
  flex: 2;
  padding: 9px 12px;
  border-radius: 9px;
  background: #111;
  color: #fff;
  border: none;
  font-size: .8rem;
  font-weight: 700;
  cursor: pointer;
  font-family: inherit;
  transition: background .2s;
}
#arReservationCard .arc-btn-accept:hover { background: #333; }
#arReservationCard .arc-btn-accept:disabled { opacity: .6; cursor: default; }
#arReservationCard .arc-btn-decline {
  flex: 1;
  padding: 9px 12px;
  border-radius: 9px;
  background: transparent;
  color: #dc2626;
  border: 1.5px solid #dc2626;
  font-size: .8rem;
  font-weight: 700;
  cursor: pointer;
  font-family: inherit;
  transition: .2s;
}
#arReservationCard .arc-btn-decline:hover { background: #fef2f2; }
#arReservationCard .arc-btn-decline:disabled { opacity: .6; cursor: default; }
#arReservationCard .arc-waiting {
  display: none;
  text-align: center;
  font-size: .82rem;
  font-weight: 600;
  color: #15803d;
  padding: 8px 0 4px;
}
```

#### 4b — Add the card placeholder `<div>` in the Active Rides left panel HTML

**Location**: In the Active Rides workspace (`<div class="ar-wrap">`), inside the left panel `<div class="ar-panel">`, directly after the `<div id="arPassList" class="ar-pass-list">` element and its closing tag.

```html
<!-- Inline shared reservation card — shown/hidden by JS -->
<div id="arReservationCard" role="region" aria-label="Shared ride opportunity"></div>
```

This element is initially empty and hidden (`display:none` in CSS). The JavaScript function populates and shows it.

#### 4c — Replace `showDriverReservationOpportunity` JavaScript function

**Location**: `Views/Driver/Dashboard.cshtml`, starting at the line `function showDriverReservationOpportunity(data){` (currently ~line 2519).

**Replace the entire function** (from `function showDriverReservationOpportunity(data){` through its closing `}`) with:

```javascript
// ── Inline reservation card helpers ──────────────────────────────────────────
function _removeArReservationCard() {
  var card = document.getElementById('arReservationCard');
  if (!card) return;
  if (card._arcTimer) { clearInterval(card._arcTimer); card._arcTimer = null; }
  card.style.display = 'none';
  card.innerHTML = '';
  card._arcResId = null;
}

function showDriverReservationOpportunity(data) {
  var card = document.getElementById('arReservationCard');
  if (!card) return; // guard: not in Active Rides tab

  // Remove any previously displayed card first
  _removeArReservationCard();

  var timeout  = data.timeoutSeconds || 10;
  var secs     = timeout;
  var resId    = data.reservationId;
  card._arcResId = resId;

  card.innerHTML =
    '<div class="arc-kicker">New Shared Ride Opportunity</div>'
  + '<div class="arc-loc">' + _esc(data.pickupLocation || '') + '</div>'
  + '<div class="arc-loc-sub"><i class="bi bi-arrow-down" aria-hidden="true"></i> '
      + _esc(data.destination || '') + '</div>'
  + '<div class="arc-row">'
  +   '<div class="arc-cell">'
  +     '<div class="arc-cell-lbl">Extra Distance</div>'
  +     '<div class="arc-cell-val">' + (data.extraDistance || 0) + ' km</div>'
  +   '</div>'
  +   '<div class="arc-cell">'
  +     '<div class="arc-cell-lbl">Extra ETA</div>'
  +     '<div class="arc-cell-val">' + (data.extraEta || 0) + ' min</div>'
  +   '</div>'
  +   '<div class="arc-cell">'
  +     '<div class="arc-cell-lbl">Savings</div>'
  +     '<div class="arc-cell-val">₹' + (data.expectedSavings || 0) + '</div>'
  +   '</div>'
  +   '<div class="arc-cell">'
  +     '<div class="arc-cell-lbl">Driver Bonus</div>'
  +     '<div class="arc-cell-val">₹' + (data.driverBonus || 0) + '</div>'
  +   '</div>'
  + '</div>'
  + '<div style="font-size:.75rem;color:#374151;margin-bottom:4px">'
  +   '<i class="bi bi-people-fill" aria-hidden="true"></i> Occupancy: '
  +   '<strong>' + (data.occupancy || 0) + ' co-rider(s)</strong>'
  + '</div>'
  + '<div class="arc-countdown" id="arc-cd-' + resId + '">' + secs + 's remaining</div>'
  + '<div class="arc-actions">'
  +   '<button type="button" class="arc-btn-accept" id="arc-accept-' + resId + '"'
  +     ' onclick="_arcAccept(' + resId + ')" aria-label="Accept shared ride">'
  +     '<i class="bi bi-check-lg" aria-hidden="true"></i> Accept'
  +   '</button>'
  +   '<button type="button" class="arc-btn-decline" id="arc-decline-' + resId + '"'
  +     ' onclick="_arcDecline(' + resId + ')" aria-label="Decline shared ride">Decline'
  +   '</button>'
  + '</div>'
  + '<div class="arc-waiting" id="arc-waiting-' + resId + '">'
  +   '<i class="bi bi-hourglass-split" aria-hidden="true"></i> Waiting for passenger…'
  + '</div>';

  card.style.display = 'block';

  // Switch to Active Rides tab so the card is immediately visible
  if (typeof showTab === 'function') showTab('active', document.getElementById('sbActiveLink'));

  // Countdown timer
  card._arcTimer = setInterval(function () {
    secs--;
    var cdEl = document.getElementById('arc-cd-' + resId);
    if (cdEl) cdEl.textContent = secs + 's remaining';
    if (secs <= 0) {
      clearInterval(card._arcTimer);
      card._arcTimer = null;
      _removeArReservationCard();
    }
  }, 1000);
}

function _arcAccept(resId) {
  var card = document.getElementById('arReservationCard');
  if (!card || card._arcResId !== resId) return;

  // Disable buttons
  var acceptBtn  = document.getElementById('arc-accept-'  + resId);
  var declineBtn = document.getElementById('arc-decline-' + resId);
  var actionsDiv = card.querySelector('.arc-actions');
  var waitingDiv = document.getElementById('arc-waiting-' + resId);

  if (acceptBtn)  { acceptBtn.disabled = true; acceptBtn.textContent = 'Accepting…'; }
  if (declineBtn) { declineBtn.disabled = true; }

  $.post('/Driver/AcceptSharedReservation', { reservationId: resId }, function (r) {
    if (r && r.success) {
      // Stop countdown — waiting state persists until ReservationConfirmed or Expired
      if (card._arcTimer) { clearInterval(card._arcTimer); card._arcTimer = null; }
      var cdEl = document.getElementById('arc-cd-' + resId);
      if (cdEl) cdEl.style.display = 'none';
      if (actionsDiv) actionsDiv.style.display = 'none';
      if (waitingDiv) waitingDiv.style.display = 'block';
    } else {
      // Re-enable if server rejected
      if (acceptBtn)  { acceptBtn.disabled = false; acceptBtn.innerHTML = '<i class="bi bi-check-lg"></i> Accept'; }
      if (declineBtn) { declineBtn.disabled = false; }
      Swal.fire({ toast: true, position: 'top-end', icon: 'error',
        title: 'Could not accept — please try again.',
        showConfirmButton: false, timer: 2500 });
    }
  }).fail(function () {
    if (acceptBtn)  { acceptBtn.disabled = false; acceptBtn.innerHTML = '<i class="bi bi-check-lg"></i> Accept'; }
    if (declineBtn) { declineBtn.disabled = false; }
    Swal.fire({ toast: true, position: 'top-end', icon: 'error',
      title: 'Network error — please retry.',
      showConfirmButton: false, timer: 2500 });
  });
}

function _arcDecline(resId) {
  var card = document.getElementById('arReservationCard');
  if (!card || card._arcResId !== resId) return;
  var declineBtn = document.getElementById('arc-decline-' + resId);
  var acceptBtn  = document.getElementById('arc-accept-'  + resId);
  if (declineBtn) { declineBtn.disabled = true; declineBtn.textContent = 'Declining…'; }
  if (acceptBtn)  { acceptBtn.disabled = true; }

  $.post('/Driver/DeclineSharedReservation', { reservationId: resId }, function () {
    _removeArReservationCard();
  }).fail(function () {
    _removeArReservationCard(); // remove card regardless; server may already have declined
  });
}
```

#### 4d — Update `ReservationExpired` and `ReservationCancelled` SignalR handlers

**Location**: The two existing handlers in Dashboard.cshtml (currently ~lines 2438–2446).

**Replace:**
```javascript
conn.on('ReservationExpired', function(data) {
  Swal.close();
  Swal.fire({toast:true,position:'top-end',icon:'error',title:'Reservation opportunity expired.',showConfirmButton:false,timer:3000});
});
conn.on('ReservationCancelled', function(data) {
  Swal.close();
  Swal.fire({toast:true,position:'top-end',icon:'warning',title:'Passenger B cancelled reservation.',showConfirmButton:false,timer:3000});
});
```

**With:**
```javascript
conn.on('ReservationExpired', function(data) {
  _removeArReservationCard();
  Swal.fire({toast:true,position:'top-end',icon:'info',title:'Shared opportunity expired.',showConfirmButton:false,timer:2500});
});
conn.on('ReservationCancelled', function(data) {
  _removeArReservationCard();
  Swal.fire({toast:true,position:'top-end',icon:'info',title:'Passenger B declined the invite.',showConfirmButton:false,timer:2500});
});
```

Note: `Swal.close()` is removed because there is no longer a Swal modal to close. The toast is kept as a brief non-blocking notification per requirement 2.7.

---

## Testing Strategy

### Validation Approach

The testing strategy follows a two-phase approach: first, surface counterexamples that demonstrate the bug on unfixed code, then verify the fix works correctly and preserves existing behavior.

### Exploratory Bug Condition Checking

**Goal**: Confirm that `showDriverReservationOpportunity` opens a Swal modal before the fix, and confirm that `FindMatchesAsync` and `CreateReservationAsync` exhibit the server-side defects described above.

**Test Plan**: Write tests that (a) invoke `showDriverReservationOpportunity` with a mock `data` object in a headless DOM environment and assert that `Swal.fire` was called; (b) call `FindMatchesAsync` with an anchor trip whose group has ≥ StopLimit active slots and assert a non-empty result is returned on unfixed code; (c) call `CreateReservationAsync` twice concurrently for the same candidate trip on unfixed code and assert two rows are created.

**Test Cases**:
1. **Swal modal test (UI)**: Simulate `ReservationCreated` event → assert `Swal.fire()` is called and `#arReservationCard` is NOT populated. (Will fail on fixed code — confirms the defect is present before fix.)
2. **Stop overflow test**: Build anchor group with 4 active `SharedRidePassenger` slots, call `FindMatchesAsync`, assert result is non-empty on unfixed code (no gate exists).
3. **Rejection re-surface test**: Create `DriverCancelled` reservation for candidate trip, call `FindMatchesAsync`, assert candidate is returned on unfixed code (no filter exists).
4. **Race condition test**: Call `CreateReservationAsync` twice concurrently for same candidate trip (both start before either commits), assert both succeed and create 2 rows on unfixed code.

**Expected Counterexamples**:
- Test 1: `Swal.fire` call count > 0; `document.getElementById('arReservationCard').style.display === 'none'`
- Tests 2–4: absence of the new gate/filter/transaction causes the undesired outcome

### Fix Checking

**Goal**: Verify that after the fix, all four bugs are resolved for inputs where the bug condition holds.

**Pseudocode:**
```
FOR ALL X WHERE isBugCondition(X) DO
  result ← showDriverReservationOpportunity'(X)
  ASSERT Swal.fire NOT called
  ASSERT document.getElementById('arReservationCard').style.display = 'block'
  ASSERT card contains countdown, Accept button, Decline button
END FOR

FOR ALL anchor WHERE activeStops(anchor) >= StopLimit DO
  result ← FindMatchesAsync'(anchor)
  ASSERT result.Count = 0
END FOR

FOR ALL (driver, candidate) WHERE DriverCancelled reservation exists DO
  result ← FindMatchesAsync'(anchor with that driver)
  ASSERT candidate NOT IN result
END FOR

FOR concurrent pair of CreateReservationAsync'(same candidate) DO
  ASSERT reservations created <= 1
END FOR
```

### Preservation Checking

**Goal**: Verify that for all inputs where `isBugCondition` is false, the fixed code produces the same observable behavior as the original.

**Pseudocode:**
```
FOR ALL X WHERE NOT isBugCondition(X) DO
  ASSERT F(X) = F'(X)
  // NewTripRequest cards, TripCancelled Swal, ReservationConfirmed toast,
  // SOS dialog, commission-due block, all unchanged
END FOR
```

**Test Plan**: Use the existing test suite for non-reservation SignalR events. Verify that:
- `NewTripRequest` still adds a card in the Requests tab
- `TripCancelled` still opens a Swal confirmation
- `ReservationConfirmed` still calls `refreshActiveRides` and shows a success toast
- The OTP overlay still functions correctly
- `FindMatchesAsync` still returns valid candidates when stop count < StopLimit and no rejections exist

### Unit Tests

- `SharedRideMatchingOptionsTests`: add test asserting `StopLimit` defaults to 4 and is overridable.
- `FindMatchesAsync` unit test — stop gate: mock DB with 4 active slots, assert empty result.
- `FindMatchesAsync` unit test — rejection filter: seed `DriverCancelled` reservation, assert candidate excluded.
- `CreateReservationAsync` unit test — Pending re-check: pass candidate with Status = "Confirmed", assert returns null and no row inserted.
- UI unit test (Jest/jsdom): assert `showDriverReservationOpportunity` does not call `window.Swal.fire` and populates `#arReservationCard`.
- UI unit test: assert `_arcDecline` removes `#arReservationCard` without any Swal call.
- UI unit test: assert countdown timer auto-removes card when `secs` reaches 0.

### Property-Based Tests

- Generate random active slot counts from 0 to 10; assert `FindMatchesAsync` returns empty list when count ≥ `StopLimit` and non-empty (subject to other gates) when count < `StopLimit`.
- Generate random `SharedRideReservation` status values; assert `CreateReservationAsync` only succeeds when no row with status `DriverReviewing` or `PassengerPending` exists for the same candidate trip.
- Generate random `data` objects for `showDriverReservationOpportunity`; assert card HTML always contains the countdown id, accept button id, and decline button id matching the `reservationId` in the data.

### Integration Tests

- Full driver dashboard integration: simulate `ReservationCreated` SignalR event → verify `#arReservationCard` is visible, verify `#sbActiveLink` tab is active, verify no Swal backdrop in DOM.
- Accept flow: click Accept on inline card → POST to `/Driver/AcceptSharedReservation` → card enters "Waiting for passenger…" state → `ReservationConfirmed` event arrives → card is removed by `_removeArReservationCard` call in refresh flow.
- Expire flow: countdown reaches 0 → card is removed automatically, no Swal modal.
- Decline flow: click Decline → POST to `/Driver/DeclineSharedReservation` → card removed immediately, brief toast shown.
- Server integration: matching worker scan with StopLimit breach → `FindMatchesAsync` returns empty → no `ReservationCreated` event broadcast.
- Server integration: concurrent `CreateReservationAsync` under load test → database constraint or transaction ensures only one row per candidate trip in active state.
