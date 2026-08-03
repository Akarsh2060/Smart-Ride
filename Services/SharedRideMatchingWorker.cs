using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartRide.Models;

namespace SmartRide.Services
{
    public sealed class SharedRideMatchingWorker : BackgroundService
    {
        private readonly IServiceProvider _services;
        private readonly SharedRideMatchingOptions _opts;
        private readonly ILogger<SharedRideMatchingWorker> _log;

        public SharedRideMatchingWorker(
            IServiceProvider services,
            IOptions<SharedRideMatchingOptions> opts,
            ILogger<SharedRideMatchingWorker> log)
        {
            _services = services;
            _opts = opts.Value;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _log.LogInformation(
                "SharedRideMatchingWorker started. Scan interval={Interval}s",
                _opts.BackgroundScanIntervalSeconds);

            await Task.Delay(1000, stoppingToken);

            int consecutiveErrors = 0;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunSingleScanAsync(stoppingToken);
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
                        "SharedRideMatchingWorker error (consecutive={Count}). Will retry.",
                        consecutiveErrors);

                    int backoffSeconds = Math.Min(60, (int)Math.Pow(2, consecutiveErrors));
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(_opts.BackgroundScanIntervalSeconds),
                    stoppingToken);
            }

            _log.LogInformation("SharedRideMatchingWorker stopped.");
        }

        public Task ProcessOnceAsync(CancellationToken ct = default) => RunSingleScanAsync(ct);

        private async Task RunSingleScanAsync(CancellationToken ct)
        {
            using var scope = _services.CreateScope();
            var db               = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var matching         = scope.ServiceProvider.GetRequiredService<ISharedRideMatchingService>();
            var reservationSvc   = scope.ServiceProvider.GetRequiredService<ISharedRideReservationService>();
            var aiFareSvc        = scope.ServiceProvider.GetRequiredService<AIFareService>();

            var cutoff = DateTime.UtcNow.AddMinutes(-_opts.TripMatchWindowMinutes);

            var anchorTrips = await db.Trips
                .Where(t => t.RideMode == "Shared"
                          && (t.Status == "Confirmed" || t.Status == "Started")
                          && t.Driver_ID.HasValue
                          && t.RideLocked != true
                          && t.BookingDate >= cutoff.ToLocalTime())
                .Select(t => t.Trip_ID)
                .ToListAsync(ct);

            if (anchorTrips.Count == 0)
                return;

            _log.LogDebug("SharedRideMatchingWorker: scanning {Count} anchor trips.", anchorTrips.Count);

            int enrolledCount = 0;

            foreach (var anchorId in anchorTrips)
            {
                if (ct.IsCancellationRequested) break;

                bool eligible = await matching.IsEligibleForMatchingAsync(anchorId, ct);
                if (!eligible) continue;

                // Step 1: geometry+constraint filtering (25-gate ScoreCandidate)
                var candidates = await matching.FindMatchesAsync(anchorId, ct);
                if (candidates.Count == 0) continue;

                // Step 2: AI re-ranking of the geometry-filtered candidates
                // Build the anchor context for AI scoring
                var anchor = await db.Trips.FindAsync(new object[] { anchorId }, ct);
                var anchorDriver = anchor?.Driver_ID.HasValue == true
                    ? await db.Drivers.FindAsync(new object[] { anchor.Driver_ID!.Value }, ct)
                    : null;

                var cabData = anchor != null
                    ? await db.CabTypes.FirstOrDefaultAsync(c => c.Name == anchor.CabType, ct)
                    : null;

                MatchCandidate best;

                if (anchor != null && candidates.Count > 1)
                {
                    // Build SharedCabCandidate list from geometry-filtered results
                    var aiCandidates = new List<SharedCabCandidate>();
                    foreach (var mc in candidates)
                    {
                        var candTrip = await db.Trips.FindAsync(new object[] { mc.CandidateTripId }, ct);
                        if (candTrip == null) continue;

                        aiCandidates.Add(new SharedCabCandidate
                        {
                            DriverId               = anchor.Driver_ID!.Value.ToString(),
                            DriverName             = anchorDriver?.Name ?? "Driver",
                            AverageRating          = anchorDriver?.AverageRating ?? 4.0,
                            AvailableSeats         = (cabData?.Capacity ?? 4) - Math.Max(1, anchor.Seats),
                            HasExistingPassenger   = true,
                            DriverLat              = anchor.DriverCurrentLat != 0 ? anchor.DriverCurrentLat : anchor.PickupLat,
                            DriverLng              = anchor.DriverCurrentLng != 0 ? anchor.DriverCurrentLng : anchor.PickupLng,
                            ExistingPickupLat      = anchor.PickupLat,
                            ExistingPickupLng      = anchor.PickupLng,
                            ExistingDropLat        = anchor.DropLat,
                            ExistingDropLng        = anchor.DropLng,
                            ExistingPickupAddress  = anchor.PickupLocation ?? "",
                            ExistingDropAddress    = anchor.Destination ?? ""
                        });
                    }

                    if (aiCandidates.Count > 0)
                    {
                        // Pick the best-geometry candidate's trip as the "passenger"
                        var topCand = await db.Trips.FindAsync(
                            new object[] { candidates[0].CandidateTripId }, ct);

                        try
                        {
                            var aiResult = await aiFareSvc.GetSharedCabRankingAsync(
                                aiCandidates,
                                topCand?.PickupLat ?? anchor.PickupLat,
                                topCand?.PickupLng ?? anchor.PickupLng,
                                topCand?.DropLat   ?? anchor.DropLat,
                                topCand?.DropLng   ?? anchor.DropLng,
                                topCand?.PickupLocation ?? "",
                                topCand?.Destination    ?? "",
                                seatsRequired: Math.Max(1, topCand?.Seats ?? 1),
                                cabTypeName: anchor.CabType ?? "Mini",
                                farePerKm:   cabData?.PerKmFare ?? 0m);

                            // Re-sort candidates by AI compatibility score (highest first)
                            if (aiResult.RankedDrivers.Count > 0)
                            {
                                // The AI ranks by driver but our candidates are passengers —
                                // use AI score as a tiebreaker on top of geometry score
                                var aiScore = aiResult.RankedDrivers
                                    .FirstOrDefault()?.CompatibilityScore ?? 0;

                                _log.LogDebug(
                                    "AI re-ranking for anchor {AnchorId}: top AI score={Score:F1}",
                                    anchorId, aiScore);

                                // If AI score is below threshold, skip this tick
                                if (aiScore < 40)
                                {
                                    _log.LogDebug(
                                        "AI score {Score:F1} below threshold — skipping anchor {AnchorId}",
                                        aiScore, anchorId);
                                    continue;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            // AI failure is non-fatal — fall through to geometry-best
                            _log.LogWarning(ex,
                                "AI re-ranking failed for anchor {AnchorId}. Using geometry score.",
                                anchorId);
                        }
                    }

                    best = candidates[0]; // geometry sort is already descending
                }
                else
                {
                    best = candidates[0];
                }

                // Check for existing active reservation
                var activeRes = await reservationSvc.GetActiveReservationForTripAsync(best.CandidateTripId, ct);
                if (activeRes != null) continue;

                var res = await reservationSvc.CreateReservationAsync(anchorId, best, ct);
                if (res != null)
                {
                    enrolledCount++;
                    _log.LogInformation(
                        "Created reservation ID={ResId} for candidate trip {CandId} into anchor {AnchorId}. Score={Score:F1}",
                        res.Id, best.CandidateTripId, anchorId, best.Score);
                }
                else
                {
                    _log.LogDebug(
                        "Failed to create reservation for candidate {CandId} into anchor {AnchorId}",
                        best.CandidateTripId, anchorId);
                }
            }

            if (enrolledCount > 0)
                _log.LogInformation("SharedRideMatchingWorker: created {Count} reservations.", enrolledCount);
        }
    }
}
