# Requirements Document

## Introduction

The SOS Emergency Feature adds a safety layer to the SmartRide ride-hailing application. It covers two emergency-trigger scenarios: (1) automatic detection when a driver deviates from the designated route mid-trip, which alerts the passenger immediately; and (2) a manual SOS button that the passenger can press at any time during an active trip. On either trigger the Admin is notified in real-time via SignalR (TripHub), and the passenger's pre-registered emergency contact receives the driver's live location, driver name, vehicle registration number, and contact number. The feature integrates with the existing `TripHub` SignalR hub, the `TripModel` GPS coordinates, the `UserModel` `EmergencyContact`/`EmergencyPhone` fields, and the `DriverViewModel`.

---

## Glossary

- **SOS_System**: The SmartRide server-side subsystem responsible for detecting route deviations, processing SOS activations, and dispatching notifications.
- **Passenger**: An authenticated SmartRide user with Role = "User" who has an active trip.
- **Driver**: An authenticated SmartRide driver assigned to an active trip.
- **Admin**: The SmartRide administrator identified by Role = "Admin" who monitors all SOS events.
- **Emergency_Contact**: The name and phone number stored in `UserModel.EmergencyContact` and `UserModel.EmergencyPhone` that the Passenger registers in their profile.
- **Designated_Route**: The straight-line path between the trip's `PickupLat`/`PickupLng` and `DropLat`/`DropLng` coordinates stored in `TripModel`, used as the baseline for deviation detection.
- **Route_Deviation**: The condition where the Driver's reported GPS position is more than 500 metres from the Designated_Route corridor.
- **SOS_Alert**: A notification dispatched to the Passenger over SignalR informing them that a Route_Deviation has been detected.
- **SOS_Event**: A record persisted in the database capturing trip ID, trigger type, timestamp, driver location at activation, and resolution status.
- **TripHub**: The existing ASP.NET Core SignalR hub (`SmartRide.Hubs.TripHub`) used for real-time communication between clients and the server.
- **Notification_Service**: The server-side service responsible for sending SMS or email messages to the Emergency_Contact.
- **Admin_Group**: The SignalR group named `"Admin"` through which the Admin receives real-time SOS alerts.

---

## Requirements

### Requirement 1: Emergency Contact Management

**User Story:** As a Passenger, I want to add and update an emergency contact in my profile, so that the system has a trusted contact to notify in case of an emergency.

#### Acceptance Criteria

1. THE SOS_System SHALL persist `EmergencyContact` (name, maximum 100 characters) and `EmergencyPhone` (phone number) in the existing `UserModel` record when the Passenger saves their profile.
2. IF a Passenger submits a profile update with a non-empty `EmergencyPhone`, THE SOS_System SHALL validate that the value contains between 7 and 15 digits after stripping non-numeric characters before saving any profile field.
3. IF a Passenger submits a profile update with an `EmergencyPhone` that fails digit-count validation, THEN THE SOS_System SHALL reject the entire profile update (preserving the previously saved values for all fields), and SHALL return a validation error message that states the phone number must contain between 7 and 15 digits.
4. THE SOS_System SHALL display the currently saved `EmergencyContact` name and `EmergencyPhone` on the Profile page so the Passenger can verify the stored values.
5. WHEN a Passenger clears the `EmergencyPhone` field and saves, THE SOS_System SHALL store a null or empty value and SHALL display a warning on the Profile page that SOS notifications cannot be sent without a valid emergency contact.
6. IF a Passenger provides a non-empty `EmergencyPhone` but leaves the `EmergencyContact` name blank, THE SOS_System SHALL reject the profile update and SHALL return a validation error message indicating that an emergency contact name is required when a phone number is provided.

---

### Requirement 2: Route Deviation Detection

**User Story:** As a Passenger, I want to be alerted automatically when the driver deviates from the designated route, so that I can take action if something is wrong.

#### Acceptance Criteria

1. WHILE a trip has Status = "Started", THE SOS_System SHALL evaluate each driver location update received via `TripHub.SendLocationUpdate` — where the update payload contains numeric `latitude` and `longitude` fields — to determine whether the Driver's position is more than 500 metres from the Designated_Route corridor.
2. WHEN the SOS_System determines a Route_Deviation has occurred, THE SOS_System SHALL dispatch a `"RouteDeviationAlert"` SignalR event to the Passenger's group (`Passenger_{userId}`) containing at minimum the trip ID and the UTC timestamp of the deviating update, within 5 seconds of receiving that update. IF the dispatch cannot complete within 5 seconds, THE SOS_System SHALL log the failure with the trip ID and timestamp and SHALL still proceed with the SOS sequence in Requirement 4.
3. WHEN a Route_Deviation is detected, THE SOS_System SHALL automatically activate the SOS sequence defined in Requirement 4 (Admin notification and Emergency_Contact notification) without requiring manual Passenger input. IF the SOS sequence fails to activate, THE SOS_System SHALL log the error including the trip ID and the failure reason.
4. IF the SOS_System has already dispatched a `"RouteDeviationAlert"` for the current trip, THEN THE SOS_System SHALL NOT dispatch a duplicate alert for subsequent location updates on the same trip.
5. THE SOS_System SHALL use the Haversine formula to calculate the shortest distance from the Driver's GPS coordinates to the Designated_Route segment. IF the Driver's position projects beyond either endpoint of the segment, THE SOS_System SHALL use the distance to the nearest endpoint instead.
6. WHILE a trip has Status other than "Started", THE SOS_System SHALL NOT evaluate location updates for route deviation. IF a status change occurs during an in-progress deviation evaluation, THE SOS_System SHALL allow that evaluation to complete and SHALL process any detected deviation before discarding the result.

---

### Requirement 3: Manual SOS Button

**User Story:** As a Passenger, I want a clearly visible SOS button during an active trip, so that I can manually trigger an emergency alert at any time I feel unsafe.

#### Acceptance Criteria

1. WHILE a trip has Status = "Started", THE SOS_System SHALL present the Passenger with an SOS button on the active trip tracking interface that has a minimum touch target size of 44×44 dp and remains visible without scrolling for the duration of the trip.
2. WHEN the Passenger presses the SOS button, THE SOS_System SHALL display a confirmation dialog before activating the SOS sequence. IF the Passenger cancels the dialog or takes no action within 30 seconds, THE SOS_System SHALL dismiss the dialog and return the button to its active state without triggering any SOS action.
3. WHEN the Passenger confirms the SOS button press, THE SOS_System SHALL activate the SOS sequence defined in Requirement 4 within 3 seconds of confirmation.
4. IF the SOS sequence cannot complete within 3 seconds due to network or processing failure, THE SOS_System SHALL return an error response to the Passenger interface indicating that the SOS could not be sent, and the activation SHALL be considered failed (no partial SOS_Event is persisted).
5. WHILE a trip has Status other than "Started", THE SOS_System SHALL NOT display the SOS button.
6. IF an SOS_Event with status "Active" or "Resolved" has already been recorded for the current trip, THEN THE SOS_System SHALL disable the SOS button and display a message indicating that emergency services have already been notified.
7. IF the SOS_System cannot retrieve the SOS_Event status for the current trip (e.g., due to a network error), THE SOS_System SHALL disable the SOS button and display the "emergency services already notified" message as a precautionary measure.

---

### Requirement 4: Admin Notification on SOS Activation

**User Story:** As an Admin, I want to be notified instantly when an SOS is triggered, so that I can intervene or escalate the situation quickly.

#### Acceptance Criteria

1. WHEN an SOS sequence is activated (by either route deviation or manual button), THE SOS_System SHALL send a message to the `Admin_Group` SignalR group within 5 seconds of activation containing: trip ID, passenger name, driver name, driver phone number, driver vehicle registration number, driver GPS coordinates captured at the moment of SOS activation (latitude and longitude), and the UTC timestamp of activation.
2. WHEN an SOS sequence is activated, THE SOS_System SHALL persist a new `SOS_Event` record to the database containing: trip ID, trigger type ("RouteDeviation" or "ManualSOS"), activation timestamp (UTC), driver latitude, driver longitude, and resolution status = "Active".
3. WHEN an authenticated Admin accesses the Admin dashboard, THE SOS_System SHALL display a list of all `SOS_Event` records ordered by activation timestamp descending, showing trip ID, passenger name, driver name, trigger type, activation time, and resolution status.
4. WHEN an Admin marks an `SOS_Event` as resolved in the Admin dashboard and the event's current resolution status is "Active", THE SOS_System SHALL update the `SOS_Event` resolution status to "Resolved" and record the resolution timestamp. IF the event's resolution status is already "Resolved", THE SOS_System SHALL return an error indicating the event has already been resolved.
5. IF the Admin SignalR group has no connected clients at the time of SOS activation, THE SOS_System SHALL still persist the `SOS_Event` record so the Admin can view it upon next login.
6. THE SOS_System SHALL NOT attempt alternative notification channels to the Admin beyond the SignalR dashboard and the persisted `SOS_Event` record.
7. IF an SOS sequence is activated for a trip that already has an `SOS_Event` record, THE SOS_System SHALL NOT persist a duplicate `SOS_Event` record, but SHALL send a new notification to connected Admin SignalR clients containing the updated driver GPS coordinates and a duplicate-trigger indicator.

---

### Requirement 5: Emergency Contact Notification

**User Story:** As a Passenger, I want my emergency contact to receive the driver's details and live location when an SOS is triggered, so that they can act to help me.

#### Acceptance Criteria

1. WHEN an SOS sequence is activated and the Passenger has a non-empty `EmergencyPhone`, THE SOS_System SHALL dispatch a notification to the Emergency_Contact within 30 seconds of activation containing: driver full name, driver contact number (`DriverViewModel.Phone`), driver vehicle registration number (using `DriverViewModel.VehicleNo` if non-empty, otherwise `DriverViewModel.LicenseNo`), a live-location link in the format `https://maps.google.com/maps?q={latitude},{longitude}` using the driver's GPS coordinates captured at the moment of SOS activation, the Passenger's full name, and the trip pickup location.
2. WHEN an SOS sequence is activated and the Passenger has an empty `EmergencyPhone`, THE SOS_System SHALL log the absence and SHALL still complete Admin notification and SOS_Event persistence without failure.
3. IF the driver's GPS coordinates are unavailable at the time of SOS activation, THE SOS_System SHALL omit the live-location link from the emergency notification and SHALL include a note in the message indicating that the location could not be determined.
4. THE Notification_Service SHALL send the emergency notification as an SMS message to the `EmergencyPhone` number using the configured SMS provider.
5. WHERE an email provider is configured in addition to SMS, THE Notification_Service SHALL also send the emergency notification as an email to the Emergency_Contact email address if one is stored.
6. IF the Notification_Service fails to deliver the emergency notification, THEN THE SOS_System SHALL log the failure including the trip ID, the target phone number with all but the last 4 digits masked, and the error details, and SHALL NOT surface the delivery failure to the Passenger as a blocking error.

---

### Requirement 6: SOS State Visibility and Audit

**User Story:** As a Passenger, I want to see that my SOS was received and acted upon, so that I know help is on the way.

#### Acceptance Criteria

1. WHEN an SOS sequence is activated, THE SOS_System SHALL update the Passenger's active trip interface to display an "SOS Activated — Help is on the way" status indicator within 3 seconds via SignalR, and SHALL persist the activated SOS state so it can be restored if the Passenger reconnects.
2. WHEN an SOS sequence is activated, THE SOS_System SHALL display the UTC timestamp of SOS activation on the Passenger's trip interface alongside the status indicator, persisting this timestamp for the session.
3. WHEN an Admin resolves an SOS_Event, THE SOS_System SHALL send a real-time SignalR message to the Passenger's group (`Passenger_{userId}`) updating the status indicator to "SOS Resolved by Admin", and the updated status SHALL persist until the Passenger navigates away from the trip interface.
4. THE SOS_System SHALL retain all `SOS_Event` records permanently regardless of the associated trip's completion or cancellation status, and SHALL NOT delete them on trip completion or cancellation.
5. WHEN a Passenger views their ride history, THE SOS_System SHALL display a distinct "SOS" label on any trip entry that has one or more associated `SOS_Event` records, making those trips visually distinguishable from trips without SOS events.
6. WHEN a Passenger reconnects to an active trip (e.g., after a network interruption), THE SOS_System SHALL deliver the current SOS status (activated or resolved) to the Passenger's client upon successful reconnection if an SOS_Event exists for that trip.
