using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartRide.Models;

namespace SmartRide.Services
{
    /// <summary>
    /// Background worker that recalculates fares for active shared-ride groups
    /// when sharing membership changes.
    ///
    /// Purpose
    /// ───────
    /// When passengers join or leave a shared-ride group, all members' fares
    /// need to be recalculated based on the updated overlap distances. This
    /// worker periodically scans active groups and ensures fare consistency.
    ///
    /// Triggers for fare recalculation:
    /// • New passenger enrolled by SharedRideMatchingWorker
    /// • Passenger cancelled mid-ride
    /// • Driver route deviation affecting shared distance
    ///
    /// This worker acts as a safety net to catch any fare inconsistencies
    /// that might have been missed during enrollment/cancellation.
    ///
    /// Concurrency
    /// ───────────
    /// • UpdateGroupFaresAsync handles optimistic concurrency.
    /// • Safe to run concurrently with matching worker.
    /// </summary>
    public sealed class FareUpdateWorker : BackgroundService
    {
        private readonly IServiceProvider _services;
        private readonly SharedRideMatchingOptions _opts;
        private readonly ILogger<FareUpdateWorker> _log;

        public FareUpdateWorker(
            IServiceProvider services,
            IOptions<SharedRideMatchingOptions> opts,
            ILogger<FareUpdateWorker> log)
        {
            _services = services;
            _opts = opts.Value;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _log.LogInformation(
                "FareUpdateWorker started. Update interval={Interval}s",
                _opts.FareUpdateIntervalSeconds);

            // Small delay at startup
            await Task.Delay(2000, stoppingToken);

            int consecutiveErrors = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunFareUpdateAsync(stoppingToken);
                    consecutiveErrors = 0;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    consecutiveErrors++;
                    _log.LogError(ex,
                        "FareUpdateWorker error (consecutive={Count}). Will retry.",
                        consecutiveErrors);

                    int backoffSeconds = Math.Min(60, (int)Math.Pow(2, consecutiveErrors));
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(_opts.FareUpdateIntervalSeconds),
                    stoppingToken);
            }

            _log.LogInformation("FareUpdateWorker stopped.");
        }

        /// <summary>
        /// Scans active shared-ride groups and recalculates fares if needed.
        /// Public for unit tests.
        /// </summary>
        public Task ProcessOnceAsync(CancellationToken ct = default) => RunFareUpdateAsync(ct);

        private async Task RunFareUpdateAsync(CancellationToken ct)
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var matching = scope.ServiceProvider.GetRequiredService<ISharedRideMatchingService>();

            // Find groups that are active (Locked or Active status, not Completed/Cancelled)
            // and have more than one passenger (sharing requires 2+ passengers)
            var activeGroups = await db.SharedRideGroups
                .Where(g => (g.GroupStatus == "Locked" || g.GroupStatus == "Active" || g.GroupStatus == "Open")
                         && g.Passengers.Any(p => p.SlotStatus == "Active"))
                .Select(g => g.Id)
                .ToListAsync(ct);

            if (activeGroups.Count == 0)
                return;

            _log.LogDebug("FareUpdateWorker: checking {Count} active groups.", activeGroups.Count);

            int updatedCount = 0;

            foreach (var groupId in activeGroups)
            {
                if (ct.IsCancellationRequested)
                    break;

                // Verify group has 2+ active passengers
                var activePassengers = await db.SharedRidePassengers
                    .Where(p => p.SharedRideGroupId == groupId && p.SlotStatus == "Active")
                    .ToListAsync(ct);

                if (activePassengers.Count < 2)
                    continue; // No sharing = no fare adjustment needed

                // Check if any fare is stale (CurrentFare doesn't match expected)
                bool needsUpdate = await CheckFareStaleAsync(db, activePassengers, ct);
                if (!needsUpdate)
                    continue;

                var result = await matching.UpdateGroupFaresAsync(groupId, ct);

                if (result.Success && result.FaresChanged)
                {
                    updatedCount++;
                    _log.LogInformation(
                        "FareUpdateWorker: updated fares for group {GroupId}. Changes={ChangeCount}",
                        groupId, result.Changes.Count);
                }
                else if (!result.Success)
                {
                    _log.LogWarning(
                        "FareUpdateWorker: failed to update group {GroupId}: {Reason}",
                        groupId, result.ErrorReason);
                }
            }

            if (updatedCount > 0)
                _log.LogInformation("FareUpdateWorker: updated fares for {Count} groups.", updatedCount);
        }

        /// <summary>
        /// Checks if any passenger's fare is stale by comparing CurrentFare
        /// against a freshly calculated value.
        /// </summary>
        private async Task<bool> CheckFareStaleAsync(
            ApplicationDbContext db,
            List<SharedRidePassenger> passengers,
            CancellationToken ct)
        {
            if (passengers.Count == 0)
                return false;

            // Get cab rates from first passenger's trip
            var trip = await db.Trips.FindAsync(new object[] { passengers[0].TripId }, ct);
            if (trip == null)
                return false;

            var cab = await db.CabTypes
                .FirstOrDefaultAsync(c => c.Name == trip.CabType, ct);

            if (cab == null)
                return false;

            int n = passengers.Count;

            foreach (var p in passengers)
            {
                // Calculate expected fare
                decimal expectedFare = SharedRideGeoHelper.SharedFare(
                    (double)p.PrivateDistanceKm,
                    (double)p.SharedDistanceKm,
                    n,
                    cab.BaseFare,
                    cab.PerKmFare);

                // Allow small floating-point tolerance
                if (Math.Abs((double)(p.CurrentFare - expectedFare)) > 0.01)
                    return true;
            }

            return false;
        }
    }
}
