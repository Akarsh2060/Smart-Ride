# Implementation Plan: Payment & Rating

## Overview

Implement the Payment & Rating feature in two phases:

1. **QR Payment Flow Fix** — replace the broken localhost QR-scan flow with a signed-URL copy-and-share approach. `DriverController.CompleteRide` generates a HMAC-SHA256 `PaymentToken` and returns an absolute payment URL. A new `PaymentController` serves the payment page and processes confirmation, broadcasting a `PaymentConfirmed` SignalR event on success.

2. **Post-Ride Rating System** — after the passenger confirms payment they are redirected to a rating page (`GET /User/Rate/{tripId}`). On submission a `TripRating` row is inserted and `DriverViewModel.AverageRating` is recalculated atomically in the same transaction.

All code targets the existing ASP.NET Core / EF Core / SQL Server stack already in use.

---

## Tasks

- [x] 1. Add `TripRating` entity, EF migration, and DbContext registration
  - [x] 1.1 Create `Models/TripRating.cs` with all fields from the design (`Rating_ID`, `Trip_ID`, `Passenger_ID`, `Driver_ID`, `Stars`, `Comment`, `CreatedAt`) and data annotations (`[Range(1,5)]`, `[MaxLength(500)]`)
    - Add a `[ForeignKey]` navigation property to `TripModel`
    - _Requirements: 6.5, 7.1_
  - [x] 1.2 Register `DbSet<TripRating> TripRatings` in `ApplicationDbContext` and configure a unique index on `(Trip_ID, Passenger_ID)` inside `OnModelCreating` to enforce the one-rating-per-trip-per-passenger constraint
    - _Requirements: 6.6, 8.5_
  - [ ] 1.3 Scaffold and apply an EF Core migration (`AddTripRatings`) that creates the `TripRatings` table with the unique index
    - Run `dotnet ef migrations add AddTripRatings` and `dotnet ef database update`
    - _Requirements: 6.5, 7.1_

- [ ] 2. Implement `PaymentTokenService` (HMAC-SHA256 token generation & validation)
  - [ ] 2.1 Create `Services/PaymentTokenService.cs` implementing `GenerateToken(int tripId, decimal amount)` and `ValidateToken(string token)` following the pseudocode in the design document
    - Read the signing key exclusively from `IConfiguration` (key `"PaymentToken:Secret"`) — never from client input
    - `GenerateToken`: build payload `"{tripId}:{amount}:{expiry.Ticks}"`, compute HMAC-SHA256, Base64UrlEncode the concatenation `"{payload}.{hmac}"`
    - `ValidateToken`: Base64UrlDecode → split on `"."` → recompute HMAC → compare → check expiry ticks → return `TokenValidationResult { IsValid, TripId, Amount }`
    - _Requirements: 1.2, 1.3, 1.4, 8.1, 8.2, 8.3_
  - [ ]* 2.2 Write property test for `PaymentTokenService` — Property 1: Token round-trip fidelity
    - **Property 1: Token round-trip fidelity**
    - For any positive `tripId` and positive `amount`, `ValidateToken(GenerateToken(tripId, amount))` must return `IsValid = true` with matching `TripId` and `Amount`
    - Use FsCheck (install `FsCheck.Xunit`) and generate arbitrary positive integers and positive decimals
    - **Validates: Requirements 1.2, 2.1**
  - [ ]* 2.3 Write property test for `PaymentTokenService` — Property 2: Token tamper resistance
    - **Property 2: Token tamper resistance**
    - For any valid token string, replacing any single character at any position with a different character must cause `ValidateToken` to return `IsValid = false`
    - **Validates: Requirements 8.2, 8.4**
  - [ ]* 2.4 Write property test for `PaymentTokenService` — Property 3: Token expiry enforcement
    - **Property 3: Token expiry enforcement**
    - Generate a token with a back-dated expiry (TTL set to `-1 minutes` via a test-only overload or by manipulating ticks), then call `ValidateToken` — must return `IsValid = false`
    - **Validates: Requirements 1.3, 8.3**

- [ ] 3. Modify `DriverController.CompleteRide` to generate and return the payment URL
  - [ ] 3.1 Inject `PaymentTokenService` and `IHttpContextAccessor` (or pass base URL via `IConfiguration`) into `DriverController`; update the constructor
    - _Requirements: 1.1_
  - [ ] 3.2 Refactor `CompleteRide` to: create a `Payment` row (`Status = "Pending"`) for each completed trip, call `PaymentTokenService.GenerateToken(tripId, fare)`, build the absolute URL `$"{scheme}://{host}/Payment/Pay/{token}"`, and return it in the JSON response as `paymentUrl`
    - Return shape: `{ success, message, paymentUrl, paymentToken }`
    - Keep the existing `PaymentRequested` SignalR notification so the passenger sees the modal
    - Return HTTP 400/403 if the trip is not found, not in `"Started"` status, or not assigned to the calling driver
    - _Requirements: 1.1, 1.5, 1.7, 1.8_

- [ ] 4. Create `PaymentController` with `Pay`, `ConfirmPayment`, and `GetPaymentStatus` actions
  - [ ] 4.1 Create `Controllers/PaymentController.cs` with `GET Pay(string token)` that validates the token via `PaymentTokenService`, loads the `Payment` row (with `.Include(p => p.Trip.Driver)`), and renders `Views/Payment/Pay.cshtml`
    - If token invalid/expired: return the error view with the message from Requirement 2.2/2.3
    - If already paid: return an informational view (Requirement 2.6)
    - Pass a `PayViewModel { TripId, Amount, DriverName, UpiId }` to the view
    - No session/auth required on this action
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 8.4, 8.5_
  - [ ] 4.2 Add `POST ConfirmPayment(ConfirmPaymentRequest req)` to `PaymentController` implementing Algorithm 3 from the design: validate token, check idempotency (`Payment.Status == "Paid"` → return `{ success: true, alreadyConfirmed: true }`), set `Status = "Paid"`, `PaidAt`, `TransactionReference`, save, broadcast `PaymentConfirmed` SignalR to `Driver_{driverId}` and `Passenger_{userId}`, return `{ success: true, redirectUrl: "/User/Rate/{tripId}" }`
    - Validate `TransactionReference`: non-empty, 1–50 chars (return HTTP 400 on failure)
    - Return HTTP 400 for invalid/expired token
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6_
  - [ ] 4.3 Add `GET GetPaymentStatus(int tripId)` to `PaymentController` (driver-session guarded) that returns `{ status }` for the payment row associated with the trip
    - _Requirements: 4.4, 4.5_
  - [ ]* 4.4 Write property test for `ConfirmPayment` — Property 4: Payment idempotence
    - **Property 4: Payment idempotence**
    - Calling `ConfirmPayment` N ≥ 1 times with the same valid token must result in exactly one `Payment` row with `Status = "Paid"` and all subsequent calls returning `{ alreadyConfirmed: true }` without additional DB writes
    - Use an in-memory EF Core context for isolation
    - **Validates: Requirements 3.4**

- [ ] 5. Create `Views/Payment/Pay.cshtml` and the payment error/already-paid views
  - [ ] 5.1 Create `Views/Payment/Pay.cshtml` rendering the `PayViewModel`: read-only fare amount input, driver UPI ID display (or "UPI ID not available" fallback), UPI transaction reference text input, and a submit button that POSTs to `/Payment/ConfirmPayment` via AJAX; on success navigate to `redirectUrl`
    - Fare field must be `readonly` (Requirement 2.5)
    - No SmartRide session required (Requirement 2.4)
    - _Requirements: 2.1, 2.4, 2.5, 8.4_
  - [ ] 5.2 Create `Views/Payment/PayError.cshtml` with the "This payment link has expired or is invalid. Please ask your driver to share a new link." message and `Views/Payment/AlreadyPaid.cshtml` with the already-completed message
    - _Requirements: 2.2, 2.3, 2.6_

- [ ] 6. Update the driver active-ride panel UI
  - [ ] 6.1 In the driver dashboard view (or its partial), add a "Copy Payment URL" button that appears after `CompleteRide` succeeds; wire it to copy `paymentUrl` to the clipboard via `navigator.clipboard.writeText`
    - _Requirements: 1.5, 1.6_
  - [ ] 6.2 Implement the driver-side `PaymentConfirmed` SignalR handler: hide the loading spinner, display "Payment Successful ✓" banner, then `setTimeout(() => window.location = '/Driver/Dashboard', 2000)`
    - _Requirements: 4.1, 4.2, 4.3_
  - [ ] 6.3 Implement the polling fallback (`PollPaymentStatus`) in JavaScript following Algorithm 4 from the design: poll `GET /Payment/Status/{tripId}` every 5 seconds, timeout after 10 minutes, show "Payment confirmation timed out." on timeout
    - Start polling when SignalR is unavailable or on connection drop
    - _Requirements: 4.4, 4.5, 4.6_

- [ ] 7. Checkpoint — ensure all tests pass
  - Ensure all tests pass; ask the user if questions arise before continuing.

- [ ] 8. Add `GET /User/Rate/{tripId}` and `POST /User/SubmitRating` to `UserController`
  - [ ] 8.1 Add `RatePage(int tripId)` action to `UserController`: require active session, validate trip ownership (HTTP 403), existence (HTTP 404), and `Status == "Completed"` (HTTP 400), and `Payment.Status == "Paid"` (HTTP 400); load driver info; render `Views/User/Rate.cshtml` with trip summary
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5_
  - [ ]* 8.2 Write property test for rating ownership — Property 10: Rating ownership enforcement
    - **Property 10: Rating ownership enforcement**
    - For any `(passengerId, tripId)` pair where `Trip.User_ID ≠ passengerId`, calling `SubmitRating` must return HTTP 403 and must not insert any `TripRating` row
    - **Validates: Requirements 6.7, 5.2**
  - [ ]* 8.3 Write property test for completed-trip guard — Property 11: Completed-trip guard
    - **Property 11: Completed-trip guard**
    - For any trip whose `Status ≠ "Completed"`, calling `SubmitRating` must return HTTP 400 and must not insert any `TripRating` row
    - **Validates: Requirements 6.8, 5.5**
  - [ ] 8.4 Add `SubmitRating(SubmitRatingRequest req)` action to `UserController` implementing Algorithm 5 from the design: validate session, ownership, completion status, duplicate check (HTTP 409), stars range [1–5] (HTTP 400), comment length ≤ 500 (HTTP 400); insert `TripRating`; recalculate `AverageRating` in the same `SaveChanges` call; redirect to `/User/Dashboard`
    - `SubmitRatingRequest`: `{ int TripId, int Stars, string? Comment }`
    - _Requirements: 6.1, 6.2, 6.3, 6.4, 6.5, 6.6, 6.7, 6.8, 6.9, 6.10, 6.11, 7.1, 7.3, 7.4_
  - [ ]* 8.5 Write property test for star rating bounds — Property 5: Star rating bounds
    - **Property 5: Star rating bounds**
    - For any integer `stars`: if `stars ∈ [1, 5]` submission must succeed (with a valid trip context); if `stars ∉ [1, 5]` submission must return HTTP 400
    - **Validates: Requirements 6.1, 6.2**
  - [ ]* 8.6 Write property test for comment length — Property 6: Comment length validation
    - **Property 6: Comment length validation**
    - For any string `comment`: if `comment.Length ∈ [1, 500]` submission is accepted; if `comment.Length > 500` submission returns HTTP 400
    - **Validates: Requirements 6.3, 6.4**
  - [ ]* 8.7 Write property test for rating persistence — Property 7: Rating persistence round-trip
    - **Property 7: Rating persistence round-trip**
    - After `SubmitRating` succeeds, querying `TripRatings` for `(Trip_ID, Passenger_ID)` must return exactly one row with identical `Stars` and `Comment`
    - **Validates: Requirements 6.5**
  - [ ]* 8.8 Write property test for duplicate rating prevention — Property 8: One rating per (trip, passenger)
    - **Property 8: One rating per (trip, passenger)**
    - After one successful submission for `(tripId, passengerId)`, a second call must return HTTP 409 and not insert an additional row
    - **Validates: Requirements 6.6, 8.5**

- [ ] 9. Implement average rating recalculation and driver dashboard display
  - [ ] 9.1 Verify that the `SubmitRating` action (implemented in 8.4) correctly recalculates `DriverViewModel.AverageRating = Math.Round(avgStars, 2)` and persists it in the same `SaveChanges` call; add a guard for `driverId == 0` so drivers with no ratings retain their current value
    - _Requirements: 7.1, 7.3, 7.4_
  - [ ]* 9.2 Write property test for average rating correctness — Property 9: Average rating correctness
    - **Property 9: Average rating correctness**
    - For any driver with a generated list of N ratings `[v₁…vₙ]` (each ∈ [1,5]), after all are submitted `driver.AverageRating` must equal `Math.Round(ratings.Average(), 2)`
    - **Validates: Requirements 7.1**
  - [ ] 9.3 Update the driver dashboard view to display `AverageRating` formatted to 1 decimal place (e.g., "4.5 ★")
    - _Requirements: 7.2_

- [ ] 10. Create `Views/User/Rate.cshtml` — the passenger rating page
  - [ ] 10.1 Create `Views/User/Rate.cshtml` with a star-rating widget (1–5, required), an optional comment textarea (max 500 chars), and a submit button that POSTs to `/User/SubmitRating`; display driver name, pickup, destination, distance, fare, and cab type from the view model
    - Show a "You've already rated this trip." message if HTTP 409 is returned
    - _Requirements: 5.1, 6.1, 6.3_

- [ ] 11. Register `PaymentTokenService` in DI and add `PaymentToken:Secret` to configuration
  - [ ] 11.1 Register `PaymentTokenService` as a scoped service in `Program.cs` (or `Startup.cs`)
    - _Requirements: 8.1_
  - [ ] 11.2 Add `"PaymentToken": { "Secret": "<generate-strong-key>" }` to `appsettings.json` and `appsettings.Development.json`; document that in production this must be set via an environment variable and never committed to source control
    - _Requirements: 8.1_

- [ ] 12. Final checkpoint — ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

---

## Notes

- Tasks marked with `*` are optional and can be skipped for a faster MVP build.
- Property tests require installing `FsCheck` and `FsCheck.Xunit` (or equivalent). Add them only to the test project.
- Token validation is pure in-memory HMAC — no DB call, so the Pay page loads instantly.
- `ConfirmPayment` must broadcast SignalR to **both** `Driver_{driverId}` and `Passenger_{userId}` groups before returning.
- The `SubmitRating` average recalculation and the `TripRating` insert must be committed in a **single** `SaveChanges` call to satisfy the atomicity requirement (Requirement 7.4).
- Shared-ride trips each have their own `Payment` row (already seeded by `CompleteRide`); this feature does not change shared-ride fare splitting.

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "2.1"] },
    { "id": 1, "tasks": ["1.2", "2.2", "2.3", "2.4"] },
    { "id": 2, "tasks": ["1.3", "3.1"] },
    { "id": 3, "tasks": ["3.2", "4.1"] },
    { "id": 4, "tasks": ["4.2", "4.3", "5.1", "5.2"] },
    { "id": 5, "tasks": ["4.4", "6.1", "6.2", "6.3", "8.1", "11.1", "11.2"] },
    { "id": 6, "tasks": ["8.2", "8.3", "8.4"] },
    { "id": 7, "tasks": ["8.5", "8.6", "8.7", "8.8", "9.1"] },
    { "id": 8, "tasks": ["9.2", "9.3", "10.1"] }
  ]
}
```
