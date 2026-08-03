# Requirements Document

## Introduction

This document captures the requirements for the Payment & QR Flow feature in smartRide. The feature allows drivers to register a UPI ID in their profile, manually complete a trip, and present a QR-code-based payment overlay. The passenger scans the QR, submits a transaction reference, and a SignalR `PaymentConfirmed` event is broadcast back to the driver, who then dismisses the confirmation dialog and has the map reset to show only their current location.

All server-side infrastructure already exists (`QrService`, `PaymentTokenService`, `Payment` model, `DriverController.CompleteRide`, `PaymentController.ConfirmPayment`). The primary implementation gap is in the driver dashboard JavaScript: `showPaymentQrOverlay`, the `PaymentConfirmed` SignalR handler, and `resetMapToDriverOnly`.

---

## Glossary

- **Driver_Dashboard**: The ASP.NET Core MVC Razor view (`Dashboard.cshtml`) and its embedded JavaScript that the driver uses during a trip.
- **DriverController**: The ASP.NET Core MVC controller that handles driver profile edits and trip lifecycle actions.
- **PaymentController**: The ASP.NET Core MVC controller that serves the passenger-facing pay page and processes payment confirmation.
- **PaymentTokenService**: The service that generates and validates HMAC-SHA256-signed, time-limited payment tokens.
- **QrService**: The service that generates a UPI QR code PNG by calling the Google Charts API and writes it to `wwwroot/qr/`.
- **TripHub**: The SignalR hub (`/tripHub`) through which real-time events are exchanged between driver, passenger, and server.
- **Payment**: The EF Core entity representing a single payment record tied to a trip (`Status`: `Pending` → `Paid`).
- **UPI_ID**: A Unified Payments Interface virtual payment address in the form `handle@provider` (e.g., `driver42@okaxis`).
- **Payment_Token**: A URL-safe Base64-encoded HMAC-SHA256 string with an embedded 30-minute TTL that authorises one payment page access.
- **QR_Overlay**: The SweetAlert2 modal shown on the driver's dashboard while awaiting passenger payment, containing a QR image and a URL copy button.
- **PaymentConfirmed**: The SignalR event name sent to `Driver_{driverId}` and `Passenger_{userId}` groups after a payment is confirmed.
- **PaymentRequested**: The SignalR event name sent to `Passenger_{userId}` after `CompleteRide` succeeds.

---

## Requirements

### Requirement 1: Payment Token Generation and Validation

**User Story:** As the system, I want payment tokens to be cryptographically signed and time-limited, so that payment URLs cannot be forged or reused after expiry.

#### Acceptance Criteria

1. WHEN `PaymentTokenService.GenerateToken(tripId, amount)` is called with a valid `tripId` greater than zero and an `amount` greater than or equal to zero, THE `PaymentTokenService` SHALL return a non-empty URL-safe Base64 string.
2. WHEN `PaymentTokenService.ValidateToken(token)` is called with a token produced by `GenerateToken`, THE `PaymentTokenService` SHALL return `IsValid = true` with `TripId` equal to the original `tripId` and `Amount` equal to the original `amount`, provided the token is within its 30-minute TTL.
3. WHEN `PaymentTokenService.ValidateToken(token)` is called more than 30 minutes after the token was generated, THE `PaymentTokenService` SHALL return `IsValid = false`.
4. WHEN `PaymentTokenService.ValidateToken(token)` is called with a null, empty, malformed, or tampered token string, THE `PaymentTokenService` SHALL return `IsValid = false` without throwing an exception.

---

### Requirement 2: Complete Ride and Payment Row Creation

**User Story:** As a driver, I want to manually mark a trip as complete, so that a payment request is immediately sent to the passenger and a QR overlay appears on my dashboard.

#### Acceptance Criteria

1. WHEN a driver posts to `POST /Driver/CompleteRide?id={tripId}`, THE `DriverController` SHALL set the status of every trip in the associated shared-ride group (or the single trip) to `"Completed"` and persist the change to the database.
2. WHEN `CompleteRide` succeeds and no `Payment` row exists for a given trip, THE `DriverController` SHALL insert exactly one `Payment` row with `Status = "Pending"`, `PaymentMethod = "UPI"`, and `AmountCharged` equal to the parsed value of `Trip.TotalFare`.
3. WHEN `CompleteRide` is called and a `Payment` row already exists for a trip, THE `DriverController` SHALL skip insertion so that no duplicate `Payment` row is created.
4. WHEN `CompleteRide` succeeds, THE `DriverController` SHALL return a JSON response containing `success = true`, a non-empty `paymentUrl`, and a non-empty `paymentToken`.
5. WHEN `CompleteRide` succeeds, THE `DriverController` SHALL send a `PaymentRequested` SignalR event to each affected passenger's `Passenger_{userId}` group, including `tripId`, `amount`, `driverName`, `driverUpiId`, `qrCodePath`, `paymentUrl`, and `paymentToken` fields.
6. IF the driver session is not present or the trip does not belong to the requesting driver, THEN THE `DriverController` SHALL return a JSON response with `success = false` and an appropriate error message, without modifying any trip or payment data.

---

### Requirement 3: Payment Confirmation

**User Story:** As a passenger, I want to submit my UPI transaction reference after paying, so that the driver is notified and the trip is marked as paid.

#### Acceptance Criteria

1. WHEN a passenger posts to `POST /Payment/ConfirmPayment` with a valid token and a transaction reference between 1 and 50 characters, THE `PaymentController` SHALL set `Payment.Status = "Paid"`, record `Payment.PaidAt` as the current UTC timestamp, store the trimmed transaction reference, and persist the changes.
2. WHEN `ConfirmPayment` is called with an invalid or expired token, THE `PaymentController` SHALL return HTTP 400 with `success = false` and an error message, without modifying the payment record.
3. WHEN `ConfirmPayment` is called with a transaction reference that is empty, whitespace-only, or longer than 50 characters, THE `PaymentController` SHALL return HTTP 400 with `success = false` and a validation error message.
4. WHEN `ConfirmPayment` is called and the `Payment.Status` is already `"Paid"`, THE `PaymentController` SHALL return HTTP 200 with `success = true` and `alreadyConfirmed = true`, without overwriting any existing payment data.
5. WHEN `ConfirmPayment` succeeds, THE `PaymentController` SHALL return HTTP 200 with `success = true` and a `redirectUrl` pointing to `/User/Rate/{tripId}`.
6. WHEN `ConfirmPayment` succeeds, THE `PaymentController` SHALL send a `PaymentConfirmed` SignalR event containing `tripId`, `amount`, and `paidAt` to both the `Driver_{driverId}` group and the `Passenger_{userId}` group.

---

### Requirement 4: Driver Dashboard QR Overlay

**User Story:** As a driver, I want to see a QR code overlay immediately after completing a trip, so that I can show it to the passenger or share the payment URL while awaiting confirmation.

#### Acceptance Criteria

1. WHEN `CompleteRide` returns `success = true`, THE `Driver_Dashboard` SHALL display a SweetAlert2 modal containing a QR image that encodes the `paymentUrl`, a "Copy Payment URL" button, and a title of "Waiting for Payment…".
2. WHILE the QR overlay is displayed, THE `Driver_Dashboard` SHALL prevent the modal from being dismissed by clicking outside it or pressing Escape.
3. WHEN the "Copy Payment URL" button is clicked, THE `Driver_Dashboard` SHALL write the `paymentUrl` to the clipboard using `navigator.clipboard.writeText`.
4. WHILE the QR overlay is displayed, THE `Driver_Dashboard` SHALL poll `GET /Payment/Status/{tripId}` every 5 seconds as a fallback in case the SignalR `PaymentConfirmed` event is missed.
5. WHEN the polling endpoint returns `status = "Paid"`, THE `Driver_Dashboard` SHALL cancel the polling interval and invoke the same payment-confirmed handler used by the SignalR event.

---

### Requirement 5: Driver Dashboard Payment Confirmed Handler

**User Story:** As a driver, I want to be notified the moment a passenger confirms payment, so that I can dismiss the overlay and see a clear success confirmation before the map resets.

#### Acceptance Criteria

1. WHEN the `PaymentConfirmed` SignalR event is received on the driver's connection, THE `Driver_Dashboard` SHALL cancel any active polling interval, close the QR overlay modal, and display a SweetAlert2 success dialog with title "Payment Successful" and the received amount.
2. WHEN the driver dismisses the "Payment Successful" dialog by pressing OK, THE `Driver_Dashboard` SHALL call `resetMapToDriverOnly`.
3. WHEN `resetMapToDriverOnly` is called, THE `Driver_Dashboard` SHALL remove every Leaflet layer that is not a tile layer from the map, including route polylines, passenger markers, and destination markers.
4. WHEN `resetMapToDriverOnly` is called, THE `Driver_Dashboard` SHALL remove the routing control if one is present and set the routing control reference to null.
5. WHEN `resetMapToDriverOnly` is called and the browser geolocation API returns the driver's current position, THE `Driver_Dashboard` SHALL add a single `L.circleMarker` at that position and set the map view to that location at zoom level 15.

---

### Requirement 6: Passenger Pay Page

**User Story:** As a passenger, I want a clear payment page that shows the driver's UPI ID, QR code, and fare, so that I can complete my payment via any UPI app and then confirm it.

#### Acceptance Criteria

1. WHEN a passenger opens `GET /Payment/Pay/{token}` with a valid, unexpired token, THE `PaymentController` SHALL render the pay page showing the driver's UPI ID, the fare amount, and the driver's name.
2. WHEN a passenger opens `GET /Payment/Pay/{token}` with an invalid or expired token, THE `PaymentController` SHALL render the `PayError` view with a descriptive error message.
3. WHEN a passenger opens `GET /Payment/Pay/{token}` and the payment is already marked `"Paid"`, THE `PaymentController` SHALL render the `AlreadyPaid` view instead of re-rendering the payment form.
4. WHEN the pay page is rendered and the driver has a saved `UpiId`, THE `PaymentController` SHALL include the `UpiId` in the `PayViewModel` passed to the view.
5. WHEN the pay page is rendered and the driver does not have a saved `UpiId`, THE `PaymentController` SHALL pass an empty string for `UpiId` in the `PayViewModel`, so the view can display an appropriate fallback message.

---

### Requirement 7: Driver UPI ID Save and QR Regeneration

**User Story:** As a driver, I want to save my UPI ID in my profile and have a QR code automatically generated, so that passengers can scan it during payment.

#### Acceptance Criteria

1. WHEN a driver submits `POST /Driver/EditProfile` with a `UpiId` value different from the stored value, THE `DriverController` SHALL call `QrService.GenerateUpiQrAsync` and update `driver.QrCodePath` with the returned web-relative path.
2. WHEN `QrService.GenerateUpiQrAsync` completes successfully, THE `QrService` SHALL write a valid PNG file to `wwwroot/qr/driver_{driverId}.png` and return the web-relative path `/qr/driver_{driverId}.png`.
3. WHEN a driver submits `POST /Driver/EditProfile` with a `UpiId` value identical to the stored value, THE `DriverController` SHALL not call `QrService.GenerateUpiQrAsync`, leaving `driver.QrCodePath` unchanged.
4. IF `QrService.GenerateUpiQrAsync` throws an exception (e.g., Google Charts API unavailable), THEN THE `DriverController` SHALL catch the exception without surfacing it to the driver, retain the previous `QrCodePath`, and still save the other profile fields.

---

### Requirement 8: Payment Status Polling Endpoint

**User Story:** As a driver, I want the dashboard to poll for payment status if the real-time SignalR event is missed, so that payment confirmation is always received even under poor network conditions.

#### Acceptance Criteria

1. WHEN a valid driver session calls `GET /Payment/Status/{tripId}`, THE `PaymentController` SHALL return HTTP 200 with a JSON body containing the `status` field of the matching `Payment` row.
2. IF no driver session is present when `GET /Payment/Status/{tripId}` is called, THEN THE `PaymentController` SHALL return HTTP 401 without exposing payment data.
3. IF no `Payment` row exists for the given `tripId` when `GET /Payment/Status/{tripId}` is called, THEN THE `PaymentController` SHALL return HTTP 404.
