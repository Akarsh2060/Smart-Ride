# Design Document: Payment & Rating Feature

## Overview

This feature has two tightly-coupled parts:

1. **QR Payment Flow Fix** — the current implementation generates a QR code whose URL is a `localhost` address, which cannot be scanned by a passenger's phone. The fix replaces the scan-based flow with a copy-and-share URL approach: the driver copies the payment link from their UI and sends it to the passenger (e.g., via the existing in-app trip chat). The passenger opens the URL in their browser, sees the pre-filled fare, and completes the UPI payment. The driver's screen polls for confirmation and displays a loading indicator while waiting, then shows a "Payment Successful" banner before redirecting to the driver dashboard.

2. **Post-Ride Rating System** — after payment is confirmed the passenger is automatically redirected to a rating page for that trip. They can leave 1–5 stars and an optional text comment. On submission the rating is persisted to a new `TripRating` table and the driver's `AverageRating` is recalculated. The driver's dashboard surfaces their updated average rating.

The two flows are connected via a `PaymentConfirmed` SignalR event that triggers both the driver's success screen and the passenger's redirect to the rating page.

---

## Architecture

```mermaid
graph TD
    subgraph Passenger Browser
        P1[Trip Active Page] -->|PaymentRequested event| P2[Payment URL Modal]
        P2 -->|opens link| P3[Pay Page /Payment/Pay/:token]
        P3 -->|POST /Payment/ConfirmPayment| P4[Rating Page /User/Rate/:tripId]
    end

    subgraph Driver Browser
        D1[Active Ride Panel] -->|POST /Driver/CompleteRide| D2[Awaiting Payment Spinner]
        D2 -->|PaymentConfirmed SignalR| D3[Payment Success Banner]
        D3 -->|redirect after 2 s| D4[Driver Dashboard]
    end

    subgraph ASP.NET Core Server
        API1[PaymentController]
        API2[DriverController]
        API3[UserController - Rate endpoint]
        HUB[TripHub SignalR]
        DB[(SQL Server / EF Core)]
    end

    P3 --> API1
    API1 -->|update Payment.Status| DB
    API1 -->|PaymentConfirmed| HUB
    HUB -->|PaymentConfirmed| D2
    HUB -->|PaymentConfirmed| P3
    P4 --> API3
    API3 -->|insert TripRating + update AverageRating| DB
```

---

## Sequence Diagrams

### Payment Flow

```mermaid
sequenceDiagram
    participant D as Driver UI
    participant S as Server (ASP.NET)
    participant H as TripHub (SignalR)
    participant P as Passenger Browser

    D->>S: POST /Driver/CompleteRide(tripId)
    S->>S: Mark trip Completed; create pending Payment row
    S->>S: Generate signed PaymentToken (HMAC, 30 min TTL)
    S-->>D: { success, paymentUrl, paymentToken }
    D->>D: Show "Copy Payment URL" button + spinner

    Note over D: Driver copies URL, shares via chat

    P->>S: GET /Payment/Pay/{token}
    S->>S: Validate token; load Payment row
    S-->>P: Render Pay page (fare pre-filled, driver UPI shown)

    P->>S: POST /Payment/ConfirmPayment(token, txRef)
    S->>S: Update Payment(Status=Paid, PaidAt, TransactionReference)
    S->>H: SendAsync("PaymentConfirmed", { tripId, amount })
    H-->>D: PaymentConfirmed event
    H-->>P: PaymentConfirmed event

    D->>D: Hide spinner → show "Payment Successful ✓"
    D->>D: Redirect to /Driver/Dashboard after 2 s

    P->>P: Redirect to /User/Rate/{tripId}
```

### Rating Flow

```mermaid
sequenceDiagram
    participant P as Passenger Browser
    participant S as Server (ASP.NET)
    participant DB as Database

    P->>S: GET /User/Rate/{tripId}
    S->>S: Validate session; load trip + driver info
    S-->>P: Render rating page (driver name, trip summary)

    P->>S: POST /User/SubmitRating(tripId, stars, comment)
    S->>DB: INSERT TripRating(TripId, UserId, Stars, Comment)
    S->>DB: UPDATE DriverViewModel.AverageRating = AVG(stars for driver)
    S-->>P: Redirect to /User/Dashboard
```

---

## Components and Interfaces

### PaymentController (new)

**Purpose**: Handles the shareable payment page and payment confirmation.

```csharp
public interface IPaymentController
{
    // GET  /Payment/Pay/{token}
    IActionResult Pay(string token);

    // POST /Payment/ConfirmPayment
    Task<IActionResult> ConfirmPayment(ConfirmPaymentRequest request);

    // GET  /Payment/Status/{tripId}  (polled by driver as fallback)
    IActionResult GetPaymentStatus(int tripId);
}
```

**Responsibilities**:
- Validate the signed payment token (HMAC-SHA256 over `tripId:amount:expiry`).
- Load the `Payment` and `TripModel` rows and render a self-contained payment page.
- On confirmation, set `Payment.Status = "Paid"` and fire `PaymentConfirmed` via SignalR.
- Return `400` if the token is expired or tampered.

### DriverController (modified)

**Purpose**: `CompleteRide` is extended to generate a payment URL instead of sending a QR image path.

```csharp
// Existing method — extended return payload
{
    success: bool,
    message: string,
    paymentUrl: string,       // NEW: absolute URL passenger opens
    paymentToken: string      // NEW: for driver-side polling fallback
}
```

### UserController (modified — new Rate endpoints)

```csharp
public interface IRatingEndpoints
{
    // GET  /User/Rate/{tripId}
    IActionResult RatePage(int tripId);

    // POST /User/SubmitRating
    Task<IActionResult> SubmitRating(SubmitRatingRequest request);
}
```

### TripHub (modified — new event)

```csharp
// Server → both driver and passenger groups
await _hubContext.Clients
    .Group($"Driver_{driverId}")
    .SendAsync("PaymentConfirmed", payload);

await _hubContext.Clients
    .Group($"Passenger_{userId}")
    .SendAsync("PaymentConfirmed", payload);
```

---

## Data Models

### New: TripRating

```csharp
public class TripRating
{
    [Key]
    public int Rating_ID { get; set; }

    public int Trip_ID { get; set; }
    [ForeignKey(nameof(Trip_ID))]
    public TripModel? Trip { get; set; }

    public int Passenger_ID { get; set; }       // FK → UserModel.User_ID
    public int Driver_ID { get; set; }           // FK → DriverViewModel.DriverId

    [Range(1, 5)]
    public int Stars { get; set; }

    [MaxLength(500)]
    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

### Modified: Payment (no schema change, clarified usage)

```csharp
// Existing columns repurposed / clarified:
// TransactionReference — stores the UPI transaction ID entered by passenger
// Status              — "Pending" → "Paid"  (or "Failed")
// PaidAt              — set when ConfirmPayment succeeds

// NEW virtual column (not persisted) — payment token lives only in memory/session
```

### Modified: DriverViewModel

```csharp
// Existing field updated by rating submission
public double AverageRating { get; set; } = 4.5;  // recalculated on each new rating
```

### Database Schema Changes Summary

| Table | Change |
|---|---|
| `TripRatings` (new) | Full schema above |
| `Payments` | No structural change; flow now uses `TransactionReference` for UPI tx ID |
| `Drivers` | `AverageRating` already present — updated on each rating |

---

## API Endpoints

| Method | Route | Auth | Description |
|--------|-------|------|-------------|
| `POST` | `/Driver/CompleteRide` | Driver session | Mark trip done; return payment URL |
| `GET`  | `/Payment/Pay/{token}` | Token (no session) | Show payment page to passenger |
| `POST` | `/Payment/ConfirmPayment` | Token | Mark payment paid; fire SignalR |
| `GET`  | `/Payment/Status/{tripId}` | Driver session | Polling fallback for payment status |
| `GET`  | `/User/Rate/{tripId}` | Passenger session | Show rating page |
| `POST` | `/User/SubmitRating` | Passenger session | Persist rating; update driver avg |

---

## Algorithmic Pseudocode

### Algorithm 1: GeneratePaymentToken

```pascal
ALGORITHM GeneratePaymentToken(tripId, amount, secret)
INPUT:  tripId   : integer
        amount   : decimal
        secret   : string (HMAC key from appsettings)
OUTPUT: token    : string (URL-safe Base64)

BEGIN
    expiry  ← UtcNow + 30 minutes
    payload ← "{tripId}:{amount}:{expiry.Ticks}"

    hmac   ← HMAC_SHA256(payload, secret)
    token  ← Base64UrlEncode(payload + "." + hmac)

    RETURN token
END
```

**Preconditions**:
- `tripId > 0` and trip exists with `Status = "Completed"`
- `amount > 0`
- `secret` is non-empty and stored only in server-side config

**Postconditions**:
- Returned token encodes tripId, amount, and expiry verifiably
- Token is URL-safe (no `+`, `/`, `=` characters)
- Token expires after 30 minutes

### Algorithm 2: ValidatePaymentToken

```pascal
ALGORITHM ValidatePaymentToken(token, secret)
INPUT:  token  : string
        secret : string
OUTPUT: result : { valid: bool, tripId: int, amount: decimal }

BEGIN
    parts  ← Base64UrlDecode(token).Split(".")

    IF parts.Length ≠ 2 THEN
        RETURN { valid: false }
    END IF

    payload    ← parts[0]
    givenHmac  ← parts[1]
    expected   ← HMAC_SHA256(payload, secret)

    IF givenHmac ≠ expected THEN
        RETURN { valid: false }          // tampered
    END IF

    fields ← payload.Split(":")         // [tripId, amount, expiryTicks]

    IF UtcNow.Ticks > fields[2].ToLong() THEN
        RETURN { valid: false }          // expired
    END IF

    RETURN { valid: true, tripId: fields[0].ToInt(), amount: fields[1].ToDecimal() }
END
```

**Preconditions**:
- `token` is a non-null, non-empty string

**Postconditions**:
- If `valid = true`, `tripId` and `amount` match the values embedded at generation time
- A tampered or expired token always returns `valid = false`
- No database call is needed to validate the token

**Loop Invariants**: N/A (no loops)

### Algorithm 3: ConfirmPayment (server action)

```pascal
ALGORITHM ConfirmPayment(token, txRef, hubContext, dbContext)
INPUT:  token      : string
        txRef      : string (UPI transaction reference from passenger)
        hubContext : IHubContext<TripHub>
        dbContext  : ApplicationDbContext
OUTPUT: HTTP response

BEGIN
    result ← ValidatePaymentToken(token, secret)

    IF NOT result.valid THEN
        RETURN HTTP 400 "Invalid or expired payment link"
    END IF

    payment ← dbContext.Payments
                .Include(p => p.Trip)
                .FirstOrDefault(p => p.Trip_ID = result.tripId)

    IF payment = null THEN
        RETURN HTTP 404 "Payment record not found"
    END IF

    IF payment.Status = "Paid" THEN
        RETURN HTTP 200 "Already paid"   // idempotent
    END IF

    payment.Status               ← "Paid"
    payment.PaidAt               ← UtcNow
    payment.TransactionReference ← txRef
    dbContext.SaveChanges()

    driverId ← payment.Trip.Driver_ID
    userId   ← payment.Trip.User_ID

    payload ← { tripId: result.tripId, amount: result.amount, paidAt: UtcNow }

    AWAIT hubContext.Clients.Group("Driver_" + driverId).SendAsync("PaymentConfirmed", payload)
    AWAIT hubContext.Clients.Group("Passenger_" + userId).SendAsync("PaymentConfirmed", payload)

    RETURN HTTP 200 { success: true, redirectUrl: "/User/Rate/" + result.tripId }
END
```

**Preconditions**:
- Token is valid and unexpired
- `txRef` is non-empty (the passenger's UPI reference number)

**Postconditions**:
- `Payment.Status = "Paid"` exactly once (idempotent on re-submit)
- `PaymentConfirmed` SignalR event is broadcast to both driver and passenger groups
- Driver's UI transitions from spinner to success screen
- Passenger's browser is directed to the rating page

### Algorithm 4: DriverPaymentPolling (client-side JavaScript)

```pascal
ALGORITHM PollPaymentStatus(tripId, intervalMs = 5000, timeoutMs = 600000)
INPUT:  tripId     : integer
        intervalMs : integer (5 s default)
        timeoutMs  : integer (10 min timeout)
OUTPUT: side-effect on UI

BEGIN
    elapsed ← 0
    showSpinner()

    WHILE elapsed < timeoutMs DO
        response ← AWAIT fetch("/Payment/Status/" + tripId)
        data     ← AWAIT response.json()

        IF data.status = "Paid" THEN
            hideSpinner()
            showPaymentSuccess()
            AWAIT sleep(2000)
            window.location ← "/Driver/Dashboard"
            RETURN
        END IF

        AWAIT sleep(intervalMs)
        elapsed ← elapsed + intervalMs
    END WHILE

    hideSpinner()
    showTimeoutError("Payment confirmation timed out. Please check manually.")
END
```

**Preconditions**:
- Driver is on the active-ride panel with a valid `tripId`
- The driver's SignalR connection is preferred (polling is a fallback)

**Postconditions**:
- If payment is confirmed, driver is redirected to dashboard within 2 s of confirmation
- If timeout is reached, an error message is shown without crashing the page

**Loop Invariants**:
- `elapsed` increases by exactly `intervalMs` on each iteration
- Spinner remains visible while `elapsed < timeoutMs` and status ≠ "Paid"

### Algorithm 5: SubmitRating

```pascal
ALGORITHM SubmitRating(tripId, passengerId, stars, comment, dbContext)
INPUT:  tripId      : integer
        passengerId : integer
        stars       : integer  ∈ [1..5]
        comment     : string?  (optional, max 500 chars)
        dbContext   : ApplicationDbContext
OUTPUT: HTTP response

BEGIN
    // Guard: trip must belong to this passenger and be Completed
    trip ← dbContext.Trips.Find(tripId)

    IF trip = null OR trip.User_ID ≠ passengerId THEN
        RETURN HTTP 403 "Forbidden"
    END IF

    IF trip.Status ≠ "Completed" THEN
        RETURN HTTP 400 "Trip is not completed"
    END IF

    // Guard: prevent duplicate ratings
    existing ← dbContext.TripRatings
                    .FirstOrDefault(r => r.Trip_ID = tripId AND r.Passenger_ID = passengerId)

    IF existing ≠ null THEN
        RETURN HTTP 409 "Already rated"
    END IF

    // Persist rating
    rating ← new TripRating {
        Trip_ID      = tripId,
        Passenger_ID = passengerId,
        Driver_ID    = trip.Driver_ID ?? 0,
        Stars        = stars,
        Comment      = comment?.Trim(),
        CreatedAt    = UtcNow
    }
    dbContext.TripRatings.Add(rating)
    dbContext.SaveChanges()

    // Recalculate driver average
    driverId ← trip.Driver_ID ?? 0
    IF driverId > 0 THEN
        avgStars ← dbContext.TripRatings
                        .Where(r => r.Driver_ID = driverId)
                        .Average(r => r.Stars)

        driver ← dbContext.Drivers.Find(driverId)
        IF driver ≠ null THEN
            driver.AverageRating ← Math.Round(avgStars, 2)
            dbContext.SaveChanges()
        END IF
    END IF

    RETURN HTTP 200 { success: true, redirectUrl: "/User/Dashboard" }
END
```

**Preconditions**:
- `stars ∈ [1, 5]` (validated server-side)
- `tripId` belongs to `passengerId` and has `Status = "Completed"`
- Payment for the trip has `Status = "Paid"` (enforced by the UI flow; optionally assert server-side)

**Postconditions**:
- Exactly one `TripRating` row per (tripId, passengerId) pair
- `DriverViewModel.AverageRating` reflects the true average of all ratings for that driver
- Passenger is redirected to their dashboard

**Loop Invariants**: N/A (no explicit loops; EF LINQ Average is set-based)

---

## Key Functions with Formal Specifications

### PaymentController.Pay(string token)

```csharp
IActionResult Pay(string token)
```

**Preconditions**:
- `token` is non-null
- Request is unauthenticated (no session required — the token is the auth)

**Postconditions**:
- If token valid → renders `Pay.cshtml` with `PayViewModel { TripId, Amount, DriverName, UpiId }`
- If token invalid/expired → returns `BadRequest` view with friendly error message
- No database mutation occurs in `GET Pay`

### PaymentController.ConfirmPayment(ConfirmPaymentRequest)

```csharp
Task<IActionResult> ConfirmPayment(ConfirmPaymentRequest req)
// req: { Token, TransactionReference }
```

**Preconditions**:
- `req.Token` passes `ValidatePaymentToken`
- `req.TransactionReference` is non-null and non-empty
- `Payment.Status == "Pending"` (or idempotent if already "Paid")

**Postconditions**:
- `Payment.Status == "Paid"` and `Payment.PaidAt` is set
- SignalR `PaymentConfirmed` is sent to both `Driver_{driverId}` and `Passenger_{userId}` groups
- Returns JSON `{ success: true, redirectUrl }` to passenger's AJAX call

### UserController.SubmitRating(SubmitRatingRequest)

```csharp
Task<IActionResult> SubmitRating(SubmitRatingRequest req)
// req: { TripId, Stars, Comment }
```

**Preconditions**:
- Passenger session is active (`UserId` in session)
- `1 ≤ req.Stars ≤ 5`
- No existing `TripRating` for this `(TripId, PassengerId)` pair

**Postconditions**:
- New `TripRating` row inserted
- `DriverViewModel.AverageRating` updated atomically
- Returns redirect to `/User/Dashboard`

---

## Error Handling

### Expired / Invalid Payment Token

**Condition**: Passenger opens the URL more than 30 minutes after it was generated, or the URL was tampered with.

**Response**: `GET /Payment/Pay/{token}` renders a friendly error page: "This payment link has expired or is invalid. Please ask your driver to share a new link."

**Recovery**: Driver uses the "Regenerate Link" button on their active-ride panel (calls `POST /Driver/CompleteRide` again or a dedicated endpoint), which issues a fresh token.

### Duplicate Payment Confirmation

**Condition**: Passenger submits `ConfirmPayment` twice (double-tap, network retry).

**Response**: Server checks `Payment.Status == "Paid"` before updating. If already paid, returns HTTP 200 with `{ success: true, alreadyConfirmed: true }`. No duplicate DB write.

**Recovery**: Passenger is redirected to the rating page as normal.

### Duplicate Rating Submission

**Condition**: Passenger hits "Submit" twice or navigates back to the rating page.

**Response**: Server returns HTTP 409. The rating page shows "You've already rated this trip."

**Recovery**: Passenger is redirected to `/User/Dashboard`.

### SignalR Not Connected (Driver Polling Fallback)

**Condition**: Driver's SignalR connection drops before `PaymentConfirmed` is received.

**Response**: The client-side polling loop (`/Payment/Status/{tripId}`) catches the confirmation within the next poll interval (≤5 s).

**Recovery**: Seamless — the driver sees the success screen via polling without noticing the SignalR failure.

### Payment Timeout

**Condition**: Passenger doesn't open the link within 10 minutes.

**Response**: Driver's UI displays: "Waiting for payment... If the passenger hasn't paid, you can share the link again."

**Recovery**: Driver copies and re-shares the same link (still valid for 30 min from generation) or regenerates if expired.

---

## Testing Strategy

### Unit Testing Approach

Test the token generation and validation logic in isolation.

- `GeneratePaymentToken` with valid inputs produces a URL-safe, non-empty string.
- `ValidatePaymentToken` with a freshly generated token returns `valid = true` with correct `tripId` and `amount`.
- A tampered payload returns `valid = false`.
- A token with a past expiry tick returns `valid = false`.
- `SubmitRating` with `stars < 1` or `stars > 5` is rejected.

### Property-Based Testing Approach

**Property Test Library**: fast-check (TypeScript, for client-side logic) or a C# port such as FsCheck.

**Properties to test**:

- `∀ tripId ∈ ℤ⁺, amount ∈ ℝ⁺ : Validate(Generate(tripId, amount)).tripId = tripId`
- `∀ token : tamper(token) ≠ token → Validate(tamper(token)).valid = false`
- `∀ expired_token : Validate(expired_token).valid = false`
- `∀ stars ∉ [1..5] : SubmitRating returns non-success`

### Integration Testing Approach

- Full round-trip: `CompleteRide` → token generated → `Pay` page renders with correct fare → `ConfirmPayment` → `Payment.Status = "Paid"` in DB → SignalR event fired.
- Full rating round-trip: `SubmitRating` → `TripRating` row inserted → `DriverViewModel.AverageRating` updated correctly.
- Concurrent `ConfirmPayment` calls for the same token do not create duplicate `Payment` rows (test with `Task.WhenAll`).

---

## Security Considerations

- **Token integrity**: The HMAC-SHA256 key is stored only in `appsettings.json` (or environment variable). Never embedded in the client.
- **Token expiry**: 30-minute TTL prevents stale links from being used hours later.
- **No session required for Pay page**: The token is the sole auth mechanism for the pay page — the passenger does not need a SmartRide account.
- **Rating authorization**: `SubmitRating` checks that `Trip.User_ID == session UserId` to prevent one passenger rating on behalf of another.
- **No plain-text amounts in URL**: The token encodes the amount inside the signed payload, so the URL cannot be trivially modified to change the amount.
- **One rating per trip per passenger**: Enforced at the database level via a unique index on `(Trip_ID, Passenger_ID)` in `TripRatings`.

---

## Performance Considerations

- **Polling interval**: 5-second interval for the driver's fallback polling is a reasonable trade-off. SignalR push will arrive first in the normal case.
- **AverageRating recalculation**: A SQL `AVG()` over `TripRatings` for a single driver is fast at typical driver scale (hundreds of ratings). No caching needed for the MVP.
- **Token validation**: Pure in-memory HMAC — O(1), no DB call. Ensures the Pay page loads instantly.

---

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

The following properties must hold universally across all valid inputs.

### Property 1: Token round-trip fidelity

*For any* positive integer `tripId` and positive decimal `amount`, generating a PaymentToken and then validating it must recover the original `tripId` and `amount` exactly, and the fare displayed on the PayPage must equal `amount`.

**Validates: Requirements 1.2, 2.1**

### Property 2: Token tamper resistance

*For any* valid PaymentToken, applying any mutation (flipping a byte, changing a character, truncating, extending) that results in a different string must cause `TokenValidator` to return `valid = false`.

**Validates: Requirements 8.2, 8.4**

### Property 3: Token expiry enforcement

*For any* PaymentToken generated at time T with a 30-minute TTL, evaluating `ValidatePaymentToken` at any UTC instant after T + 30 minutes must return `valid = false`.

**Validates: Requirements 1.3, 8.3**

### Property 4: Payment idempotence

*For any* valid payment token `t`, calling `ConfirmPayment(t)` N times (N ≥ 1) must result in exactly one `Payment` row with `Status = "Paid"` — never zero, never more than one.

**Validates: Requirements 3.4**

### Property 5: Star rating bounds

*For any* integer `stars`: if `stars ∈ [1, 5]` then `SubmitRating(stars)` must succeed; if `stars ∉ [1, 5]` then `SubmitRating(stars)` must return a failure response.

**Validates: Requirements 6.1, 6.2**

### Property 6: Comment length validation

*For any* string `comment`: if `comment.Length ∈ [1, 500]` then the rating submission must be accepted; if `comment.Length > 500` then the submission must be rejected with HTTP 400.

**Validates: Requirements 6.3, 6.4**

### Property 7: Rating persistence round-trip

*For any* valid rating submission `(tripId, passengerId, stars, comment)`, after `SubmitRating` succeeds, querying `TripRatings` for that `(Trip_ID, Passenger_ID)` pair must return exactly one row with identical `Stars` and `Comment` values.

**Validates: Requirements 6.5**

### Property 8: One rating per (trip, passenger)

*For any* `(tripId, passengerId)` pair, after one successful rating submission, a second `SubmitRating` call for the same pair must return HTTP 409, and no additional `TripRating` row must be inserted.

**Validates: Requirements 6.6, 8.5**

### Property 9: Average rating correctness

*For any* driver `d` with a non-empty list of ratings `[v₁, v₂, …, vₙ]`, after all ratings are submitted `d.AverageRating` must equal `Round(Σvᵢ / n, 2)`.

**Validates: Requirements 7.1**

### Property 10: Rating ownership enforcement

*For any* `(passengerId, tripId)` pair where `Trip.User_ID ≠ passengerId`, calling `SubmitRating` must return HTTP 403 and must not insert any `TripRating` row.

**Validates: Requirements 6.7, 5.2**

### Property 11: Completed-trip guard

*For any* trip whose `Status ≠ "Completed"`, calling `SubmitRating` must return HTTP 400 and must not insert any `TripRating` row.

**Validates: Requirements 6.8, 5.3**

---

## Dependencies

- **SignalR** (`Microsoft.AspNetCore.SignalR`) — already in use; extended with `PaymentConfirmed` event.
- **Entity Framework Core** — existing ORM; new `TripRating` entity requires a migration.
- **System.Security.Cryptography** (`HMACSHA256`) — built-in to .NET; no new packages.
- **QrService** — existing service; no changes needed (QR display is removed from the driver flow).
