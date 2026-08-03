# Requirements Document

## Introduction

This feature extends the SmartRide ASP.NET Core MVC application with three independently deliverable capabilities:

1. **Forgot Password** — both Passenger (`UserModel`) and Driver (`DriverViewModel`) accounts can request a password-reset email. A time-limited, single-use token (stored in a new `PasswordResetTokens` table) is mailed via SMTP/SMTPS. On reset, the new password is hashed with BCrypt. Login is updated to verify passwords with BCrypt while retaining a plain-text fallback for accounts that have not yet been reset (lazy migration).

2. **SOS Real-time Admin Notifications** — when an SOS is triggered during an active trip (either by the existing route-deviation detection or the manual SOS button), the admin receives an immediate SignalR broadcast through TripHub. A badge in the admin navigation bar shows the live count of unacknowledged SOS events. A dedicated admin SOS dashboard page lists all SOS events with trip/user context; the admin can acknowledge individual events. The unacknowledged count is pre-populated from the database on admin login.

3. **Admin: View & Remove Ratings** — the admin can view all `TripRating` records (passenger name, driver name, stars, comment, date) and permanently delete any individual rating by ID. Deleting a rating triggers a recalculation of the driver's `AverageRating`; if no ratings remain the average resets to 4.5. The `TripRatings` `DbSet` is added to `ApplicationDbContext` if it is not already present from the payment-and-rating spec.

---

## Glossary

- **Password_Reset_System**: The SmartRide server-side subsystem responsible for generating, storing, emailing, and consuming password-reset tokens.
- **Smtp_Service**: The server-side component that sends outbound email using the SMTP/SMTPS configuration in `appsettings.json`.
- **PasswordResetToken**: A record in the `PasswordResetTokens` table that holds a GUID token, an optional `UserId` (FK → `UserModel.User_ID`), an optional `DriverId` (FK → `DriverViewModel.DriverId`), an expiry timestamp (UTC), and an `IsUsed` boolean flag.
- **Passenger**: An authenticated SmartRide user with `Role = "Passenger"` stored in `UserModel`.
- **Driver**: An authenticated SmartRide driver stored in `DriverViewModel`.
- **Admin**: The SmartRide administrator identified by `UserModel.Role = "Admin"`.
- **SOS_Notification_System**: The server-side subsystem responsible for broadcasting SOS alerts to the Admin SignalR group and maintaining the unacknowledged SOS count.
- **Admin_Group**: The SignalR group named `"Admin"` in `TripHub` through which the Admin receives real-time SOS alerts.
- **SosAlert**: The SignalR event name `"SosAlert"` broadcast to `Admin_Group` when an SOS is triggered.
- **SosEvent**: An existing database record (established by the SOS Emergency Feature spec) capturing trip ID, trigger type, activation timestamp, driver GPS coordinates, and resolution status. Resolution status values are `"Active"` and `"Acknowledged"`.
- **Unacknowledged_Count**: The count of `SosEvent` records where resolution status = `"Active"`.
- **Rating_Admin_System**: The server-side subsystem that exposes `TripRating` records to the Admin and performs permanent deletion with average recalculation.
- **TripRating**: A record in the `TripRatings` table holding `Rating_ID`, `Trip_ID`, `Passenger_ID`, `Driver_ID`, `Stars` (1–5), `Comment` (nullable), and `CreatedAt`.
- **AverageRating**: The `DriverViewModel.AverageRating` field (default 4.5) representing the arithmetic mean of all `TripRating.Stars` values for that driver, rounded to two decimal places.
- **BCrypt**: The password-hashing algorithm used for all new and reset passwords, accessed via the `BCrypt.Net-Next` library.
- **TripHub**: The existing ASP.NET Core SignalR hub (`SmartRide.Hubs.TripHub`) used for real-time communication.

---

## Requirements

### Requirement 1: Forgot Password — Token Generation and Email Dispatch

**User Story:** As a Passenger or Driver, I want to request a password-reset link via my registered email address, so that I can regain access to my account without contacting support.

#### Acceptance Criteria

1. THE Password_Reset_System SHALL expose a "Forgot Password" page accessible from the login page to both Passengers and Drivers without requiring an active session.

2. WHEN a user submits a valid registered email address on the Forgot Password page, THE Password_Reset_System SHALL generate a GUID token, persist a `PasswordResetToken` record (with the matching `UserId` or `DriverId`, expiry = current UTC + 30 minutes, `IsUsed = false`), and invoke the Smtp_Service to send a reset email to that address, all within a single synchronous request-response cycle completing within 10 seconds.

3. WHEN a user submits an email address that does not match any `UserModel.Email` or `DriverViewModel.Email` record, THE Password_Reset_System SHALL respond with the same success message as a valid submission, without disclosing whether the address is registered.

4. THE Smtp_Service SHALL send the reset email from the address configured in `appsettings.json` under `Smtp:FromAddress`, using the host, port, username, password, and SSL flag specified under `Smtp:Host`, `Smtp:Port`, `Smtp:Username`, `Smtp:Password`, and `Smtp:UseSsl` respectively.

5. THE Password_Reset_System SHALL include in the reset email a URL of the form `{BaseUrl}/Account/ResetPassword?token={guid}` that navigates the recipient to the password-reset form.

6. IF the Smtp_Service fails to send the email (e.g., SMTP connection error, authentication failure), THEN THE Password_Reset_System SHALL log the error including the masked recipient address (all characters before `@` replaced with `***`) and SHALL still return the success message to the user so as not to expose infrastructure details.

7. THE Password_Reset_System SHALL allow a maximum of 3 active (unused, non-expired) `PasswordResetToken` records per email address at any given time. IF a fourth request is submitted while 3 active tokens already exist for that address, THEN THE Password_Reset_System SHALL return an error message stating that too many reset requests are pending and the user should wait or check their inbox.

---

### Requirement 2: Forgot Password — Token Consumption and Password Reset

**User Story:** As a Passenger or Driver, I want to set a new password using the link I received by email, so that I can log back into my account securely.

#### Acceptance Criteria

1. WHEN a user navigates to the reset URL containing a valid, unexpired, unused `PasswordResetToken` GUID, THE Password_Reset_System SHALL display a password-reset form prompting for a new password and a confirmation field.

2. IF a user navigates to the reset URL with a GUID that does not exist, is already consumed (`IsUsed = true`), or has an expiry timestamp in the past relative to the current UTC time, THEN THE Password_Reset_System SHALL display an error page stating that the link is invalid or expired, and SHALL NOT display the reset form.

3. WHEN a user submits the reset form with a new password and matching confirmation, THE Password_Reset_System SHALL hash the new password using BCrypt, update the corresponding `UserModel.Password` or `DriverViewModel.Password` field with the hash, set `PasswordResetToken.IsUsed = true`, and redirect the user to the login page with a success message.

4. IF a user submits the reset form with a new password that does not match the confirmation field, THEN THE Password_Reset_System SHALL re-render the form with a validation error and SHALL NOT modify the stored password or consume the token.

5. IF a user submits a new password shorter than 8 characters, THEN THE Password_Reset_System SHALL re-render the form with a validation error indicating the minimum length requirement and SHALL NOT modify the stored password or consume the token.

6. WHEN a `PasswordResetToken` expiry timestamp is reached and the token has not been consumed, THE Password_Reset_System SHALL treat the token as invalid on any subsequent validation check. THE Password_Reset_System SHALL NOT automatically delete expired tokens from the database; expired tokens MAY be cleaned up by a separate maintenance process.

---

### Requirement 3: Login — BCrypt Verification with Plain-Text Fallback

**User Story:** As a Passenger or Driver whose password has been reset (and therefore hashed), I want to log in normally, so that the migration to BCrypt hashing is transparent to me.

#### Acceptance Criteria

1. WHEN a Passenger submits login credentials, THE Password_Reset_System SHALL first attempt to verify the submitted password against the stored `UserModel.Password` using `BCrypt.Verify`. IF `BCrypt.Verify` returns `false` AND the stored value is not a valid BCrypt hash string (i.e., does not begin with `$2a$`, `$2b$`, or `$2y$`), THEN THE Password_Reset_System SHALL fall back to a plain-text comparison. IF neither check succeeds, THE Password_Reset_System SHALL reject the login.

2. WHEN a Driver submits login credentials, THE Password_Reset_System SHALL apply the same BCrypt-then-plain-text fallback logic to `DriverViewModel.Password`.

3. THE Password_Reset_System SHALL NOT automatically rehash a plain-text password on successful fallback login. Rehashing occurs only when the user explicitly resets their password via the Forgot Password flow.

4. WHILE an account's stored password is a valid BCrypt hash, THE Password_Reset_System SHALL NOT perform a plain-text comparison for that account under any circumstances.

---

### Requirement 4: SOS Admin Group — TripHub Integration

**User Story:** As an Admin, I want to be automatically enrolled in the SignalR Admin group when I open the admin panel, so that I receive real-time SOS notifications without manual subscription.

#### Acceptance Criteria

1. THE SOS_Notification_System SHALL expose a `JoinAdminGroup` server method on `TripHub` that adds the caller's connection to `Admin_Group`.

2. THE SOS_Notification_System SHALL expose a `LeaveAdminGroup` server method on `TripHub` that removes the caller's connection from `Admin_Group`.

3. WHEN the Admin navigates to any admin panel page, the admin client JavaScript SHALL invoke `JoinAdminGroup` on the `TripHub` connection upon successful connection establishment.

4. WHEN the Admin disconnects or navigates away from the admin panel, the admin client JavaScript SHALL invoke `LeaveAdminGroup` before closing the SignalR connection.

5. THE SOS_Notification_System SHALL expose a `BroadcastSosAlert` server method on `TripHub` that, when called, sends a `SosAlert` event to all clients in `Admin_Group` with a payload containing: `tripId`, `passengerId`, `passengerName`, `driverId`, `driverName`, `driverPhone`, `vehicleNo`, `latitude`, `longitude`, and `triggeredAt` (UTC ISO-8601 string).

---

### Requirement 5: SOS Trigger — Admin Broadcast

**User Story:** As an Admin, I want to receive an instant SignalR notification whenever an SOS is triggered during any active trip, so that I can respond without polling the dashboard.

#### Acceptance Criteria

1. WHEN an SOS sequence is activated (by route deviation or manual SOS button as defined in the SOS Emergency Feature spec), THE SOS_Notification_System SHALL invoke `BroadcastSosAlert` on `TripHub` within 5 seconds of SOS activation, delivering the payload defined in Requirement 4.5 to all connected Admin clients.

2. IF no Admin clients are connected to `Admin_Group` at the time of SOS activation, THE SOS_Notification_System SHALL still persist the `SosEvent` record (per the SOS Emergency Feature spec) and SHALL NOT treat the absent Admin connection as a failure.

3. WHEN the Admin's SignalR client receives a `SosAlert` event, THE SOS_Notification_System SHALL increment the displayed Unacknowledged_Count badge in the admin navigation bar by 1 without a page reload.

---

### Requirement 6: SOS Admin Dashboard

**User Story:** As an Admin, I want a dedicated SOS dashboard page that lists all SOS events with context and allows me to acknowledge them, so that I have a complete audit trail and can track response status.

#### Acceptance Criteria

1. THE SOS_Notification_System SHALL provide a server-rendered Razor MVC page at a route under the admin area that lists all `SosEvent` records ordered by `ActivationTimestamp` descending.

2. THE SOS_Notification_System SHALL display the following fields for each `SosEvent` on the dashboard: trip ID, passenger name, driver name, trigger type, activation timestamp (formatted in local server time), and resolution status (`"Active"` or `"Acknowledged"`).

3. WHEN an Admin clicks the "Acknowledge" action for a `SosEvent` with status `"Active"`, THE SOS_Notification_System SHALL update the `SosEvent` resolution status to `"Acknowledged"` in the database, decrement the Unacknowledged_Count by 1 in the admin navigation badge via a SignalR message to `Admin_Group`, and re-render the dashboard row to reflect the new status.

4. IF an Admin attempts to acknowledge a `SosEvent` whose resolution status is already `"Acknowledged"`, THEN THE SOS_Notification_System SHALL return an error response indicating the event has already been acknowledged and SHALL NOT modify the database record.

5. WHEN an Admin logs in and the admin panel loads, THE SOS_Notification_System SHALL pre-populate the navigation badge with the count of `SosEvent` records where resolution status = `"Active"`, retrieved from the database before the page is served.

6. WHILE the Admin SOS dashboard page is open, THE SOS_Notification_System SHALL update the dashboard in real time when a new `SosAlert` SignalR event is received, adding the new event row at the top of the list without a full page reload.

---

### Requirement 7: Admin — View All Trip Ratings

**User Story:** As an Admin, I want to view all trip ratings submitted by passengers, so that I can monitor feedback quality and identify problematic content.

#### Acceptance Criteria

1. THE Rating_Admin_System SHALL provide a server-rendered Razor MVC page at a route under the admin area that lists all `TripRating` records.

2. THE Rating_Admin_System SHALL display the following fields for each `TripRating`: passenger name (resolved from `UserModel` via `Passenger_ID`), driver name (resolved from `DriverViewModel` via `Driver_ID`), star count (integer, 1–5), comment text (displayed as empty if null), and `CreatedAt` timestamp formatted in local server time.

3. THE Rating_Admin_System SHALL order the displayed `TripRating` records by `CreatedAt` descending.

4. THE `ApplicationDbContext` SHALL include a `DbSet<TripRating> TripRatings` property. IF this property is not already present from a prior migration, THE Rating_Admin_System SHALL add it as part of this feature's database migration.

---

### Requirement 8: Admin — Delete a Trip Rating

**User Story:** As an Admin, I want to permanently delete a trip rating, so that I can remove inappropriate or erroneous entries.

#### Acceptance Criteria

1. THE Rating_Admin_System SHALL provide a delete action for each `TripRating` row on the ratings admin page that, when confirmed by the Admin, permanently removes the `TripRating` record from the database.

2. WHEN a `TripRating` is deleted, THE Rating_Admin_System SHALL recalculate the `AverageRating` for the associated driver by computing `Round(AVG(Stars), 2)` over all remaining `TripRating` records for that `Driver_ID`.

3. IF no `TripRating` records remain for a driver after the deletion, THEN THE Rating_Admin_System SHALL set the driver's `AverageRating` to `4.5`.

4. IF the `TripRating` record identified by the supplied ID does not exist at the time of the delete request (e.g., already deleted by a concurrent action), THEN THE Rating_Admin_System SHALL return an error response indicating the record was not found and SHALL NOT perform any database write.

5. THE Rating_Admin_System SHALL NOT implement soft delete. Deletion via this action is permanent and irreversible.

6. WHEN the delete action completes successfully, THE Rating_Admin_System SHALL redirect the Admin to the ratings list page with a confirmation message indicating the rating was removed and stating the driver's updated average rating.

---

### Requirement 9: SMTP Configuration

**User Story:** As a developer or system administrator, I want all SMTP settings managed in a single configuration section, so that the email provider can be changed without modifying application code.

#### Acceptance Criteria

1. THE Smtp_Service SHALL read SMTP connection parameters exclusively from the `Smtp` section of `appsettings.json` with the following keys: `Host` (string), `Port` (integer), `Username` (string), `Password` (string), `FromAddress` (string), and `UseSsl` (boolean).

2. IF any of `Smtp:Host`, `Smtp:Port`, or `Smtp:FromAddress` is missing or empty at application startup, THEN THE Smtp_Service SHALL log a warning indicating the incomplete SMTP configuration and SHALL NOT throw an unhandled exception during startup.

3. IF the Smtp_Service attempts to send an email while `Smtp:Host` is empty or null, THEN THE Smtp_Service SHALL log an error with message "SMTP host is not configured" and return without sending, allowing the caller to handle the failure as defined in Requirement 1.6.

4. WHERE `Smtp:UseSsl` is `true`, THE Smtp_Service SHALL establish the SMTP connection using SSL/TLS on the configured port.

5. WHERE `Smtp:UseSsl` is `false`, THE Smtp_Service SHALL establish the SMTP connection without SSL/TLS, accepting STARTTLS if offered by the server.
