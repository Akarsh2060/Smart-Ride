using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartRide.Models;

namespace SmartRide.Services
{
    /// <summary>
    /// Background worker that locks shared-ride groups when the driver
    /// crosses the shared pickup boundary.
    ///
    /// Purpose
    /// ───────
    /// When a driver accepts a shared ride, the group starts in "Open" status.
    /// New passengers can be enrolled by the matching worker. Once the driver
    /// moves toward the pickup and crosses a threshold (i.e., is close enough
    /// to the pickup point), the group is locked to prevent late joiners.
    ///
    /// This worker monitors driver GPS position and locks groups proactively
    /// when the driver is within the pickup radius of any group member.
    ///
    /// Concurrency
    /// ───────────
    /// • LockGroupAsync is idempotent — safe to call multiple times.
    /// • Uses optimistic concurrency with retries.
    /// </summary>
    public sealed class RideLockWorker : BackgroundService
    {
        private readonly IServiceProvider _services;
        private readonly SharedRideMatchingOptions _opts;
        private readonly ILogger<RideLockWorker> _log;

        // Threshold in kilometres: driver is considered "at pickup" if within this radius
        private const double PickupRadiusKm = 0.2; // ~200m

        public RideLockWorker(
            IServiceProvider services,
            IOptions<SharedRideMatchingOptions> opts,
            ILogger<RideLockWorker> log)
        {
            _services = services;
            _opts = opts.Value;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _log.LogInformation(
                "RideLockWorker started. Check interval={Interval}s",
                _opts.RideLockIntervalSeconds);

            // Small delay at startup
            await Task.Delay(500, stoppingToken);

            int consecutiveErrors = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunLockCheckAsync(stoppingToken);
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
                        "RideLockWorker error (consecutive={Count}). Will retry.",
                        consecutiveErrors);

                    int backoffSeconds = Math.Min(30, (int)Math.Pow(2, consecutiveErrors));
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(_opts.RideLockIntervalSeconds),
                    stoppingToken);
            }

            _log.LogInformation("RideLockWorker stopped.");
        }

        /// <summary>
        /// Checks all open shared-ride groups and locks them if the driver
        /// has reached the pickup point of any passenger.  Public for unit tests.
        /// </summary>
        public Task ProcessOnceAsync(CancellationToken ct = default) => RunLockCheckAsync(ct);

        private async Task RunLockCheckAsync(CancellationToken ct)
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            // Find open groups that have a driver assigned
            var openGroups = await db.SharedRideGroups
                .Where(g => g.GroupStatus == "Open" && g.DriverId.HasValue)
                .Select(g => new { g.Id, g.GroupKey, g.DriverId })
                .ToListAsync(ct);

            if (openGroups.Count == 0)
                return;

            foreach (var group in openGroups)
            {
                if (ct.IsCancellationRequested)
                    break;

                // Get all passengers in the group with their pickup locations
                var passengers = await db.SharedRidePassengers
                    .Where(p => p.SharedRideGroupId == group.Id && p.SlotStatus == "Active")
                    .Select(p => new { p.TripId, p.PickupLat, p.PickupLng })
                    .ToListAsync(ct);

                if (passengers.Count == 0)
                    continue;

                // Get driver's current position from any active trip in the group
                var driverTrip = await db.Trips
                    .Where(t => t.SharedRideGroupId == group.GroupKey
                             && t.Driver_ID == group.DriverId
                             && t.Status != "Cancelled"
                             && t.Status != "Completed")
                    .OrderByDescending(t => t.BookingDate)
                    .FirstOrDefaultAsync(ct);

                if (driverTrip == null)
                    continue;

                double driverLat = driverTrip.DriverCurrentLat != 0
                    ? driverTrip.DriverCurrentLat
                    : driverTrip.PickupLat;

                double driverLng = driverTrip.DriverCurrentLng != 0
                    ? driverTrip.DriverCurrentLng
                    : driverTrip.PickupLng;

                // Check if driver is within pickup radius of any passenger
                bool driverAtPickup = false;
                foreach (var p in passengers)
                {
                    double distKm = SharedRideGeoHelper.HaversineKm(
                        driverLat, driverLng, p.PickupLat, p.PickupLng);

                    if (distKm <= PickupRadiusKm)
                    {
                        driverAtPickup = true;
                        break;
                    }
                }

                if (!driverAtPickup)
                    continue;

                // Lock the group
                var matching = scope.ServiceProvider.GetRequiredService<ISharedRideMatchingService>();

                // Find anchor trip (first active trip in group)
                var anchorTrip = await db.Trips
                    .Where(t => t.SharedRideGroupId == group.GroupKey
                             && t.Driver_ID == group.DriverId
                             && t.Status != "Cancelled")
                    .OrderBy(t => t.BookingDate)
                    .FirstOrDefaultAsync(ct);

                if (anchorTrip == null)
                    continue;

                var result = await matching.LockGroupAsync(anchorTrip.Trip_ID, group.DriverId!.Value, ct);

                if (result.Success)
                {
                    _log.LogInformation(
                        "RideLockWorker: locked group {GroupKey} (driver {DriverId} at pickup).",
                        group.GroupKey, group.DriverId);
                }
                else
                {
                    _log.LogWarning(
                        "RideLockWorker: failed to lock group {GroupKey}: {Reason}",
                        group.GroupKey, result.ErrorReason);
                }
            }
        }
    }
}
