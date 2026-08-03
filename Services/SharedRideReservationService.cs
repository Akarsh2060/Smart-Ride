using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartRide.Models;

namespace SmartRide.Services
{
    public interface ISharedRideReservationService
    {
        Task<SharedRideReservation?> CreateReservationAsync(int anchorTripId, MatchCandidate candidate, CancellationToken ct = default);
        Task<bool> DriverAcceptReservationAsync(int reservationId, int driverId, CancellationToken ct = default);
        Task<bool> DriverDeclineReservationAsync(int reservationId, int driverId, CancellationToken ct = default);
        Task<bool> PassengerConfirmReservationAsync(int reservationId, int userId, CancellationToken ct = default);
        Task<bool> PassengerCancelReservationAsync(int reservationId, int userId, CancellationToken ct = default);
        Task<int> ExpireStaleReservationsAsync(CancellationToken ct = default);
        Task<SharedRideReservation?> GetActiveReservationForTripAsync(int candidateTripId, CancellationToken ct = default);
        Task<SharedRideReservation?> GetReservationByIdAsync(int reservationId, CancellationToken ct = default);
    }

    public sealed class SharedRideReservationService : ISharedRideReservationService
    {
        private readonly ApplicationDbContext _db;
        private readonly SharedRideMatchingOptions _opts;
        private readonly ISharedRideRealtimeService _realtime;
        private readonly ISharedRideMatchingService _matching;
        private readonly ILogger<SharedRideReservationService> _log;

        public SharedRideReservationService(
            ApplicationDbContext db,
            IOptions<SharedRideMatchingOptions> opts,
            ISharedRideRealtimeService realtime,
            ISharedRideMatchingService matching,
            ILogger<SharedRideReservationService> log)
        {
            _db = db;
            _opts = opts.Value;
            _realtime = realtime;
            _matching = matching;
            _log = log;
        }

        public async Task<SharedRideReservation?> CreateReservationAsync(int anchorTripId, MatchCandidate candidate, CancellationToken ct = default)
        {
            using var tx = _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync(
                      System.Data.IsolationLevel.ReadCommitted, ct)
                : null;
            try
            {
                // ── Re-verify inside transaction ──────────────────────────────
                // 1. No active reservation already exists for this candidate
                var existing = await _db.SharedRideReservations
                    .Where(r => r.CandidateTripId == candidate.CandidateTripId
                             && (r.Status == "DriverReviewing" || r.Status == "PassengerPending"))
                    .FirstOrDefaultAsync(ct);

                if (existing != null)
                {
                    _log.LogInformation(
                        "Reservation already active for CandidateTripId={TripId}. Skipping creation.",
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
                var anchor = await _db.Trips.FindAsync(new object[] { anchorTripId }, ct);
                if (anchor == null || !anchor.Driver_ID.HasValue)
                {
                    _log.LogWarning("Anchor trip {AnchorId} not found or has no driver assigned.", anchorTripId);
                    if (tx != null) await tx.RollbackAsync(ct);
                    return null;
                }

                // 4. Get current occupancy in driver's group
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
                    ExpiresAt        = DateTime.UtcNow.AddSeconds(_opts.SharedRideReservationTimeoutSeconds),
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

                // ── Broadcast outside transaction ─────────────────────────────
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
                    "Created SharedRideReservation ID={Id} Status=DriverReviewing for Driver={DriverId}",
                    res.Id, res.DriverId);
                return res;
            }
            catch (Exception ex)
            {
                if (tx != null) { try { await tx.RollbackAsync(ct); } catch { /* ignore */ } }
                _log.LogError(ex, "CreateReservationAsync failed for candidate {CandId}",
                    candidate.CandidateTripId);
                return null;
            }
        }

        public async Task<bool> DriverAcceptReservationAsync(int reservationId, int driverId, CancellationToken ct = default)
        {
            using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            try
            {
                var res = await _db.SharedRideReservations.FindAsync(new object[] { reservationId }, ct);
                if (res == null || res.DriverId != driverId) return false;

                if (res.Status == "PassengerPending" || res.Status == "ReservationConfirmed") return true; // Idempotency
                if (res.Status != "DriverReviewing") return false;

                // Transition to DriverAccepted, and immediately to PassengerPending to start passenger invitation countdown
                res.Status = "PassengerPending";
                res.DriverAcceptedAt = DateTime.UtcNow;
                res.ExpiresAt = DateTime.UtcNow.AddSeconds(_opts.SharedRideReservationTimeoutSeconds);
                await _db.SaveChangesAsync(ct);

                if (tx != null) await tx.CommitAsync(ct);

                // Fetch driver details for passenger
                var driver = await _db.Drivers.FindAsync(new object[] { driverId }, ct);
                var candTrip = await _db.Trips.FindAsync(new object[] { res.CandidateTripId }, ct);

                // Broadcast invitation to the passenger
                var payload = new
                {
                    reservationId = res.Id,
                    reservationKey = res.ReservationKey,
                    driverName = driver?.Name ?? "Driver",
                    vehicle = driver?.CarModel ?? "Vehicle",
                    eta = Math.Round((double)res.EtaMinutes, 1),
                    pickupLocation = candTrip?.PickupLocation ?? "",
                    updatedFare = res.SharedFare,
                    savings = res.ProjectedSavings,
                    timeoutSeconds = _opts.SharedRideReservationTimeoutSeconds
                };

                await _realtime.PublishDriverReservationAcceptedAsync(payload, res.CandidateUserId, ct);

                _log.LogInformation("Reservation ID={Id} accepted by Driver. Transitioned to PassengerPending.", res.Id);
                return true;
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync(ct);
                _log.LogError(ex, "DriverAcceptReservationAsync failed for reservation {ResId}", reservationId);
                return false;
            }
        }

        public async Task<bool> DriverDeclineReservationAsync(int reservationId, int driverId, CancellationToken ct = default)
        {
            using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            try
            {
                var res = await _db.SharedRideReservations.FindAsync(new object[] { reservationId }, ct);
                if (res == null || res.DriverId != driverId) return false;

                if (res.Status == "DriverCancelled") return true; // Idempotency
                if (res.Status != "DriverReviewing") return false;

                res.Status = "DriverCancelled";
                res.CompletedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);

                if (tx != null) await tx.CommitAsync(ct);

                // Notify candidate
                var payload = new { reservationId = res.Id, message = "Driver declined the shared opportunity." };
                await _realtime.PublishDriverReservationRejectedAsync(payload, res.CandidateUserId, ct);

                _log.LogInformation("Reservation ID={Id} declined by Driver. Status set to DriverCancelled.", res.Id);
                return true;
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync(ct);
                _log.LogError(ex, "DriverDeclineReservationAsync failed for reservation {ResId}", reservationId);
                return false;
            }
        }

        public async Task<bool> PassengerConfirmReservationAsync(int reservationId, int userId, CancellationToken ct = default)
        {
            using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            try
            {
                var res = await _db.SharedRideReservations.FindAsync(new object[] { reservationId }, ct);
                if (res == null || res.CandidateUserId != userId) return false;

                if (res.Status == "ReservationConfirmed") return true; // Idempotency
                if (res.Status != "PassengerPending") return false;

                // Perform enrollment
                var enrollResult = await _matching.EnrollPassengerAsync(res.AnchorTripId, res.CandidateTripId, ct);
                if (!enrollResult.Success || enrollResult.Group == null)
                {
                    _log.LogWarning("Enrollment failed during passenger confirmation: {Reason}", enrollResult.ErrorReason);
                    return false;
                }

                res.Status = "ReservationConfirmed";
                res.PassengerConfirmedAt = DateTime.UtcNow;
                res.CompletedAt = DateTime.UtcNow;
                res.GroupId = enrollResult.Group.Id;
                await _db.SaveChangesAsync(ct);

                if (tx != null) await tx.CommitAsync(ct);

                // Generate new navigation plan
                var plan = await _matching.GetNavigationPlanAsync(res.AnchorTripId, ct);
                var activePassengerUserIds = enrollResult.Group.Passengers
                    .Where(p => p.SlotStatus == "Active")
                    .Select(p => p.UserId)
                    .ToList();

                var confirmedPayload = new
                {
                    reservationId = res.Id,
                    groupKey = enrollResult.Group.GroupKey,
                    navigation = plan
                };

                // Broadcast ReservationConfirmed to co-passengers and driver
                await _realtime.PublishReservationConfirmedAsync(confirmedPayload, activePassengerUserIds, res.DriverId, ct);
                
                // Broadcast PassengerReserved to update dashboards
                var reservedPayload = new
                {
                    tripId = res.CandidateTripId,
                    userId = res.CandidateUserId,
                    groupKey = enrollResult.Group.GroupKey,
                    passengerCount = activePassengerUserIds.Count
                };
                await _realtime.PublishPassengerReservedAsync(reservedPayload, activePassengerUserIds, res.DriverId, ct);

                // Publish RouteUpdated
                if (plan != null)
                {
                    await _realtime.PublishRouteUpdatedAsync(plan, activePassengerUserIds, res.DriverId, ct);
                    await _realtime.PublishDriverNavigationUpdatedAsync(plan, res.DriverId, ct);
                }

                // ── Mid-ride shared stop notification ─────────────────────────────────
                // If the anchor trip is already Started (P1 is in-ride), broadcast
                // SharedRideStopAdded to P1 so their map shows the detour pickup stop,
                // and SharedRideMidRideMatch to the driver for the timeline update.
                var anchorTrip = await _db.Trips.FindAsync(new object[] { res.AnchorTripId }, ct);
                var candTrip2  = await _db.Trips.FindAsync(new object[] { res.CandidateTripId }, ct);
                if (anchorTrip != null && anchorTrip.Status == "Started" && candTrip2 != null)
                {
                    // P1 user IDs = all active passengers EXCEPT the newly enrolled P2
                    var p1UserIds = activePassengerUserIds
                        .Where(uid => uid != res.CandidateUserId)
                        .ToList();

                    var stopAddedPayload = new
                    {
                        groupKey    = enrollResult.Group.GroupKey,
                        p2TripId    = res.CandidateTripId,
                        p2UserId    = res.CandidateUserId,
                        pickupLat   = candTrip2.PickupLat,
                        pickupLng   = candTrip2.PickupLng,
                        pickupLabel = candTrip2.PickupLocation ?? "",
                        dropLat     = candTrip2.DropLat,
                        dropLng     = candTrip2.DropLng,
                        dropLabel   = candTrip2.Destination ?? "",
                        navigation  = plan
                    };

                    if (p1UserIds.Any())
                        await _realtime.PublishSharedRideStopAddedAsync(stopAddedPayload, p1UserIds, res.DriverId, ct);

                    await _realtime.PublishSharedRideMidRideMatchAsync(stopAddedPayload, res.DriverId, ct);
                }

                _log.LogInformation("Reservation ID={Id} confirmed by Passenger B. Enrolled successfully.", res.Id);
                return true;
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync(ct);
                _log.LogError(ex, "PassengerConfirmReservationAsync failed for reservation {ResId}", reservationId);
                return false;
            }
        }

        public async Task<bool> PassengerCancelReservationAsync(int reservationId, int userId, CancellationToken ct = default)
        {
            using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
            try
            {
                var res = await _db.SharedRideReservations.FindAsync(new object[] { reservationId }, ct);
                if (res == null || res.CandidateUserId != userId) return false;

                if (res.Status == "PassengerCancelled") return true; // Idempotency
                if (res.Status != "PassengerPending") return false;

                res.Status = "PassengerCancelled";
                res.CompletedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);

                if (tx != null) await tx.CommitAsync(ct);

                // Notify driver that passenger cancelled
                var cancelPayload = new
                {
                    reservationId = res.Id,
                    message = "Passenger B declined the invite."
                };
                await _realtime.PublishReservationCancelledAsync(cancelPayload, res.CandidateUserId, res.DriverId, ct);

                _log.LogInformation("Reservation ID={Id} cancelled by Passenger B. Status set to PassengerCancelled.", res.Id);
                return true;
            }
            catch (Exception ex)
            {
                if (tx != null) await tx.RollbackAsync(ct);
                _log.LogError(ex, "PassengerCancelReservationAsync failed for reservation {ResId}", reservationId);
                return false;
            }
        }

        public async Task<int> ExpireStaleReservationsAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            var expiredList = await _db.SharedRideReservations
                .Where(r => (r.Status == "DriverReviewing" || r.Status == "PassengerPending") && r.ExpiresAt <= now)
                .ToListAsync(ct);

            if (expiredList.Count == 0) return 0;

            int count = 0;
            foreach (var res in expiredList)
            {
                using var tx = _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;
                try
                {
                    // Re-fetch to prevent race conditions
                    var activeRes = await _db.SharedRideReservations.FindAsync(new object[] { res.Id }, ct);
                    if (activeRes == null || (activeRes.Status != "DriverReviewing" && activeRes.Status != "PassengerPending"))
                    {
                        if (tx != null) await tx.RollbackAsync(ct);
                        continue;
                    }

                    activeRes.Status = "ReservationExpired";
                    activeRes.CompletedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(ct);

                    if (tx != null) await tx.CommitAsync(ct);

                    // Broadcast ReservationExpired event to driver and passenger
                    var payload = new
                    {
                        reservationId = activeRes.Id,
                        candidateTripId = activeRes.CandidateTripId,
                        message = "Reservation expired due to timeout."
                    };

                    await _realtime.PublishReservationExpiredAsync(payload, activeRes.CandidateUserId, activeRes.DriverId, ct);

                    _log.LogInformation("Reservation ID={Id} expired. Status set to ReservationExpired.", activeRes.Id);
                    count++;
                }
                catch (Exception ex)
                {
                    if (tx != null) await tx.RollbackAsync(ct);
                    _log.LogError(ex, "Failed to expire reservation {ResId}", res.Id);
                }
            }

            return count;
        }

        public async Task<SharedRideReservation?> GetActiveReservationForTripAsync(int candidateTripId, CancellationToken ct = default)
        {
            return await _db.SharedRideReservations
                .Where(r => r.CandidateTripId == candidateTripId 
                         && (r.Status == "DriverReviewing" || r.Status == "PassengerPending"))
                .FirstOrDefaultAsync(ct);
        }

        public async Task<SharedRideReservation?> GetReservationByIdAsync(int reservationId, CancellationToken ct = default)
        {
            return await _db.SharedRideReservations.FindAsync(new object[] { reservationId }, ct);
        }
    }
}
