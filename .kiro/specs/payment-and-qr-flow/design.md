# Design Document: Payment & QR Flow

## Overview

This feature enables drivers to save a UPI ID in their profile, manually complete a trip by clicking a button, and trigger a real-time QR-code-based payment flow. When the driver clicks "Complete Trip", a payment URL is generated and a QR code is shown on the driver's dashboard. The passenger scans the QR, pays via any UPI app, then submits — which fires a SignalR `PaymentConfirmed` event that shows "Payment Successful" on the driver's screen. After the driver presses OK, the map resets to show only the driver's current location.

The feature builds entirely on the existing smartRide stack: ASP.NET Core MVC, SignalR (`TripHub`), EF Core, `QrService`, `PaymentTokenService`, `DriverViewModel` (with `UpiId` / `QrCodePath`), and the `Payment` model. No new migrations are required — all database columns already exist.

---

## Architecture

```mermaid
graph TD
    A[Driver Dashboard\nDashboard.cshtml] -->|POST /Driver/CompleteRide| B[DriverController\nCompleteRide]
    B -->|Creates Payment row\nStatus=Pending| C[(EF Core\nPayments table)]
    B -->|GenerateToken| D[PaymentTokenService]
    D -->|HMAC-SHA256 signed token| B
    B -->|SendAsync PaymentRequested| E[TripHub / SignalR]
    E -->|Passenger_{userId}| F[Passenger Browser\nUser Dashboard]
    F -->|QR scanned / opens URL| G[GET /Payment/Pay/token]
    G --> H[PaymentController\nPay]
    H -->|Renders QR + UPI ID| F
    F -->|POST /Payment/ConfirmPayment| I[PaymentController\nConfirmPayment]
    I -->|Payment.Status = Paid| C
    I -->|SendAsync PaymentConfirmed| E
    E -->|Driver_{driverId}| A
    A -->|Shows Payment Successful\nSweetAlert2| J[Driver Dismisses OK]
    J -->|resetMapToDriverOnly| K[Leaflet map reset]
```

---

## Sequence Diagrams

### Main Flow: Complete Trip → Payment → Map Reset

```mermaid
sequenceDiagram
    participant DR as Driver Browser
    participant DC as DriverController
    participant PTS as PaymentTokenService
    participant DB as EF Core / SQL
    participant HUB as TripHub (SignalR)
    participant PB as Passenger Browser
    participant PC as PaymentController

    DR->>DC: POST /Driver/CompleteRide?id={tripId}
    DC->>DB: trip.Status = "Completed"
    DC->>DB: INSERT Payment (Status=Pending, Method=UPI)
    DC->>PTS: GenerateToken(tripId, fare)
    PTS-->>DC: signed token (30-min TTL)
    DC->>HUB: SendAsync("PaymentRequested", {tripId, amount, driverUpiId, paymentUrl, token})
    DC-->>DR: JSON { success, paymentUrl, paymentToken }
    DR->>DR: showPaymentQrOverlay(paymentUrl, token)

    PB->>HUB: [already listening on Passenger_{userId}]
    HUB-->>PB: PaymentRequested event
    PB->>PB: Redirect to /Payment/Pay/{token}

    PB->>PC: GET /Payment/Pay/{token}
    PC->>PTS: ValidateToken(token)
    PTS-->>PC: { IsValid=true, tripId, amount }
    PC->>DB: Load Payment + Trip + Driver
    PC-->>PB: Pay.cshtml (UPI ID + QR img + amount)

    PB->>PC: POST /Payment/ConfirmPayment {token, txRef}
    PC->>PTS: ValidateToken(token)
    PC->>DB: Payment.Status = "Paid", PaidAt = utcNow
    PC->>HUB: SendAsync("PaymentConfirmed", {tripId, amount, paidAt}) → Driver_{driverId}
    PC->>HUB: SendAsync("PaymentConfirmed", {tripId, amount, paidAt}) → Passenger_{userId}
    PC-->>PB: { success, redirectUrl }

    HUB-->>DR: PaymentConfirmed event
    DR->>DR: Swal "Payment Successful" (OK button)
    DR->>DR: resetMapToDriverOnly()
```

### UPI ID Save Flow

```mermaid
sequenceDiagram
    participant DR as Driver Browser
    participant DC as DriverController
    participant QR as QrService
    participant FS as wwwroot/qr/

    DR->>DC: POST /Driver/EditProfile (UpiId changed)
    DC->>QR: GenerateUpiQrAsync(driverId, upiId, name)
    QR->>FS: HTTP GET Google Charts API → PNG bytes
    QR->>FS: Write driver_{id}.png
    QR-->>DC: "/qr/driver_{id}.png"
    DC->>DB: driver.UpiId = upiId, driver.QrCodePath = path
    DC-->>DR: EditProfile view with QR preview + Copy QR Link
```

---

## Components and Interfaces

### Component 1: DriverController — UPI Profile Save

**Purpose**: Persist the driver's UPI ID and regenerate the static QR PNG whenever the UPI ID changes.

**Interface** (existing, already implemented):
```csharp
[HttpPost]
Task<IActionResult> EditProfile(DriverViewModel updatedDriver)
// Saves Name, CarModel, LicenseNo, Experience, UpiId.
// When UpiId changes → calls QrService.GenerateUpiQrAsync → sets driver.QrCodePath.
```

**Responsibilities**:
- Validate driver session via `HttpContext.Session.GetString("UserEmail")`
- Diff `updatedDriver.UpiId` against stored value; only regenerate QR on change
- Store trimmed UPI ID and web-relative QR path in EF Core
- Surface success/error messages to the `EditProfile` view

---

### Component 2: DriverController — Complete Ride

**Purpose**: Manually mark a trip (or shared-ride group) as Completed, create `Payment` rows, generate signed payment URLs, and broadcast `PaymentRequested` to passengers via SignalR.

**Interface** (existing, already implemented):
```csharp
[HttpPost]
IActionResult CompleteRide(int id)
// Returns JSON: { success, message, paymentUrl, paymentToken }
```

**Responsibilities**:
- Guard: driver session + trip ownership check
- Mark all trips in a shared group (or single trip) as `"Completed"`
- Insert a `Payment` row (`Status="Pending"`, `Method="UPI"`) per trip — idempotent
- Call `PaymentTokenService.GenerateToken(tripId, fare)` for each trip
- Broadcast `PaymentRequested` to each `Passenger_{userId}` group with `{tripId, amount, driverUpiId, qrCodePath, paymentUrl, paymentToken}`
- Return `paymentUrl` and `paymentToken` to the driver's JavaScript

---

### Component 3: Driver Dashboard — Payment QR Overlay (Frontend)

**Purpose**: Show a modal overlay on the driver's dashboard containing a dynamically generated QR image, a URL copy button, and a live "Waiting for payment…" state that resolves when `PaymentConfirmed` arrives via SignalR.

**Interface** (JavaScript functions in `Dashboard.cshtml`):
```typescript
function completeRide(tripId: number): void
// Calls POST /Driver/CompleteRide, then showPaymentQrOverlay()

function showPaymentQrOverlay(paymentUrl: string, token: string): void
// Renders QR (via Google Charts or QRCode.js) + copy button inside a SweetAlert2 modal
// Starts polling fallback: GET /Payment/Status/{tripId} every 5 s

function onPaymentConfirmed(data: { tripId, amount, paidAt }): void
// SignalR handler: closes overlay, shows "Payment Successful" Swal, then calls resetMapToDriverOnly()

function resetMapToDriverOnly(): void
// Clears all Leaflet layers/routes; re-centers map on driver's current GPS position
```

**Responsibilities**:
- Display QR image using the `paymentUrl` returned from `CompleteRide` (Google Charts QR or `QRCode.js`)
- Provide "Copy URL" button using `navigator.clipboard.writeText(paymentUrl)`
- Subscribe to `PaymentConfirmed` SignalR event on `Driver_{driverId}` group
- Implement polling fallback (`GET /Payment/Status/{tripId}`) in case SignalR message is missed
- On confirmation: close overlay → show success Swal → call `resetMapToDriverOnly()`
- `resetMapToDriverOnly()`: remove route polylines, passenger/destination markers; show only driver's geolocation marker

---

### Component 4: PaymentController — Passenger Pay Page

**Purpose**: Render the passenger-facing pay page (QR + UPI ID + fare + transaction ref input), and process payment confirmation.

**Interface** (existing, already implemented):
```csharp
[HttpGet] IActionResult Pay(string token)
// Validates token → renders Pay.cshtml with PayViewModel

[HttpPost] Task<IActionResult> ConfirmPayment(ConfirmPaymentRequest req)
// Validates token + txRef → marks Payment Paid → broadcasts PaymentConfirmed via SignalR
```

**Responsibilities**:
- Token validation (HMAC-SHA256 + expiry check) via `PaymentTokenService`
- Load `Payment` with `Trip` + `Driver` navigation properties
- Guard idempotency: already-Paid payments return success without re-writing
- Broadcast `PaymentConfirmed` to both `Driver_{driverId}` and `Passenger_{userId}` groups
- Return `redirectUrl` pointing to the rating page

---

### Component 5: QrService

**Purpose**: Generate a UPI QR code PNG for a driver and persist it under `wwwroot/qr/`.

**Interface** (existing):
```csharp
Task<string> GenerateUpiQrAsync(int driverId, string upiId, string payeeName, decimal amount = 0)
// Returns web-relative path "/qr/driver_{driverId}.png"
```

**Responsibilities**:
- Build UPI deep-link: `upi://pay?pa=...&pn=...&cu=INR`
- Fetch QR PNG from Google Charts API (`chart.googleapis.com/chart?cht=qr`)
- Write PNG to `wwwroot/qr/driver_{id}.png` (overwrite on regeneration)

---

### Component 6: PaymentTokenService

**Purpose**: Sign and validate payment tokens that authorize a one-time payment page access.

**Interface** (existing):
```csharp
string GenerateToken(int tripId, decimal amount)
// Produces URL-safe Base64(HMAC-SHA256) token with 30-min TTL

TokenValidationResult ValidateToken(string token)
// Returns { IsValid, TripId, Amount } or TokenValidationResult.Invalid
```

---

## Data Models

### DriverViewModel (existing — relevant fields)

```csharp
public class DriverViewModel
{
    public int    DriverId    { get; set; }
    public string? Name       { get; set; }
    public string? UpiId      { get; set; }  // e.g. "drivername@okaxis"
    public string? QrCodePath { get; set; }  // e.g. "/qr/driver_42.png"
    // ... other fields
}
```

**Validation Rules**:
- `UpiId` max 100 chars, format `handle@provider` (client-side hint only; no server-side regex enforcement in current code)
- `QrCodePath` max 300 chars; nullable — absent when UPI ID has never been saved

---

### Payment (existing)

```csharp
public class Payment
{
    public int     Payment_ID           { get; set; }
    public int     Trip_ID              { get; set; }
    public decimal AmountCharged        { get; set; }
    public decimal OriginalFare         { get; set; }
    public decimal DiscountAmount       { get; set; }
    public string  PaymentMethod        { get; set; } = "Cash";  // set to "UPI" on completion
    public string  Status               { get; set; } = "Pending"; // Pending → Paid
    public string? TransactionReference { get; set; }  // filled by passenger on submit
    public DateTime  CreatedAt          { get; set; }
    public DateTime? PaidAt             { get; set; }
    public TripModel? Trip              { get; set; }
}
```

**Status lifecycle**: `Pending` (on CompleteRide) → `Paid` (on ConfirmPayment)

**Validation Rules**:
- `TransactionReference` 1–50 chars (enforced in `PaymentController.ConfirmPayment`)
- Idempotency: if `Status == "Paid"` already, return success without overwriting

---

### PayViewModel (existing)

```csharp
public class PayViewModel
{
    public int     TripId     { get; set; }
    public decimal Amount     { get; set; }
    public string  DriverName { get; set; }
    public string  UpiId      { get; set; }
    public string  Token      { get; set; }
}
```

---

## Algorithmic Pseudocode

### Algorithm 1: Complete Trip (DriverController.CompleteRide)

```pascal
PROCEDURE CompleteRide(tripId)
  INPUT: tripId (int), driverId from session
  OUTPUT: JSON { success, paymentUrl, paymentToken }

  SEQUENCE
    driverId ← Session["DriverId"]
    IF driverId IS NULL THEN RETURN { success=false, message="Please Login" } END IF

    trip ← DB.Trips.Find(tripId)
    IF trip IS NULL THEN RETURN { success=false, message="Ride not found" } END IF
    IF trip.Driver_ID ≠ driverId THEN RETURN { success=false, message="Not your ride" } END IF

    // Collect all trips in shared group (or just this one)
    IF trip.SharedRideGroupId IS NOT NULL THEN
      tripsToComplete ← DB.Trips WHERE SharedRideGroupId = trip.SharedRideGroupId
                                   AND Driver_ID = driverId
    ELSE
      tripsToComplete ← [trip]
    END IF

    // Mark completed
    FOR EACH t IN tripsToComplete DO
      t.Status ← "Completed"
    END FOR

    // Create payment rows (idempotent)
    FOR EACH t IN tripsToComplete DO
      IF NOT DB.Payments.Any(p => p.Trip_ID = t.Trip_ID) THEN
        fare ← Parse(t.TotalFare)
        DB.Payments.Add({ Trip_ID=t.Trip_ID, Status="Pending",
                          AmountCharged=fare, PaymentMethod="UPI",
                          CreatedAt=UtcNow })
      END IF
    END FOR

    DB.SaveChanges()

    // Generate signed URLs and notify passengers
    firstPaymentUrl ← ""
    FOR EACH t IN tripsToComplete DO
      fare   ← Parse(t.TotalFare)
      token  ← PaymentTokenService.GenerateToken(t.Trip_ID, fare)
      url    ← $"{scheme}://{host}/Payment/Pay/{token}"
      IF firstPaymentUrl = "" THEN firstPaymentUrl ← url END IF

      SignalR.Clients["Passenger_{t.User_ID}"].SendAsync("PaymentRequested", {
        tripId=t.Trip_ID, amount=fare,
        driverName=driver.Name, driverUpiId=driver.UpiId,
        qrCodePath=driver.QrCodePath, paymentUrl=url, paymentToken=token
      })
    END FOR

    RETURN { success=true, paymentUrl=firstPaymentUrl, paymentToken=firstToken }
  END SEQUENCE
END PROCEDURE
```

**Preconditions**:
- `driverId` is a valid session value
- `tripId` references an existing trip assigned to `driverId`
- `trip.Status` is `"Started"` or `"Confirmed"` (not already `"Completed"`)

**Postconditions**:
- All trips in group have `Status = "Completed"`
- A `Payment` row with `Status = "Pending"` exists for each trip
- `PaymentRequested` has been sent to each affected passenger's SignalR group
- Response contains `paymentUrl` for the driver's overlay to display

**Loop Invariant** (payment creation loop):
- At each iteration, all previously processed trips already have a Payment row

---

### Algorithm 2: Driver QR Overlay Display (Dashboard.cshtml JS)

```pascal
PROCEDURE showPaymentQrOverlay(paymentUrl, token, tripId)
  INPUT: paymentUrl (string), token (string), tripId (int)

  SEQUENCE
    // Generate QR from URL
    qrImageUrl ← GoogleCharts.QrEndpoint(paymentUrl)

    // Render SweetAlert2 modal
    modal ← Swal.fire({
      html: QrImage(qrImageUrl) + CopyUrlButton(paymentUrl),
      title: "Waiting for payment...",
      showConfirmButton: false,
      allowOutsideClick: false
    })

    // Start polling fallback every 5 seconds
    pollInterval ← setInterval(() => {
      status ← GET /Payment/Status/{tripId}
      IF status = "Paid" THEN
        clearInterval(pollInterval)
        onPaymentConfirmed({ tripId })
      END IF
    }, 5000)

    // SignalR will also call onPaymentConfirmed if message arrives first
  END SEQUENCE
END PROCEDURE

PROCEDURE onPaymentConfirmed(data)
  INPUT: data { tripId, amount, paidAt }

  SEQUENCE
    clearInterval(pollInterval)   // cancel polling
    Swal.close()                  // dismiss QR overlay

    Swal.fire({
      icon: "success",
      title: "Payment Successful",
      text: "₹" + data.amount + " received",
      confirmButtonText: "OK"
    }).then(() => {
      resetMapToDriverOnly()
    })
  END SEQUENCE
END PROCEDURE

PROCEDURE resetMapToDriverOnly()
  SEQUENCE
    // Remove all Leaflet layers except base tile layer
    map.eachLayer(layer => {
      IF layer IS NOT TileLayer THEN map.removeLayer(layer) END IF
    })

    // Remove routing control if present
    IF routingControl IS NOT NULL THEN
      map.removeControl(routingControl)
      routingControl ← NULL
    END IF

    // Re-center on driver's current position
    navigator.geolocation.getCurrentPosition(pos => {
      driverLatLng ← [pos.coords.latitude, pos.coords.longitude]
      driverMarker ← L.circleMarker(driverLatLng, { radius=10, fillColor="#000" }).addTo(map)
      map.setView(driverLatLng, 15)
    })
  END SEQUENCE
END PROCEDURE
```

**Preconditions**:
- `paymentUrl` is a valid HTTPS URL containing the signed token
- `conn` (SignalR connection) is in `Connected` state and driver is in `Driver_{driverId}` group

**Postconditions** (after `resetMapToDriverOnly`):
- Leaflet map contains only the tile layer and a single driver location marker
- No route polylines, passenger markers, or destination markers remain
- Map is centered on the driver's current geolocation at zoom ≈ 15

---

### Algorithm 3: Confirm Payment (PaymentController.ConfirmPayment)

```pascal
PROCEDURE ConfirmPayment(token, transactionReference)
  INPUT: token (string), transactionReference (string)
  OUTPUT: HTTP 200 { success, redirectUrl } or 400 { success=false, message }

  SEQUENCE
    // Validate inputs
    IF transactionReference IS EMPTY OR length > 50 THEN
      RETURN 400 { success=false, message="Transaction reference 1–50 chars" }
    END IF

    validation ← PaymentTokenService.ValidateToken(token)
    IF NOT validation.IsValid THEN
      RETURN 400 { success=false, message="Invalid or expired payment link" }
    END IF

    payment ← DB.Payments.Include(Trip).FirstOrDefault(p => p.Trip_ID = validation.TripId)
    IF payment IS NULL THEN
      RETURN 404 { success=false, message="Payment record not found" }
    END IF

    // Idempotency guard
    IF payment.Status = "Paid" THEN
      RETURN 200 { success=true, alreadyConfirmed=true }
    END IF

    // Mark paid
    payment.Status               ← "Paid"
    payment.PaidAt               ← UtcNow
    payment.TransactionReference ← transactionReference.Trim()
    payment.PaymentMethod        ← "UPI"
    DB.SaveChanges()

    // Broadcast to driver and passenger
    driverId ← payment.Trip.Driver_ID
    userId   ← payment.Trip.User_ID
    payload  ← { tripId=validation.TripId, amount=validation.Amount, paidAt=payment.PaidAt }

    SignalR.Clients["Driver_{driverId}"].SendAsync("PaymentConfirmed", payload)
    SignalR.Clients["Passenger_{userId}"].SendAsync("PaymentConfirmed", payload)

    RETURN 200 { success=true, redirectUrl="/User/Rate/{validation.TripId}" }
  END SEQUENCE
END PROCEDURE
```

**Preconditions**:
- `token` is a valid HMAC-SHA256 signed string generated by `PaymentTokenService`
- `transactionReference` is non-empty (passenger filled in their UPI transaction ID)

**Postconditions**:
- `Payment.Status = "Paid"`, `PaidAt` is set, `TransactionReference` is stored
- Both `Driver_{driverId}` and `Passenger_{userId}` SignalR groups have received `PaymentConfirmed`
- Passenger is redirected to the trip rating page

**Loop Invariants**: N/A (no loops)

---

## Key Functions with Formal Specifications

### `DriverController.CompleteRide(int id)`

**Preconditions**:
- Session contains a valid `DriverId`
- `Trip` with `id` exists and `Trip.Driver_ID == driverId`
- `Trip.Status` is not already `"Completed"`

**Postconditions**:
- `∀ t ∈ tripsToComplete: t.Status = "Completed"`
- `∀ t ∈ tripsToComplete: ∃ p ∈ Payments where p.Trip_ID = t.Trip_ID ∧ p.Status = "Pending"`
- `PaymentRequested` has been sent to `Passenger_{t.User_ID}` for all affected trips
- Response JSON contains non-empty `paymentUrl` and `paymentToken`

---

### `PaymentTokenService.GenerateToken(int tripId, decimal amount)`

**Preconditions**:
- `tripId > 0`
- `amount >= 0`
- `_secret` is non-empty (configured)

**Postconditions**:
- Returns a non-empty URL-safe Base64 string
- `ValidateToken(result).IsValid = true` until 30 minutes have elapsed
- `ValidateToken(result).TripId = tripId`
- `ValidateToken(result).Amount = amount`

---

### `PaymentTokenService.ValidateToken(string token)`

**Preconditions**:
- `token` may be any string (including null/empty — handled gracefully)

**Postconditions**:
- Returns `IsValid = false` if token is null, empty, malformed, tampered, or expired
- Returns `IsValid = true` with correct `TripId` and `Amount` iff token was produced by `GenerateToken` and is within TTL
- Never throws; catches all format exceptions internally

---

### `QrService.GenerateUpiQrAsync(int driverId, string upiId, string payeeName)`

**Preconditions**:
- `driverId > 0`
- `upiId` is non-null and non-whitespace
- `payeeName` is non-null
- `wwwroot/qr/` directory is writable

**Postconditions**:
- File `wwwroot/qr/driver_{driverId}.png` exists and contains a valid QR PNG
- Returns web-relative path `"/qr/driver_{driverId}.png"`
- On Google Charts API failure: throws `HttpRequestException` (caller catches and keeps old path)

---

### `resetMapToDriverOnly()` (JavaScript)

**Preconditions**:
- Leaflet `map` object is initialized
- `navigator.geolocation` is available in the browser

**Postconditions**:
- Map contains only the base tile layer and one `L.circleMarker` at driver's current GPS position
- No route polylines, passenger markers, or destination markers present on the map
- Map view is centered on driver's current location at zoom level 15

---

## Example Usage

### 1. Driver Saves UPI ID

```html
<!-- EditProfile.cshtml form field (already implemented) -->
<input name="UpiId" placeholder="yourname@upi" value="driver42@okaxis" />
<!-- On submit → POST /Driver/EditProfile -->
<!-- Server regenerates QR if UpiId changed, shows preview in page -->
```

---

### 2. Driver Manually Completes a Trip

```javascript
// Dashboard.cshtml — existing completeRide() function
async function completeRide(tripId) {
    const res = await fetch(`/Driver/CompleteRide?id=${tripId}`, { method: 'POST' });
    const data = await res.json();
    if (data.success) {
        // Show QR overlay — driver sees this while waiting for passenger to pay
        showPaymentQrOverlay(data.paymentUrl, data.paymentToken, tripId);
    }
}
```

---

### 3. Driver QR Overlay (to be added to Dashboard.cshtml)

```javascript
function showPaymentQrOverlay(paymentUrl, token, tripId) {
    const qrSrc = `https://chart.googleapis.com/chart?chs=250x250&cht=qr`
                + `&chl=${encodeURIComponent(paymentUrl)}&choe=UTF-8`;

    Swal.fire({
        title: 'Waiting for Payment...',
        html: `
          <img src="${qrSrc}" style="width:200px;height:200px;border-radius:12px"/>
          <p style="margin:10px 0 6px;font-size:.85rem;color:#666">
            Passenger scans this QR to pay via UPI
          </p>
          <button onclick="navigator.clipboard.writeText('${paymentUrl}')"
                  style="padding:6px 14px;border-radius:8px;border:1px solid #ddd;
                         font-size:.78rem;cursor:pointer;background:#f8f8f8">
            📋 Copy Payment URL
          </button>`,
        showConfirmButton: false,
        allowOutsideClick: false
    });

    // Polling fallback in case SignalR message is missed
    window._paymentPollInterval = setInterval(async () => {
        const r = await fetch(`/Payment/Status/${tripId}`);
        const d = await r.json();
        if (d.status === 'Paid') {
            clearInterval(window._paymentPollInterval);
            onPaymentConfirmed({ tripId });
        }
    }, 5000);
}

// SignalR handler — wired up in existing connection.on() block
connection.on('PaymentConfirmed', (data) => {
    clearInterval(window._paymentPollInterval);
    Swal.close();
    Swal.fire({
        icon: 'success',
        title: 'Payment Successful',
        text: `₹${data.amount} received`,
        confirmButtonText: 'OK'
    }).then(() => resetMapToDriverOnly());
});

function resetMapToDriverOnly() {
    // Clear all Leaflet layers except tiles
    map.eachLayer(layer => {
        if (!(layer instanceof L.TileLayer)) map.removeLayer(layer);
    });
    if (routingControl) { map.removeControl(routingControl); routingControl = null; }

    // Show only driver location
    navigator.geolocation.getCurrentPosition(pos => {
        const latlng = [pos.coords.latitude, pos.coords.longitude];
        L.circleMarker(latlng, { radius: 10, fillColor: '#000', color: '#fff',
                                  weight: 3, fillOpacity: 1 })
         .addTo(map).bindPopup('Your Location').openPopup();
        map.setView(latlng, 15);
    });
}
```

---

### 4. Passenger Payment Confirmation

```javascript
// Pay.cshtml — existing confirmPayment() function
async function confirmPayment() {
    const txRef = document.getElementById('txRef').value.trim();
    const response = await fetch('/Payment/ConfirmPayment', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token: paymentToken, transactionReference: txRef })
    });
    const data = await response.json();
    if (data.success) {
        // "Payment Successful" shown on driver side via SignalR
        // Passenger is redirected to rating page
        window.location = data.redirectUrl;
    }
}
```

---

## Correctness Properties

These properties define invariants that must hold throughout the system. They inform both automated testing and manual verification.

### Property 1: Token round-trip fidelity
`∀ tripId > 0, amount ≥ 0: ValidateToken(GenerateToken(tripId, amount)).TripId = tripId ∧ .Amount = amount`

**Validates: Requirements 1.1, 1.2**

### Property 2: Token expiry
`∀ token generated at time t: ValidateToken(token) at time t + 31 min → IsValid = false`

**Validates: Requirements 1.3**

### Property 3: Token tamper-resistance
`∀ token T, ∀ mutation M(T) ≠ T: ValidateToken(M(T)).IsValid = false`

**Validates: Requirements 1.4**

### Property 4: Token null-safety
`ValidateToken(null) = IsValid(false)` and `ValidateToken("") = IsValid(false)`

**Validates: Requirements 1.4**

### Property 5: Payment confirmation idempotency
Calling `ConfirmPayment` twice with the same valid token sets `Payment.Status = "Paid"` exactly once; second call returns `alreadyConfirmed = true`

**Validates: Requirements 3.4**

### Property 6: Payment row completeness
After `CompleteRide(tripId)` succeeds, `∃ p ∈ Payments: p.Trip_ID = tripId ∧ p.Status ≠ null`

**Validates: Requirements 2.1**

### Property 7: No duplicate payment row
`CompleteRide` called twice on the same trip does not insert a second `Payment` row

**Validates: Requirements 2.2**

### Property 8: Payment amount consistency
`Payment.AmountCharged = decimal.Parse(Trip.TotalFare)` after `CompleteRide`

**Validates: Requirements 2.3**

### Property 9: QR regenerated on UPI ID change
If `updatedDriver.UpiId ≠ driver.UpiId`, then after `EditProfile`, `driver.QrCodePath` is a valid web-relative path pointing to an existing PNG file

**Validates: Requirements 4.1, 4.2**

### Property 10: QR stable when UPI ID unchanged
If `updatedDriver.UpiId = driver.UpiId`, then `driver.QrCodePath` is unchanged (no unnecessary HTTP call to Google Charts)

**Validates: Requirements 4.3**

### Property 11: Clean map state after reset
After `resetMapToDriverOnly()` executes, the Leaflet map contains exactly one marker (driver location circle) and zero polylines

**Validates: Requirements 5.1**

### Property 12: Driver receives PaymentConfirmed
After `ConfirmPayment` succeeds, `PaymentConfirmed` has been sent to `Driver_{driverId}` exactly once

**Validates: Requirements 3.6**

### Property 13: Passenger receives PaymentConfirmed
After `ConfirmPayment` succeeds, `PaymentConfirmed` has been sent to `Passenger_{userId}` exactly once

**Validates: Requirements 3.6**

---

## Error Handling

### Error Scenario 1: Driver Has No UPI ID When Completing a Trip

**Condition**: `driver.UpiId` is null or empty when `CompleteRide` is called  
**Response**: `CompleteRide` still succeeds — it creates the `Payment` row and generates the payment URL. The `PaymentRequested` SignalR event includes `driverUpiId: ""`. The passenger's Pay page shows "UPI ID not available" (existing `Pay.cshtml` logic handles this).  
**Recovery**: Driver should save a UPI ID via `EditProfile` before the next trip. The QR overlay on the driver side still renders the payment URL (passenger can type the UPI ID manually into their UPI app).

---

### Error Scenario 2: Google Charts API Unavailable During QR Generation

**Condition**: `QrService.GenerateUpiQrAsync` throws `HttpRequestException`  
**Response**: `DriverController.EditProfile` catches the exception silently (existing `try/catch`). `driver.QrCodePath` retains its previous value (or remains null). The profile is still saved.  
**Recovery**: Driver sees the existing warning banner: "QR code is generating — save your profile again to refresh." Retrying `EditProfile` will reattempt generation.

---

### Error Scenario 3: Payment Token Expired Before Passenger Pays

**Condition**: Passenger opens the payment URL more than 30 minutes after `CompleteRide` was called  
**Response**: `PaymentController.Pay` returns the `PayError` view with message "This payment link has expired or is invalid. Please ask your driver to share a new link."  
**Recovery**: Driver must call `CompleteRide` again for that trip, or an admin can manually mark the payment. (Note: the `Payment` row remains in `"Pending"` state; it is not automatically failed.)

---

### Error Scenario 4: Duplicate `CompleteRide` Call (Network Retry)

**Condition**: Driver's browser sends `CompleteRide` twice due to network retry  
**Response**: Second call finds `Payment` row already exists (`paymentExists = true`) and skips insertion. Trip status write is idempotent (`"Completed"` → `"Completed"`). A second `PaymentRequested` SignalR event will be fired.  
**Recovery**: Passenger UI should guard against duplicate `PaymentRequested` events (e.g., checking if payment page is already open / already paid).

---

### Error Scenario 5: SignalR `PaymentConfirmed` Message Dropped

**Condition**: Driver's SignalR connection is temporarily broken when `PaymentConfirmed` is sent  
**Response**: The 5-second polling fallback (`GET /Payment/Status/{tripId}`) detects `"Paid"` status and calls `onPaymentConfirmed()`.  
**Recovery**: Within at most 5 seconds after the connection is restored (or after the next poll fires), the driver's overlay closes and map resets.

---

### Error Scenario 6: Trip Not Assigned to Current Driver

**Condition**: `CompleteRide` called with a `tripId` belonging to a different driver  
**Response**: `CompleteRide` returns HTTP 403 `{ success: false, message: "This ride is not assigned to you" }`.  
**Recovery**: Client shows an error toast; no state is modified.

---

## Testing Strategy

### Unit Testing Approach

- **`PaymentTokenService`**: Property-based tests (using `xUnit` + custom generators or a library) for P1–P4. Cover round-trip fidelity, expiry boundary, HMAC tamper cases, null/empty input.
- **`QrService`**: Mock `IHttpClientFactory` to test that the UPI URI format is correct and that the PNG is written to the expected path. Test overwrite behavior (same driver ID, different UPI ID).
- **`PaymentController.ConfirmPayment`**: Unit test idempotency (P5), token validation delegation, SignalR broadcast calls (mock `IHubContext<TripHub>`).
- **`DriverController.CompleteRide`**: Test that `Payment` rows are created exactly once per trip (P6, P7), amount consistency (P8), shared-ride group handling.

### Property-Based Testing Approach

**Property Test Library**: xUnit with a custom `Arbitrary` or `FsCheck` (via `FsCheck.Xunit`)

Key properties to automate:
- P1: For any `(int tripId, decimal amount)` with valid ranges, token round-trips cleanly
- P2: Tokens generated with an expired TTL (using the `internal` test constructor of `PaymentTokenService`) fail validation
- P3: Any single-character mutation of a valid token produces `IsValid = false`
- P7: Calling `CompleteRide` logic multiple times on the same `tripId` never inserts more than one `Payment` row

### Integration Testing Approach

- End-to-end flow test using `WebApplicationFactory<Program>`:
  1. POST `/Driver/CompleteRide` → assert `Payment` row created, response contains `paymentUrl`
  2. GET `/Payment/Pay/{token}` → assert 200, correct driver/amount displayed
  3. POST `/Payment/ConfirmPayment` → assert Payment row updated, SignalR mock receives `PaymentConfirmed`
  4. POST `/Payment/ConfirmPayment` again (idempotency) → assert 200 with `alreadyConfirmed = true`

---

## Performance Considerations

- **QR generation is async and non-blocking**: `QrService.GenerateUpiQrAsync` uses `HttpClient` asynchronously. The Google Charts API call is made only when the UPI ID changes, not on every profile view.
- **Static QR file caching**: The generated PNG at `/qr/driver_{id}.png` is served as a static file by ASP.NET Core's static file middleware, benefiting from browser and CDN caching. A cache-buster query string (`?v={ticks}`) is appended in `EditProfile.cshtml` to force reload after regeneration.
- **Payment URL QR on-the-fly**: The driver dashboard generates the payment QR by constructing a Google Charts URL client-side — no additional server round-trip required. Alternatively, `QRCode.js` can be used for fully offline QR rendering.
- **SignalR over polling**: The primary notification path (`PaymentConfirmed`) uses SignalR WebSocket — no continuous polling under normal conditions. The 5-second HTTP polling fallback only activates on missed messages.
- **Token validation is O(1)**: HMAC-SHA256 + Base64 decode is constant time; no database lookup is needed to validate a token.

---

## Security Considerations

- **HMAC-SHA256 token integrity**: The payment token encodes `tripId`, `amount`, and an expiry timestamp, signed with a server-side secret (`PaymentToken:Secret` from config). Any tampering with these fields invalidates the signature.
- **Constant-time HMAC comparison**: `PaymentTokenService.ValidateToken` uses `CryptographicOperations.FixedTimeEquals` to prevent timing attacks.
- **30-minute TTL**: Payment URLs expire automatically, limiting the window for replay attacks.
- **No session required for passenger payment**: The token is the sole auth mechanism for the pay page, enabling payment from any device (e.g., passenger's phone after scanning the QR). This is by design and acceptable because the token encodes the exact trip and amount.
- **Driver session required for `CompleteRide` and `Payment/Status`**: Both endpoints verify `DriverId` from the server-side session.
- **UPI ID stored server-side only**: The UPI ID is read from the database at payment time; it is not embedded in the signed token (avoids exposing it in URLs).
- **Transaction reference input**: Length-limited to 50 chars and trimmed before storage to prevent injection via oversized inputs.
- **QR PNG served as static file**: The PNG file is written server-side by a trusted service, not by user input. File names are deterministic (`driver_{id}.png`) and cannot be traversed by a user.

---

## Dependencies

| Dependency | Purpose | Already in project |
|---|---|---|
| ASP.NET Core MVC | Controller routing, views | ✅ |
| SignalR (`TripHub`) | Real-time `PaymentRequested` / `PaymentConfirmed` events | ✅ |
| EF Core | `Payment`, `TripModel`, `DriverViewModel` persistence | ✅ |
| `QrService` | Generate UPI QR PNG via Google Charts API | ✅ |
| `PaymentTokenService` | HMAC-SHA256 signed payment tokens | ✅ |
| SweetAlert2 | Driver overlay modals (QR display, success dialog) | ✅ (CDN in Dashboard.cshtml) |
| Leaflet.js | Map reset to driver-only view | ✅ (CDN in Dashboard.cshtml) |
| Google Charts QR API | Render QR from URL (no key required) | ✅ (used in QrService) |
| `QRCode.js` _(optional)_ | Client-side fallback for offline QR rendering | ❌ (not required if Google Charts is available) |
