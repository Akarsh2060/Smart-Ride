# Bugfix Requirements Document

## Introduction

When a driver has an active Shared Ride session (a trip in `Confirmed` or `Started` status with a `SharedRideGroupId`), the server's background matching worker (`SharedRideMatchingWorker`) discovers compatible new passengers and creates a `SharedRideReservation`. The server then broadcasts a `ReservationCreated` SignalR event to the driver.

Currently, the driver's dashboard handles this event by calling `showDriverReservationOpportunity()`, which fires an intrusive `Swal.fire()` modal dialog that overlays the entire screen. This floating popup interrupts the driver's active navigation view, is visually disconnected from the Active Rides panel, and is architecturally inconsistent with the in-ride context — the driver is mid-ride, not waiting for requests.

Additionally, the matching service's `ScoreCandidate` / `FindMatchesAsync` gates may not enforce all required constraints (e.g., `RideLocked`, final-stage detection, stop-limit cap, previously-rejected candidates, and explicit `Pending` status of the candidate trip) before a reservation is surfaced to the driver.

This bugfix has two goals:
1. Replace the floating Swal popup with an inline green panel/card rendered inside the Active Rides left panel (below the passenger list), so the driver can accept or decline without leaving the navigation view.
2. Ensure all required server-side constraint gates are consistently checked in `SharedRideMatchingService` before a reservation is created and broadcast.

---

## Bug Analysis

### Current Behavior (Defect)

1.1 WHEN a `ReservationCreated` SignalR event arrives on the driver's dashboard THEN the system fires a `Swal.fire()` full-screen modal dialog that blocks the driver's active navigation view

1.2 WHEN the Swal reservation dialog is open THEN the system prevents the driver from interacting with the Active Rides map, passenger list, or navigation controls without first dismissing the dialog

1.3 WHEN `SharedRideMatchingWorker` calls `FindMatchesAsync` on an anchor trip whose `RideLocked` flag is `true` THEN the system may still surface the trip as a candidate in the background scan because `IsEligibleForMatchingAsync` re-checks `RideLocked` but a race condition between the lock check and `CreateReservationAsync` can allow a reservation to be created

1.4 WHEN a candidate trip has already been declined by the same driver in a prior reservation (status `DriverCancelled`) THEN the system does not explicitly filter out previously-rejected candidate trips in `FindMatchesAsync`, and may surface the same candidate again on the next scan tick

1.5 WHEN the total number of stops in the driver's active group would exceed the configured maximum stop limit after adding a new passenger THEN the system does not enforce a stop-count gate in `ScoreCandidate` before scoring the candidate

1.6 WHEN the driver's active ride has entered its final phase (all existing passengers have had their OTPs verified and the trip is close to completion) THEN the system does not enforce a route-lock / final-phase gate beyond the `RideLocked` boolean, leaving a window where reservations are created just before the ride ends

1.7 WHEN the matching worker creates a reservation for a candidate trip THEN the system does not verify that the candidate trip's status is still `Pending` at the exact moment `CreateReservationAsync` persists the record (only checked in `FindMatchesAsync` but not re-verified under a transaction in the reservation layer)

### Expected Behavior (Correct)

2.1 WHEN a `ReservationCreated` SignalR event arrives on the driver's dashboard THEN the system SHALL render an inline green card/panel inside the Active Rides left panel (below the `#arPassList` passenger list section), without opening any Swal modal or overlay

2.2 WHEN the inline reservation card is displayed THEN the system SHALL show pickup location, destination, extra distance, extra ETA, projected savings, driver bonus, current occupancy, and a live countdown timer — all within the card

2.3 WHEN the inline reservation card is displayed THEN the system SHALL provide an "Accept" button and a "Decline" button directly on the card so the driver can act without navigating away from the map or passenger list

2.4 WHEN the driver taps Accept on the inline reservation card THEN the system SHALL call `/Driver/AcceptSharedReservation` and update the card to a "Waiting for passenger…" state without opening a new Swal dialog

2.5 WHEN the driver taps Decline on the inline reservation card THEN the system SHALL call `/Driver/DeclineSharedReservation` and remove the card from the panel without a full-screen confirmation dialog

2.6 WHEN the inline reservation card's countdown timer reaches zero THEN the system SHALL automatically remove the card (reservation expired) without any blocking modal

2.7 WHEN a `ReservationExpired` or `ReservationCancelled` SignalR event arrives THEN the system SHALL remove the inline reservation card if present, and show only a brief non-blocking toast notification

2.8 WHEN `FindMatchesAsync` scans for candidate trips THEN the system SHALL enforce a stop-count gate that returns no candidates when the number of active stops in the anchor group already equals or exceeds the configured maximum stop limit

2.9 WHEN `FindMatchesAsync` scans for candidate trips THEN the system SHALL skip any candidate trip that has an existing `SharedRideReservation` in `DriverCancelled` status for the same driver, so previously-rejected candidates are not re-surfaced on the same anchor trip within the same ride session

2.10 WHEN `CreateReservationAsync` persists a new reservation THEN the system SHALL re-verify under a database transaction that the candidate trip's status is still `Pending` and that no active reservation already exists for that candidate trip, and SHALL abort creation if either condition is violated

2.11 WHEN `IsEligibleForMatchingAsync` evaluates an anchor trip THEN the system SHALL return `false` when the anchor trip's `RideLocked` flag is `true` (this gate already exists and SHALL be maintained without regression)

### Unchanged Behavior (Regression Prevention)

3.1 WHEN a brand-new (non-shared, non-mid-ride) ride request arrives via the `NewTripRequest` SignalR event THEN the system SHALL CONTINUE TO show the request as an inline card in the Requests tab and a non-blocking toast notification, exactly as before

3.2 WHEN the driver is not in an active Shared Ride session and a `ReservationCreated` event arrives THEN the system SHALL CONTINUE TO handle or ignore the event without crashing the dashboard

3.3 WHEN the driver accepts or declines a reservation via the existing `/Driver/AcceptSharedReservation` and `/Driver/DeclineSharedReservation` endpoints THEN the system SHALL CONTINUE TO transition the `SharedRideReservation` status correctly (`DriverReviewing` → `PassengerPending` on accept; `DriverReviewing` → `DriverCancelled` on decline)

3.4 WHEN a passenger confirms a reservation (`PassengerConfirmReservationAsync`) THEN the system SHALL CONTINUE TO enroll the candidate trip into the shared group, recalculate fares and stop sequence, and broadcast `ReservationConfirmed`, `RouteUpdated`, and `SharedRideMidRideMatch` events

3.5 WHEN a `ReservationConfirmed` SignalR event arrives on the driver's dashboard THEN the system SHALL CONTINUE TO refresh the Active Rides panel, update the shared navigation plan, and show a brief success toast

3.6 WHEN the matching worker runs its periodic scan THEN the system SHALL CONTINUE TO skip anchor trips that are already locked (`RideLocked = true`), have no driver assigned, or are outside the configured match window

3.7 WHEN the driver's Active Rides panel is rendered with no active reservation card present THEN the system SHALL CONTINUE TO display the passenger list, stop sequence, navigation plan, and OTP rooms exactly as before — the inline reservation card area SHALL be invisible/empty unless a reservation is pending

3.8 WHEN the existing `Swal.fire()` calls for non-reservation events (ride cancellation, destination reached, commission due, offline toggle, payment confirmation) are present THEN the system SHALL CONTINUE TO use Swal for those events unchanged

---

## Bug Condition (Structured Pseudocode)

### C(X) — Bug Condition

```pascal
FUNCTION isBugCondition(X)
  INPUT: X of type DriverDashboardEvent
  OUTPUT: boolean

  // Bug is triggered when a ReservationCreated event arrives
  // on the driver's dashboard and is handled by showDriverReservationOpportunity
  RETURN X.eventName = "ReservationCreated"
END FUNCTION
```

### Property: Fix Checking

```pascal
// Property: Fix Checking — Reservation card must appear inline, not as Swal modal
FOR ALL X WHERE isBugCondition(X) DO
  result ← handleReservationCreated'(X)
  ASSERT no_swal_modal_opened(result)
  ASSERT inline_card_rendered_in_arPassList(result)
  ASSERT card_contains_accept_and_decline_buttons(result)
  ASSERT countdown_timer_running_in_card(result)
END FOR
```

### Property: Preservation Checking

```pascal
// Property: Preservation Checking — all non-ReservationCreated flows unchanged
FOR ALL X WHERE NOT isBugCondition(X) DO
  ASSERT F(X) = F'(X)
  // i.e., NewTripRequest cards, TripCancelled dialogs,
  // ReservationConfirmed toasts, and all other SignalR handlers
  // behave identically before and after the fix
END FOR
```
