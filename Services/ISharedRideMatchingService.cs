using SmartRide.Models;

namespace SmartRide.Services
{
    // ── Result types returned by the matching service ─────────────────────────

    /// <summary>
    /// Detailed breakdown of a single candidate trip's compatibility score.
    /// Returned by FindMatchesAsync for inspection and testing.
    /// </summary>
    public sealed class MatchCandidate
    {
        /// <summary>Trip_ID of the candidate passenger's trip.</summary>
        public int CandidateTripId { get; init; }

        /// <summary>User_ID of the candidate passenger.</summary>
        public int CandidateUserId { get; init; }

        /// <summary>Composite score in [0, 100].</summary>
        public double Score { get; init; }

        // ── Per-component scores (each 0–100 before weighting) ────────────────

        public double RouteOverlapScore { get; init; }
        public double DetourScore       { get; init; }
        public double EtaScore          { get; init; }
        public double SharedDistScore   { get; init; }
        public double SavingsScore      { get; init; }

        // ── Raw geometry values ───────────────────────────────────────────────

        /// <summary>Route overlap as a percentage [0–100].</summary>
        public double RouteOverlapPercent { get; init; }

        /// <summary>Detour kilometres the driver would incur.</summary>
        public double DetourKm { get; init; }

        /// <summary>ETA in minutes to candidate pickup from driver's current position.</summary>
        public double EtaMinutes { get; init; }

        /// <summary>Shared-travel distance in km for the candidate.</summary>
        public double SharedDistanceKm { get; init; }

        /// <summary>Projected fare saving for the candidate passenger (₹).</summary>
        public decimal ProjectedSavings { get; init; }

        /// <summary>Candidate's solo fare before sharing discount.</summary>
        public decimal SoloFare { get; init; }

        /// <summary>Candidate's estimated shared fare after joining.</summary>
        public decimal SharedFare { get; init; }
    }

    /// <summary>
    /// Result of an attempt to enroll a candidate trip into an active group.
    /// </summary>
    public sealed class EnrollResult
    {
        public bool   Success      { get; init; }
        public string? ErrorReason { get; init; }

        /// <summary>Updated SharedRideGroup after enrollment (null on failure).</summary>
        public SharedRideGroup? Group { get; init; }
    }

    /// <summary>
    /// Result of locking a SharedRideGroup after driver acceptance.
    /// </summary>
    public sealed class LockResult
    {
        public bool   Success      { get; init; }
        public string? ErrorReason { get; init; }
    }

    /// <summary>
    /// One passenger whose fare changed during a group fare recalculation.
    /// </summary>
    public sealed class FareChange
    {
        public int     TripId  { get; init; }
        public int     UserId  { get; init; }
        public decimal OldFare { get; init; }
        public decimal NewFare { get; init; }
    }

    /// <summary>
    /// Result of recalculating fares for all active slots in a shared group.
    /// </summary>
    public sealed class FareUpdateResult
    {
        public bool   Success      { get; init; }
        public string? ErrorReason { get; init; }

        /// <summary>True when at least one passenger's CurrentFare changed.</summary>
        public bool FaresChanged { get; init; }

        /// <summary>Per-passenger fare deltas (empty when nothing changed).</summary>
        public IReadOnlyList<FareChange> Changes { get; init; }
            = Array.Empty<FareChange>();
    }

    // ── Service interface ─────────────────────────────────────────────────────

    /// <summary>
    /// Core matching service for the Dynamic Shared Ride feature.
    ///
    /// Responsibilities
    /// ────────────────
    /// 1. <see cref="FindMatchesAsync"/> — given an active anchor trip (Confirmed
    ///    or Started) running under a driver, find all pending Shared trips that
    ///    are geometrically and operationally compatible.  Returns candidates
    ///    ranked by composite weighted score.
    ///
    /// 2. <see cref="EnrollPassengerAsync"/> — atomically enroll a candidate trip
    ///    into the group: create/update <see cref="SharedRideGroup"/>,
    ///    <see cref="SharedRidePassenger"/> rows, recalculate all fares, and
    ///    update TripModel fields.  Idempotent — safe to retry.
    ///
    /// 3. <see cref="LockGroupAsync"/> — transition a group to "Locked" when a
    ///    driver accepts, preventing further enrollment.  Sets RideLocked = true
    ///    on all member Trip rows.
    ///
    /// 4. <see cref="GetOrCreateGroupAsync"/> — idempotent group bootstrap for
    ///    the anchor trip.
    ///
    /// 5. <see cref="IsEligibleForMatchingAsync"/> — quick guard used by the
    ///    matching worker: checks seats, status, RideLocked, and window.
    ///
    /// 6. <see cref="UpdateGroupFaresAsync"/> — recalculates fares for a group
    ///    after sharing changes; used by the fare-update worker.
    ///
    /// Invariants
    /// ──────────
    /// • Passenger A's trip starts immediately when the driver accepts.
    ///   Background matching runs concurrently — it never delays Passenger A.
    /// • A group is locked the instant DriverController.AcceptRide completes.
    ///   No new passengers can join a locked group.
    /// • All geometry is pure Haversine; no external HTTP calls.
    /// </summary>
    public interface ISharedRideMatchingService
    {
        /// <summary>
        /// Find all pending Shared trips that are compatible with <paramref name="anchorTripId"/>.
        /// Returns an empty list — never throws — when no matches exist.
        /// Results are sorted by Score descending.
        /// </summary>
        Task<IReadOnlyList<MatchCandidate>> FindMatchesAsync(
            int anchorTripId,
            CancellationToken ct = default);

        /// <summary>
        /// Atomically enrolls <paramref name="candidateTripId"/> into the group
        /// that owns <paramref name="anchorTripId"/>.
        /// Creates the group if it does not yet exist.
        /// Recalculates fares for all group members.
        /// Returns <see cref="EnrollResult.Success"/> = false with a reason if
        /// the enrollment cannot proceed (group locked, seats full, already enrolled, etc.).
        /// </summary>
        Task<EnrollResult> EnrollPassengerAsync(
            int anchorTripId,
            int candidateTripId,
            CancellationToken ct = default);

        /// <summary>
        /// Locks the group associated with <paramref name="anchorTripId"/>.
        /// Sets GroupStatus = "Locked", LockedAt = UtcNow, and RideLocked = true
        /// on every member Trip row.
        /// Idempotent: calling on an already-locked group returns Success = true.
        /// </summary>
        Task<LockResult> LockGroupAsync(
            int anchorTripId,
            int driverId,
            CancellationToken ct = default);

        /// <summary>
        /// Returns the existing <see cref="SharedRideGroup"/> for the anchor trip,
        /// or creates a new Open group seeded with that trip.
        /// </summary>
        Task<SharedRideGroup> GetOrCreateGroupAsync(
            int anchorTripId,
            CancellationToken ct = default);

        /// <summary>
        /// Returns true when the given trip is still eligible for background
        /// matching (Shared, Confirmed/Started, not locked, within match window,
        /// has available seats).
        /// </summary>
        Task<bool> IsEligibleForMatchingAsync(
            int tripId,
            CancellationToken ct = default);

        /// <summary>
        /// Recalculates CurrentFare / Savings for every Active slot in the group
        /// identified by <paramref name="groupId"/> (SharedRideGroup.Id).
        /// Idempotent and concurrency-safe.  Used by <c>FareUpdateWorker</c>
        /// when sharing membership changes.
        /// </summary>
        Task<FareUpdateResult> UpdateGroupFaresAsync(
            int groupId,
            CancellationToken ct = default);

        /// <summary>
        /// Cancels <paramref name="tripId"/> owned by <paramref name="userId"/> inside
        /// a shared group.  Passenger B leave restores remaining fares; Passenger A
        /// leave dissolves the whole group.  Idempotent.
        /// </summary>
        Task<CancelSharedResult> CancelSharedPassengerAsync(
            int tripId,
            int userId,
            CancellationToken ct = default);

        /// <summary>
        /// Builds the ordered multi-stop navigation plan for a shared group
        /// (Pickup A → Pickup B → Drop A → Drop B).  Anonymous — no PII.
        /// </summary>
        Task<SharedRideNavigationPlan?> GetNavigationPlanAsync(
            int tripId,
            CancellationToken ct = default);

        /// <summary>
        /// Recalculates and updates the group's StopSequenceJson and CurrentStopIndex.
        /// </summary>
        Task RecalculateStopSequenceAsync(
            int groupId,
            double? driverLat = null,
            double? driverLng = null,
            CancellationToken ct = default);
    }
}
