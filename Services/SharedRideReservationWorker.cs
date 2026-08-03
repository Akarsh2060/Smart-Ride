using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SmartRide.Services
{
    /// <summary>
    /// Background worker that runs every second to check for and expire stale shared-ride reservations.
    /// </summary>
    public sealed class SharedRideReservationWorker : BackgroundService
    {
        private readonly IServiceProvider _services;
        private readonly ILogger<SharedRideReservationWorker> _log;

        public SharedRideReservationWorker(
            IServiceProvider services,
            ILogger<SharedRideReservationWorker> log)
        {
            _services = services;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _log.LogInformation("SharedRideReservationWorker started. Expiration check interval=1s");

            // Startup delay
            await Task.Delay(1000, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var reservationService = scope.ServiceProvider.GetRequiredService<ISharedRideReservationService>();
                    
                    int expiredCount = await reservationService.ExpireStaleReservationsAsync(stoppingToken);
                    if (expiredCount > 0)
                    {
                        _log.LogInformation("SharedRideReservationWorker: Expired {Count} stale reservations.", expiredCount);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Error occurred in SharedRideReservationWorker. Will retry in 1s.");
                }

                // Wait 1 second before checking again
                await Task.Delay(1000, stoppingToken);
            }

            _log.LogInformation("SharedRideReservationWorker stopped.");
        }
    }
}
