using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartRide.Models;
using SmartRide.Hubs;

namespace SmartRide.Services
{
    /// <summary>
    /// Production implementation of <see cref="ISharedRideMatchingService"/>.
    ///
    /// Design contract
    /// ───────────────
    /// • Passenger A's ride starts the instant the driver accepts — this service
    ///   is NEVER called on the hot path of AcceptRide.  It runs in the background.
    /// • All DB writes use optimistic concurrency retries so concurrent scanners
    ///   never corrupt fare data.
    /// • Pure Haversine geometry — no external HTTP calls, no OSRM dependency.
    /// • Scoped lifetime: one instance per background-scan tick or HTTP request.
    /// </summary>
    public sealed class SharedRideMatchingService : ISharedRideMatchingService
    {
        private readonly ApplicationDbContext      _db;
        private readonly SharedRideMatchingOptions _opts;
        private readonly ILogger<SharedRideMatchingService> _log;
        private readonly IHubContext<TripHub> _tripHub;

        public SharedRideMatchingService(
            ApplicationDbContext db,
            IOptions<SharedRideMatchingOptions> opts,
            ILogger<SharedRideMatchingService> log,
            IHubContext<TripHub> tripHub)
        {
            _db   = db;
            _opts = opts.Value;
            _log  = log;
            _tripHub = tripHub;
        }

        // ── IsEligibleForMatchingAsync ────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<bool> IsEligibleForMatchingAsync(
            int tripId,
            CancellationToken ct = default)
        {
            var trip = await _db.Trips.FindAsync(new object[] { tripId }, ct);
            if (trip is null) return false;

            // Must be a shared ride that is active
            if (trip.RideMode != "Shared") return false;
            if (trip.Status is not ("Confirmed" or "Started")) return false;

            // Must not already be locked
            if (trip.RideLocked == true) return false;

            // Must be within the match window
            var window = DateTime.UtcNow.AddMinutes(-_opts.TripMatchWindowMinutes);
            if (trip.BookingDate.ToUniversalTime() < window) return false;

            // Must have a driver (background scan only runs on accepted trips)
            if (!trip.Driver_ID.HasValue) return false;

            // Driver's cab must still have spare capacity
            var cabData = _db.CabTypes.FirstOrDefault(c => c.Name == trip.CabType);
            if (cabData is null) return false;

            var seatsUsed = await _db.Trips
                .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId
                         && t.Status != "Cancelled"
                         && t.Status != "Completed")
                .SumAsync(t => t.Seats, ct);

            return seatsUsed < cabData.Capacity;
        }

        // ── FindMatchesAsync ──────────────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<IReadOnlyList<MatchCandidate>> FindMatchesAsync(
            int anchorTripId,
            CancellationToken ct = default)
        {
            // Load anchor trip
            var anchor = await _db.Trips.FindAsync(new object[] { anchorTripId }, ct);
            if (anchor is null)
            {
                _log.LogWarning("FindMatchesAsync: anchor trip {Id} not found.", anchorTripId);
                return Array.Empty<MatchCandidate>();
            }

            if (!anchor.Driver_ID.HasValue)
                return Array.Empty<MatchCandidate>();

            // Cab capacity for seat check
            var cabData = await _db.CabTypes
                .FirstOrDefaultAsync(c => c.Name == anchor.CabType, ct);
            if (cabData is null)
                return Array.Empty<MatchCandidate>();

            // Current seats consumed by the anchor group
            int seatsInGroup = await _db.Trips
                .Where(t => t.SharedRideGroupId == anchor.SharedRideGroupId
                         && t.Status != "Cancelled"
                         && t.Status != "Completed")
                .SumAsync(t => t.Seats, ct);

            int seatsAvailable = cabData.Capacity - seatsInGroup;
            if (seatsAvailable <= 0) return Array.Empty<MatchCandidate>();

            // ── Gate A: stop-count cap ────────────────────────────────────────
            // Each passenger adds a pickup + drop stop. Cap at StopLimit so the
            // route doesn't become unmanageably long.
            int activeSlots = await _db.SharedRidePassengers
                .Where(p => _db.SharedRideGroups
                    .Where(g => g.GroupKey == anchor.SharedRideGroupId)
                    .Select(g => g.Id)
                    .Contains(p.SharedRideGroupId)
                 && p.SlotStatus == "Active")
                .CountAsync(ct);

            if (activeSlots >= _opts.StopLimit)
            {
                _log.LogDebug(
                    "FindMatchesAsync: anchor {Id} has {Slots} active slots at StopLimit {Limit}. Skipping scan.",
                    anchorTripId, activeSlots, _opts.StopLimit);
                return Array.Empty<MatchCandidate>();
            }

            // ── Gate B: previously-rejected candidates ────────────────────────
            // Trips the same driver already declined (DriverCancelled) are not
            // re-surfaced on subsequent scan ticks in this ride session.
            var rejectedIds = await _db.SharedRideReservations
                .Where(r => r.DriverId == anchor.Driver_ID.Value
                         && r.Status == "DriverCancelled")
                .Select(r => r.CandidateTripId)
                .Distinct()
                .ToListAsync(ct);

            // Anchor geometry
            double driverLat = anchor.DriverCurrentLat != 0
                ? anchor.DriverCurrentLat : anchor.PickupLat;
            double driverLng = anchor.DriverCurrentLng != 0
                ? anchor.DriverCurrentLng : anchor.PickupLng;

            double anchorBearing = SharedRideGeoHelper.BearingDegrees(
                anchor.PickupLat, anchor.PickupLng,
                anchor.DropLat,   anchor.DropLng);

            // Window cutoff
            var cutoff = DateTime.UtcNow.AddMinutes(-_opts.TripMatchWindowMinutes);

            // Find candidate trips: Shared, Pending, same cab type, within window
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

            var results = new List<MatchCandidate>(candidates.Count);

            foreach (var cand in candidates)
            {
                var mc = ScoreCandidate(anchor, cand, driverLat, driverLng,
                                        anchorBearing, cabData, activeSlots);
                if (mc is not null)
                    results.Add(mc);
            }

            results.Sort((a, b) => b.Score.CompareTo(a.Score));
            return results;
        }

        // ── ScoreCandidate (private) ──────────────────────────────────────────

        private MatchCandidate? ScoreCandidate(
            TripModel anchor,
            TripModel cand,
            double driverLat, double driverLng,
            double anchorBearing,
            CabType cabData,
            int activeSlots)
        {
            // ── Gate 1: same travel direction ─────────────────────────────────
            double candBearing = SharedRideGeoHelper.BearingDegrees(
                cand.PickupLat, cand.PickupLng,
                cand.DropLat,   cand.DropLng);

            if (SharedRideGeoHelper.BearingDifference(anchorBearing, candBearing)
                    > _opts.MaxBearingDifferenceDegrees)
                return null;

            // ── Gate 2: pickup must be ahead of driver ────────────────────────
            if (!SharedRideGeoHelper.IsPickupAheadOfDriver(
                    driverLat, driverLng,
                    anchor.DropLat, anchor.DropLng,
                    cand.PickupLat, cand.PickupLng,
                    _opts.MaxBearingDifferenceDegrees,
                    _opts.DriverPassedPickupThresholdKm))
                return null;

            // ── Gate 3: detour limits (must be ≤ 0.5 km / 500 meters) ──────────
            double detourKm = SharedRideGeoHelper.DetourKm(
                driverLat, driverLng,
                anchor.DropLat, anchor.DropLng,
                cand.PickupLat, cand.PickupLng);

            double anchorRoadKm = SharedRideGeoHelper.RoadDistanceKm(
                anchor.PickupLat, anchor.PickupLng,
                anchor.DropLat,   anchor.DropLng);

            double detourPercent = anchorRoadKm > 0
                ? (detourKm / anchorRoadKm) * 100.0 : 100.0;

            if (detourKm > _opts.MaxDetourKm) return null; // Detour limit from options
            if (detourPercent > _opts.MaxDetourPercent) return null;

            double detourMinutes = detourKm / _opts.AverageSpeedKmh * 60.0;
            if (detourMinutes > _opts.MaxDetourMinutes) return null; // Delay threshold from options

            // ── Gate 4: minimum route overlap (must be ≥ 1.5 km common route distance)
            double candRoadKm = SharedRideGeoHelper.RoadDistanceKm(
                cand.PickupLat, cand.PickupLng, cand.DropLat, cand.DropLng);

            double sharedKm  = SharedRideGeoHelper.OverlapKm(
                anchor.PickupLat, anchor.PickupLng, anchor.DropLat, anchor.DropLng,
                cand.PickupLat,   cand.PickupLng,   cand.DropLat,   cand.DropLng);

            if (sharedKm < 5.0) return null; // Minimum 5km overlap required for route combination

            double overlapPercent = SharedRideGeoHelper.OverlapPercent(
                anchor.PickupLat, anchor.PickupLng, anchor.DropLat, anchor.DropLng,
                cand.PickupLat,   cand.PickupLng,   cand.DropLat,   cand.DropLng);

            if (overlapPercent < _opts.MinRouteOverlapPercent) return null;

            // ── Gate 5: ETA ───────────────────────────────────────────────────
            double etaKm = SharedRideGeoHelper.HaversineKm(
                driverLat, driverLng, cand.PickupLat, cand.PickupLng);
            double etaMinutes = etaKm / _opts.AverageSpeedKmh * 60.0;

            if (etaMinutes > _opts.MaxPickupEtaMinutes) return null;

            // ── Fare projections ──────────────────────────────────────────────
            double privateKm = Math.Max(0, candRoadKm - sharedKm);

            decimal soloFare = SharedRideGeoHelper.SoloFare(
                candRoadKm, cabData.BaseFare, cabData.PerKmFare);

            // Passenger count = current active slots + 1 for the candidate being scored
            int passengerCount = activeSlots + 1;

            decimal sharedFare = SharedRideGeoHelper.SharedFare(
                privateKm, sharedKm, passengerCount, cabData.BaseFare, cabData.PerKmFare);

            decimal savings = Math.Max(0, soloFare - sharedFare);

            // ── Weighted scoring ──────────────────────────────────────────────

            // Each component normalised to [0, 100] then weighted
            double overlapScore = Math.Min(100, overlapPercent);

            // Detour: 100 = zero detour; 0 = detour at MaxDetourKm
            double detourScore = _opts.MaxDetourKm > 0
                ? Math.Max(0, 100.0 * (1.0 - detourKm / _opts.MaxDetourKm))
                : 100;

            // ETA: 100 = instant; 0 = MaxPickupEtaMinutes
            double etaScore = _opts.MaxPickupEtaMinutes > 0
                ? Math.Max(0, 100.0 * (1.0 - etaMinutes / _opts.MaxPickupEtaMinutes))
                : 100;

            // Shared distance: ratio of sharedKm to candRoadKm
            double sharedDistScore = candRoadKm > 0
                ? Math.Min(100, (sharedKm / candRoadKm) * 100.0)
                : 0;

            // Savings: normalised against solo fare
            double savingsScore = soloFare > 0
                ? Math.Min(100, (double)(savings / soloFare) * 100.0)
                : 0;

            double composite =
                overlapScore   * _opts.WeightRouteOverlap  +
                detourScore    * _opts.WeightDetour         +
                etaScore       * _opts.WeightEta            +
                sharedDistScore* _opts.WeightSharedDistance +
                savingsScore   * _opts.WeightSavings;

            if (composite < _opts.MinimumScore) return null;

            return new MatchCandidate
            {
                CandidateTripId    = cand.Trip_ID,
                CandidateUserId    = cand.User_ID,
                Score              = Math.Round(composite, 2),
                RouteOverlapScore  = Math.Round(overlapScore,    2),
                DetourScore        = Math.Round(detourScore,     2),
                EtaScore           = Math.Round(etaScore,        2),
                SharedDistScore    = Math.Round(sharedDistScore, 2),
                SavingsScore       = Math.Round(savingsScore,    2),
                RouteOverlapPercent= Math.Round(overlapPercent,  2),
                DetourKm           = Math.Round(detourKm,        3),
                EtaMinutes         = Math.Round(etaMinutes,      2),
                SharedDistanceKm   = Math.Round(sharedKm,        3),
                ProjectedSavings   = savings,
                SoloFare           = soloFare,
                SharedFare         = sharedFare
            };
        }

        // ── GetOrCreateGroupAsync ─────────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<SharedRideGroup> GetOrCreateGroupAsync(
            int anchorTripId,
            CancellationToken ct = default)
        {
            var anchor = await _db.Trips.FindAsync(new object[] { anchorTripId }, ct)
                ?? throw new InvalidOperationException($"Trip {anchorTripId} not found.");

            // Check for existing group via GroupKey = SharedRideGroupId
            SharedRideGroup? group = null;
            if (!string.IsNullOrEmpty(anchor.SharedRideGroupId))
            {
                group = await _db.SharedRideGroups
                    .Include(g => g.Passengers)
                    .FirstOrDefaultAsync(g => g.GroupKey == anchor.SharedRideGroupId, ct);
            }

            if (group is not null) return group;

            // Create new group
            string key = anchor.SharedRideGroupId
                ?? Guid.NewGuid().ToString("N")[..8];

            // Ensure the trip itself has the key set
            if (string.IsNullOrEmpty(anchor.SharedRideGroupId))
            {
                anchor.SharedRideGroupId = key;
                anchor.SharedActivatedAt = DateTime.UtcNow;
            }

            double roadKm = SharedRideGeoHelper.RoadDistanceKm(
                anchor.PickupLat, anchor.PickupLng,
                anchor.DropLat,   anchor.DropLng);

            group = new SharedRideGroup
            {
                GroupKey         = key,
                CabType          = anchor.CabType,
                DriverId         = anchor.Driver_ID,
                GroupStatus      = "Open",
                CreatedAt        = DateTime.UtcNow,
                TotalRouteKm     = (decimal)roadKm,
                SharedDistanceKm = 0m
            };
            _db.SharedRideGroups.Add(group);
            await _db.SaveChangesAsync(ct);

            // Seed anchor passenger row
            var cabData = await _db.CabTypes
                .FirstOrDefaultAsync(c => c.Name == anchor.CabType, ct);

            decimal soloFare = cabData is not null
                ? SharedRideGeoHelper.SoloFare(roadKm, cabData.BaseFare, cabData.PerKmFare)
                : 0m;

            if (anchor.SharedRidePassengerId is null)
            {
                var slot = new SharedRidePassenger
                {
                    SharedRideGroupId = group.Id,
                    TripId            = anchor.Trip_ID,
                    UserId            = anchor.User_ID,
                    OriginalFare      = soloFare,
                    CurrentFare       = soloFare,
                    Savings           = 0m,
                    PrivateDistanceKm = (decimal)roadKm,
                    SharedDistanceKm  = 0m,
                    SeatsBooked       = Math.Max(1, anchor.Seats),
                    SlotStatus        = "Active",
                    JoinedAt          = DateTime.UtcNow,
                    PickupLat         = anchor.PickupLat,
                    PickupLng         = anchor.PickupLng,
                    DropLat           = anchor.DropLat,
                    DropLng           = anchor.DropLng
                };
                _db.SharedRidePassengers.Add(slot);
                await _db.SaveChangesAsync(ct);

                anchor.SharedRidePassengerId = slot.Id;
                anchor.SoloFare              = soloFare;
                anchor.SharedActivatedAt     = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
            }

            return group;
        }

        // ── EnrollPassengerAsync ──────────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<EnrollResult> EnrollPassengerAsync(
            int anchorTripId,
            int candidateTripId,
            CancellationToken ct = default)
        {
            // ── Load anchor ───────────────────────────────────────────────────
            var anchor = await _db.Trips.FindAsync(new object[] { anchorTripId }, ct);
            if (anchor is null)
                return Fail($"Anchor trip {anchorTripId} not found.");

            if (anchor.RideLocked == true)
                return Fail("Group is locked — enrollment closed.");

            // ── Load / create group ───────────────────────────────────────────
            var group = await GetOrCreateGroupAsync(anchorTripId, ct);

            if (group.GroupStatus is "Locked" or "Completed" or "Cancelled")
                return Fail($"Group {group.GroupKey} is {group.GroupStatus}.");

            // ── Load candidate ────────────────────────────────────────────────
            var cand = await _db.Trips.FindAsync(new object[] { candidateTripId }, ct);
            if (cand is null)
                return Fail($"Candidate trip {candidateTripId} not found.");

            if (cand.Status != "Pending")
                return Fail($"Candidate trip {candidateTripId} is not Pending (status={cand.Status}).");

            // Idempotency: already in this group?
            bool alreadyEnrolled = await _db.SharedRidePassengers
                .AnyAsync(p => p.TripId == candidateTripId
                            && p.SharedRideGroupId == group.Id, ct);
            if (alreadyEnrolled)
                return new EnrollResult { Success = true, Group = group };

            // ── Seat check ────────────────────────────────────────────────────
            var cabData = await _db.CabTypes
                .FirstOrDefaultAsync(c => c.Name == anchor.CabType, ct);
            if (cabData is null)
                return Fail($"Cab type '{anchor.CabType}' not found.");

            var seatsUsed = await _db.SharedRidePassengers
                .Where(p => p.SharedRideGroupId == group.Id && p.SlotStatus == "Active")
                .SumAsync(p => p.SeatsBooked, ct);

            if (seatsUsed + Math.Max(1, cand.Seats) > cabData.Capacity)
                return Fail("Not enough seats in vehicle.");

            // ── Re-score to confirm still valid ───────────────────────────────
            double driverLat = anchor.DriverCurrentLat != 0 ? anchor.DriverCurrentLat : anchor.PickupLat;
            double driverLng = anchor.DriverCurrentLng != 0 ? anchor.DriverCurrentLng : anchor.PickupLng;
            double anchorBearing = SharedRideGeoHelper.BearingDegrees(
                anchor.PickupLat, anchor.PickupLng, anchor.DropLat, anchor.DropLng);

            // Get current active slots for this group
            int currentActiveSlots = await _db.SharedRidePassengers
                .Where(p => p.SharedRideGroupId == group.Id && p.SlotStatus == "Active")
                .CountAsync(ct);

            var mc = ScoreCandidate(anchor, cand, driverLat, driverLng, anchorBearing, cabData, currentActiveSlots);
            if (mc is null)
                return Fail("Candidate no longer meets matching criteria.");

            // ── Create SharedRidePassenger slot for candidate ─────────────────
            var candSlot = new SharedRidePassenger
            {
                SharedRideGroupId = group.Id,
                TripId            = cand.Trip_ID,
                UserId            = cand.User_ID,
                OriginalFare      = mc.SoloFare,
                CurrentFare       = mc.SharedFare,
                Savings           = mc.ProjectedSavings,
                PrivateDistanceKm = (decimal)(mc.SharedDistanceKm > 0
                    ? SharedRideGeoHelper.RoadDistanceKm(cand.PickupLat, cand.PickupLng, cand.DropLat, cand.DropLng) - mc.SharedDistanceKm
                    : SharedRideGeoHelper.RoadDistanceKm(cand.PickupLat, cand.PickupLng, cand.DropLat, cand.DropLng)),
                SharedDistanceKm  = (decimal)mc.SharedDistanceKm,
                SeatsBooked       = Math.Max(1, cand.Seats),
                SlotStatus        = "Active",
                JoinedAt          = DateTime.UtcNow,
                PickupLat         = cand.PickupLat,
                PickupLng         = cand.PickupLng,
                DropLat           = cand.DropLat,
                DropLng           = cand.DropLng
            };
            _db.SharedRidePassengers.Add(candSlot);

            // ── Update candidate trip ─────────────────────────────────────────
            cand.SharedRideGroupId    = group.GroupKey;
            cand.Driver_ID            = anchor.Driver_ID;
            cand.Status               = "Confirmed";
            cand.AcceptedAt           = DateTime.UtcNow;
            cand.SoloFare             = mc.SoloFare;
            cand.SharedFare           = mc.SharedFare;
            cand.SharedDistanceKm     = (decimal)mc.SharedDistanceKm;
            cand.PrivateDistanceKm    = candSlot.PrivateDistanceKm;
            cand.SharedActivatedAt    = DateTime.UtcNow;
            cand.TotalFare            = mc.SharedFare.ToString("F2");
            
            // OTP is now generated when driver reaches pickup location, not on enrollment
            // No need to copy OTP from anchor to candidate

            // ── Update anchor's slot and trip with shared overlap ──────────────
            var anchorSlot = await _db.SharedRidePassengers
                .FirstOrDefaultAsync(p => p.SharedRideGroupId == group.Id && p.TripId == anchor.Trip_ID, ct);
            if (anchorSlot is not null)
            {
                anchorSlot.SharedDistanceKm = (decimal)mc.SharedDistanceKm;
                anchorSlot.PrivateDistanceKm = (decimal)Math.Max(0.1, (double)anchorSlot.OriginalFare / (double)(cabData.PerKmFare != 0 ? cabData.PerKmFare : 15m) - mc.SharedDistanceKm);
                
                anchor.SharedDistanceKm = anchorSlot.SharedDistanceKm;
                anchor.PrivateDistanceKm = anchorSlot.PrivateDistanceKm;
            }

            // ── Recalculate fares for existing group members ──────────────────
            await RecalculateGroupFaresAsync(group.Id, cabData, ct);

            // ── Update group shared distance ──────────────────────────────────
            group.SharedDistanceKm += (decimal)mc.SharedDistanceKm;

            // Recalculate optimized stop sequence
            await RecalculateStopSequenceAsync(group.Id, driverLat, driverLng, ct);

            // Save everything atomically with retry
            bool saved = false;
            int retries = 3;
            while (!saved && retries > 0)
            {
                try
                {
                    await _db.SaveChangesAsync(ct);
                    saved = true;
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    retries--;
                    if (retries == 0)
                    {
                        _log.LogError(ex, "EnrollPassengerAsync: concurrency conflict for trip {CandId}", candidateTripId);
                        return Fail("Concurrency conflict — please retry.");
                    }
                    foreach (var entry in ex.Entries)
                    {
                        var db = await entry.GetDatabaseValuesAsync(ct);
                        if (db is null) entry.State = EntityState.Detached;
                        else entry.OriginalValues.SetValues(db);
                    }
                    await Task.Delay(Random.Shared.Next(100, 300), ct);
                }
            }

            // Back-fill SharedRidePassengerId on the candidate trip now that slot has an Id
            cand.SharedRidePassengerId = candSlot.Id;
            await _db.SaveChangesAsync(ct);

            _log.LogInformation(
                "Enrolled trip {CandId} into group {GroupKey}. Score={Score:F1}, Savings=₹{Savings}",
                candidateTripId, group.GroupKey, mc.Score, mc.ProjectedSavings);

            // Send updated navigation plan to driver with combined route
            try
            {
                var plan = await GetNavigationPlanAsync(anchor.Trip_ID);
                if (plan != null && anchor.Driver_ID.HasValue)
                {
                    await _tripHub.Clients.Group($"Driver_{anchor.Driver_ID.Value}").SendAsync("DriverNavigationUpdated", plan);

                    // Also notify all passengers in the group
                    var groupTrips = await _db.Trips
                        .Where(t => t.SharedRideGroupId == group.GroupKey && t.Status != "Cancelled" && t.Status != "Completed")
                        .ToListAsync();
                    foreach (var gt in groupTrips)
                    {
                        await _tripHub.Clients.Group($"Passenger_{gt.User_ID}").SendAsync("RouteUpdated", plan);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to send navigation update after enrollment");
            }

            return new EnrollResult { Success = true, Group = group };
        }

        // ── LockGroupAsync ────────────────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<LockResult> LockGroupAsync(
            int anchorTripId,
            int driverId,
            CancellationToken ct = default)
        {
            var anchor = await _db.Trips.FindAsync(new object[] { anchorTripId }, ct);
            if (anchor is null)
                return new LockResult { Success = false, ErrorReason = $"Trip {anchorTripId} not found." };

            if (string.IsNullOrEmpty(anchor.SharedRideGroupId))
                return new LockResult { Success = false, ErrorReason = "Trip has no shared group." };

            var group = await _db.SharedRideGroups
                .Include(g => g.Passengers)
                .FirstOrDefaultAsync(g => g.GroupKey == anchor.SharedRideGroupId, ct);

            if (group is null)
            {
                // Group row may not exist yet if AcceptRide ran before GetOrCreateGroup
                // Create it now so we can lock it immediately
                group = await GetOrCreateGroupAsync(anchorTripId, ct);
            }

            // Idempotent
            if (group.GroupStatus == "Locked")
                return new LockResult { Success = true };

            group.GroupStatus = "Locked";
            group.LockedAt    = DateTime.UtcNow;
            group.DriverId    = driverId;

            // Lock every trip in the group
            var groupTrips = await _db.Trips
                .Where(t => t.SharedRideGroupId == anchor.SharedRideGroupId
                         && t.Status != "Cancelled"
                         && t.Status != "Completed")
                .ToListAsync(ct);

            foreach (var t in groupTrips)
            {
                t.RideLocked  = true;
                t.Driver_ID   = driverId;
            }

            await _db.SaveChangesAsync(ct);

            _log.LogInformation(
                "Group {GroupKey} locked by driver {DriverId}. Members={Count}",
                group.GroupKey, driverId, groupTrips.Count);

            return new LockResult { Success = true };
        }

        /// <summary>
        /// Recalculates CurrentFare and Savings for every Active slot in the group
        /// using the overlap-based formula.  Called after each new enrollment and
        /// by <see cref="UpdateGroupFaresAsync"/>.
        /// </summary>
        private async Task RecalculateGroupFaresAsync(
            int groupId,
            CabType cabData,
            CancellationToken ct)
        {
            var slots = await _db.SharedRidePassengers
                .Where(p => p.SharedRideGroupId == groupId && p.SlotStatus == "Active")
                .ToListAsync(ct);

            if (slots.Count == 0) return;

            int n = slots.Count;

            foreach (var slot in slots)
            {
                decimal newFare = SharedRideGeoHelper.SharedFare(
                    (double)slot.PrivateDistanceKm,
                    (double)slot.SharedDistanceKm,
                    n,
                    cabData.BaseFare,
                    cabData.PerKmFare);

                slot.CurrentFare = newFare;
                slot.Savings     = Math.Max(0m, slot.OriginalFare - newFare);
                slot.SavingsPercentage = slot.OriginalFare > 0
                    ? Math.Round(slot.Savings / slot.OriginalFare * 100m, 2)
                    : 0m;

                // Also update the trip's TotalFare so existing controllers see it
                var trip = await _db.Trips.FindAsync(new object[] { slot.TripId }, ct);
                if (trip is not null)
                {
                    trip.TotalFare  = newFare.ToString("F2");
                    trip.SharedFare = newFare;
                    trip.SharedDistanceKm  = slot.SharedDistanceKm;
                    trip.PrivateDistanceKm = slot.PrivateDistanceKm;
                }
            }
        }

        // ── UpdateGroupFaresAsync ─────────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<FareUpdateResult> UpdateGroupFaresAsync(
            int groupId,
            CancellationToken ct = default)
        {
            var group = await _db.SharedRideGroups
                .FirstOrDefaultAsync(g => g.Id == groupId, ct);

            if (group is null)
                return new FareUpdateResult
                {
                    Success = false,
                    ErrorReason = $"Group {groupId} not found."
                };

            if (group.GroupStatus is "Completed" or "Cancelled")
                return new FareUpdateResult
                {
                    Success = false,
                    ErrorReason = $"Group {group.GroupKey} is {group.GroupStatus}."
                };

            var slots = await _db.SharedRidePassengers
                .Where(p => p.SharedRideGroupId == groupId && p.SlotStatus == "Active")
                .ToListAsync(ct);

            if (slots.Count == 0)
                return new FareUpdateResult { Success = true, FaresChanged = false };

            // Resolve cab rates from any member trip
            var firstTrip = await _db.Trips.FindAsync(new object[] { slots[0].TripId }, ct);
            if (firstTrip is null)
                return new FareUpdateResult
                {
                    Success = false,
                    ErrorReason = $"Trip {slots[0].TripId} not found for group {groupId}."
                };

            var cabData = await _db.CabTypes
                .FirstOrDefaultAsync(c => c.Name == firstTrip.CabType, ct);
            if (cabData is null)
                return new FareUpdateResult
                {
                    Success = false,
                    ErrorReason = $"Cab type '{firstTrip.CabType}' not found."
                };

            // Snapshot old fares before recalculation
            var oldFares = slots.ToDictionary(s => s.Id, s => s.CurrentFare);

            await RecalculateGroupFaresAsync(groupId, cabData, ct);

            // Persist with concurrency retry (same pattern as EnrollPassengerAsync)
            int maxRetries = Math.Max(1, _opts.WorkerMaxRetries);
            int retries = maxRetries;
            while (retries > 0)
            {
                try
                {
                    await _db.SaveChangesAsync(ct);
                    break;
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    retries--;
                    if (retries == 0)
                    {
                        _log.LogError(ex,
                            "UpdateGroupFaresAsync: concurrency conflict for group {GroupId}", groupId);
                        return new FareUpdateResult
                        {
                            Success = false,
                            ErrorReason = "Concurrency conflict — please retry."
                        };
                    }

                    foreach (var entry in ex.Entries)
                    {
                        var dbVals = await entry.GetDatabaseValuesAsync(ct);
                        if (dbVals is null) entry.State = EntityState.Detached;
                        else entry.OriginalValues.SetValues(dbVals);
                    }

                    await Task.Delay(Random.Shared.Next(100, 300), ct);
                    // Re-apply recalculation after refresh so we don't write stale values
                    await RecalculateGroupFaresAsync(groupId, cabData, ct);
                }
            }

            // Reload slots to build change list (entities already updated in-memory)
            var changes = new List<FareChange>();
            foreach (var slot in slots)
            {
                decimal oldFare = oldFares[slot.Id];
                if (slot.CurrentFare != oldFare)
                {
                    changes.Add(new FareChange
                    {
                        TripId  = slot.TripId,
                        UserId  = slot.UserId,
                        OldFare = oldFare,
                        NewFare = slot.CurrentFare
                    });
                }
            }

            if (changes.Count > 0)
            {
                _log.LogInformation(
                    "UpdateGroupFaresAsync: group {GroupKey} updated {Count} passenger fare(s).",
                    group.GroupKey, changes.Count);
            }

            return new FareUpdateResult
            {
                Success      = true,
                FaresChanged = changes.Count > 0,
                Changes      = changes
            };
        }

        // ── CancelSharedPassengerAsync ────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<CancelSharedResult> CancelSharedPassengerAsync(
            int tripId,
            int userId,
            CancellationToken ct = default)
        {
            // Relational providers get a real transaction; InMemory tests skip it.
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx = null;
            if (_db.Database.IsRelational())
                tx = await _db.Database.BeginTransactionAsync(ct);

            try
            {
                var trip = await _db.Trips.FindAsync(new object[] { tripId }, ct);
                if (trip is null)
                    return new CancelSharedResult { Success = false, ErrorReason = "Trip not found." };

                if (trip.User_ID != userId)
                    return new CancelSharedResult { Success = false, ErrorReason = "Unauthorized." };

                if (trip.Status is "Cancelled" or "Completed")
                {
                    if (tx is not null) await tx.CommitAsync(ct);
                    return new CancelSharedResult { Success = true, PassengerRemoved = true };
                }

                // Non-shared: just cancel the trip
                if (string.IsNullOrEmpty(trip.SharedRideGroupId) && trip.SharedRidePassengerId is null)
                {
                    trip.Status = "Cancelled";
                    await _db.SaveChangesAsync(ct);
                    if (tx is not null) await tx.CommitAsync(ct);
                    return new CancelSharedResult { Success = true, PassengerRemoved = true };
                }

                var group = await _db.SharedRideGroups
                    .Include(g => g.Passengers)
                    .FirstOrDefaultAsync(g => g.GroupKey == trip.SharedRideGroupId, ct);

                if (group is null)
                {
                    trip.Status = "Cancelled";
                    await _db.SaveChangesAsync(ct);
                    if (tx is not null) await tx.CommitAsync(ct);
                    return new CancelSharedResult { Success = true, PassengerRemoved = true };
                }

                var slots = group.Passengers
                    .Where(p => p.SlotStatus == "Active")
                    .OrderBy(p => p.JoinedAt)
                    .ToList();

                var mySlot = slots.FirstOrDefault(p => p.TripId == tripId)
                          ?? group.Passengers.FirstOrDefault(p => p.TripId == tripId);

                bool isAnchor = mySlot is not null
                    && slots.Count > 0
                    && slots[0].TripId == tripId;

                trip.Status = "Cancelled";
                if (mySlot is not null)
                {
                    mySlot.SlotStatus = "Cancelled";
                    mySlot.FinishedAt = DateTime.UtcNow;
                }

                if (isAnchor || slots.Count <= 1)
                {
                    foreach (var slot in slots.Where(s => s.TripId != tripId))
                    {
                        slot.SlotStatus = "Cancelled";
                        slot.FinishedAt = DateTime.UtcNow;
                        var other = await _db.Trips.FindAsync(new object[] { slot.TripId }, ct);
                        if (other is not null && other.Status is not ("Cancelled" or "Completed"))
                            other.Status = "Cancelled";
                    }

                    group.GroupStatus = "Cancelled";
                    group.CompletedAt = DateTime.UtcNow;

                    var groupTrips = await _db.Trips
                        .Where(t => t.SharedRideGroupId == group.GroupKey)
                        .ToListAsync(ct);
                    foreach (var t in groupTrips)
                        t.RideLocked = true;

                    await _db.SaveChangesAsync(ct);
                    if (tx is not null) await tx.CommitAsync(ct);

                    _log.LogInformation(
                        "CancelShared: group {GroupKey} dissolved by anchor trip {TripId}.",
                        group.GroupKey, tripId);

                    return new CancelSharedResult
                    {
                        Success = true,
                        GroupDissolved = true,
                        GroupId = group.Id,
                        GroupKey = group.GroupKey
                    };
                }

                // Passenger B+ cancels → restore remaining fares
                await _db.SaveChangesAsync(ct);
                if (tx is not null)
                {
                    await tx.CommitAsync(ct);
                    await tx.DisposeAsync();
                    tx = null;
                }

                var remaining = await _db.SharedRidePassengers
                    .Where(p => p.SharedRideGroupId == group.Id && p.SlotStatus == "Active")
                    .ToListAsync(ct);

                if (remaining.Count == 1)
                {
                    var last = remaining[0];
                    last.CurrentFare = last.OriginalFare;
                    last.Savings = 0m;
                    last.SavingsPercentage = 0m;

                    var lastTrip = await _db.Trips.FindAsync(new object[] { last.TripId }, ct);
                    if (lastTrip is not null)
                    {
                        lastTrip.SharedFare = last.OriginalFare;
                        lastTrip.TotalFare = last.OriginalFare.ToString("F2");
                    }
                    await _db.SaveChangesAsync(ct);
                    await RecalculateStopSequenceAsync(group.Id, null, null, ct);
                }
                else if (remaining.Count > 1)
                {
                    await UpdateGroupFaresAsync(group.Id, ct);
                    await RecalculateStopSequenceAsync(group.Id, null, null, ct);
                }
                else
                {
                    group.GroupStatus = "Cancelled";
                    group.CompletedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(ct);
                    return new CancelSharedResult
                    {
                        Success = true,
                        GroupDissolved = true,
                        GroupId = group.Id,
                        GroupKey = group.GroupKey
                    };
                }

                _log.LogInformation(
                    "CancelShared: trip {TripId} left group {GroupKey}; {Remain} remain.",
                    tripId, group.GroupKey, remaining.Count);

                return new CancelSharedResult
                {
                    Success = true,
                    PassengerRemoved = true,
                    GroupId = group.Id,
                    GroupKey = group.GroupKey
                };
            }
            catch (Exception ex)
            {
                if (tx is not null)
                {
                    try { await tx.RollbackAsync(ct); } catch { /* ignore */ }
                }
                _log.LogError(ex, "CancelSharedPassengerAsync failed for trip {TripId}", tripId);
                return new CancelSharedResult { Success = false, ErrorReason = ex.Message };
            }
            finally
            {
                if (tx is not null)
                    await tx.DisposeAsync();
            }
        }

        // ── GetNavigationPlanAsync ────────────────────────────────────────────

        /// <inheritdoc/>
        public async Task<SharedRideNavigationPlan?> GetNavigationPlanAsync(
            int tripId,
            CancellationToken ct = default)
        {
            var trip = await _db.Trips.FindAsync(new object[] { tripId }, ct);
            if (trip is null || string.IsNullOrEmpty(trip.SharedRideGroupId))
                return null;

            var group = await _db.SharedRideGroups
                .FirstOrDefaultAsync(g => g.GroupKey == trip.SharedRideGroupId, ct);
            if (group is null) return null;

            List<SharedRideStop> stops;
            if (!string.IsNullOrEmpty(group.StopSequenceJson))
            {
                try
                {
                    stops = System.Text.Json.JsonSerializer.Deserialize<List<SharedRideStop>>(group.StopSequenceJson)
                            ?? new List<SharedRideStop>();
                }
                catch
                {
                    stops = new List<SharedRideStop>();
                }
            }
            else
            {
                // Generate and save initial stop sequence
                await RecalculateStopSequenceAsync(group.Id, null, null, ct);
                // Reload group to get updated json
                await _db.Entry(group).ReloadAsync(ct);
                try
                {
                    stops = System.Text.Json.JsonSerializer.Deserialize<List<SharedRideStop>>(group.StopSequenceJson ?? "[]")
                            ?? new List<SharedRideStop>();
                }
                catch
                {
                    stops = new List<SharedRideStop>();
                }
            }

            double totalKm = 0;
            for (int i = 0; i < stops.Count - 1; i++)
            {
                totalKm += SharedRideGeoHelper.HaversineKm(
                    stops[i].Lat, stops[i].Lng,
                    stops[i + 1].Lat, stops[i + 1].Lng);
            }

            double speed = Math.Max(10, _opts.AverageSpeedKmh);
            double etaMin = totalKm / speed * 60.0;

            return new SharedRideNavigationPlan
            {
                GroupKey = group.GroupKey,
                PassengerCount = _db.SharedRidePassengers.Count(p => p.SharedRideGroupId == group.Id && p.SlotStatus == "Active"),
                IsLocked = group.GroupStatus == "Locked" || trip.RideLocked == true,
                Stops = stops,
                EstimatedTotalKm = Math.Round(totalKm, 2),
                EstimatedEtaMinutes = Math.Round(etaMin, 1)
            };
        }

        /// <inheritdoc/>
        public async Task RecalculateStopSequenceAsync(int groupId, double? driverLat = null, double? driverLng = null, CancellationToken ct = default)
        {
            var group = await _db.SharedRideGroups
                .Include(g => g.Passengers)
                .FirstOrDefaultAsync(g => g.Id == groupId, ct);

            if (group == null) return;

            // Load all active passenger slots in the group
            var slots = group.Passengers
                .Where(p => p.SlotStatus == "Active")
                .ToList();

            if (slots.Count == 0)
            {
                group.StopSequenceJson = null;
                group.CurrentStopIndex = 0;
                await _db.SaveChangesAsync(ct);
                return;
            }

            // Get driver position
            double lat = driverLat ?? 0;
            double lng = driverLng ?? 0;

            if (lat == 0 && lng == 0)
            {
                // Fall back to driver's current position from first active trip, or the first pickup
                var firstTrip = await _db.Trips.FindAsync(new object[] { slots[0].TripId }, ct);
                if (firstTrip != null)
                {
                    lat = firstTrip.DriverCurrentLat != 0 ? firstTrip.DriverCurrentLat : firstTrip.PickupLat;
                    lng = firstTrip.DriverCurrentLng != 0 ? firstTrip.DriverCurrentLng : firstTrip.PickupLng;
                }
            }

            // Construct list of all outstanding stops
            var stops = new List<SharedRideStop>();
            int anonIndex = 1;

            foreach (var slot in slots)
            {
                var trip = await _db.Trips.FindAsync(new object[] { slot.TripId }, ct);
                if (trip == null || trip.Status == "Cancelled" || trip.Status == "Completed")
                {
                    continue;
                }

                // If passenger hasn't boarded yet (Status is Pending, Confirmed, or Arrived), Pickup is outstanding
                // Once OTP is verified and trip status becomes "Started", pickup is completed and should be excluded
                if (trip.Status == "Pending" || trip.Status == "Confirmed" || trip.Status == "Arrived")
                {
                    stops.Add(new SharedRideStop
                    {
                        StopType = "Pickup",
                        AnonymousIndex = anonIndex,
                        TripId = slot.TripId,
                        Lat = slot.PickupLat,
                        Lng = slot.PickupLng,
                        Label = $"Pick up Passenger {(char)('A' + anonIndex - 1)}"
                    });
                }

                // Drop is outstanding if trip hasn't completed yet
                if (trip.Status != "Completed")
                {
                    stops.Add(new SharedRideStop
                    {
                        StopType = "Drop",
                        AnonymousIndex = anonIndex,
                        TripId = slot.TripId,
                        Lat = slot.DropLat,
                        Lng = slot.DropLng,
                        Label = $"Drop off Passenger {(char)('A' + anonIndex - 1)}"
                    });
                }

                anonIndex++;
            }

            // Optimize sequence
            var optimized = SharedRideGeoHelper.OptimizeStopSequence(lat, lng, stops);

            // ── [DIAG-1] Stop count before saving ────────────────────────────
            _log.LogInformation(
                "[DIAG-1] RecalculateStopSequence groupId={GroupId} rawStops={RawCount} optimizedStops={OptCount} coords={Coords}",
                groupId,
                stops.Count,
                optimized.Count,
                string.Join("|", optimized.Select(s => $"{s.StopType}({s.Lat:F4},{s.Lng:F4})")));

            // Serialize
            group.StopSequenceJson = System.Text.Json.JsonSerializer.Serialize(optimized);
            group.CurrentStopIndex = 0;

            await _db.SaveChangesAsync(ct);
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static EnrollResult Fail(string reason) =>
            new() { Success = false, ErrorReason = reason };
    }
}
