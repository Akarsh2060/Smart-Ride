using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SmartRide.Hubs;

namespace SmartRide.Services
{
    /// <summary>
    /// Thin SignalR publisher for Dynamic Shared Ride events.
    /// Reuses the existing <see cref="TripHub"/> — never creates a second hub.
    /// </summary>
    public interface ISharedRideRealtimeService
    {
        Task PublishSharedRideMatchedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishPassengerJoinedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishPassengerCancelledAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishRideLockedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishRouteUpdatedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishFareUpdatedAsync(object payload, int passengerUserId, CancellationToken ct = default);
        Task PublishSavingsUpdatedAsync(object payload, int passengerUserId, CancellationToken ct = default);
        Task PublishPassengerCountUpdatedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishDriverNavigationUpdatedAsync(object payload, int driverId, CancellationToken ct = default);
        Task PublishRideCompletedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default);
        Task PublishPassengerLocationUpdatedAsync(object payload, IEnumerable<int> recipientUserIds, int? driverId, CancellationToken ct = default);
        
        // Reservation extensions
        Task PublishReservationCreatedAsync(object payload, int driverId, CancellationToken ct = default);
        Task PublishReservationCountdownAsync(object payload, int passengerUserId, CancellationToken ct = default);
        Task PublishReservationConfirmedAsync(object payload, IEnumerable<int> passengerUserIds, int driverId, CancellationToken ct = default);
        Task PublishReservationExpiredAsync(object payload, int passengerUserId, int driverId, CancellationToken ct = default);
        Task PublishReservationCancelledAsync(object payload, int passengerUserId, int driverId, CancellationToken ct = default);
        Task PublishPassengerReservedAsync(object payload, IEnumerable<int> passengerUserIds, int driverId, CancellationToken ct = default);
        Task PublishDriverReservationAcceptedAsync(object payload, int passengerUserId, CancellationToken ct = default);
        Task PublishDriverReservationRejectedAsync(object payload, int passengerUserId, CancellationToken ct = default);
        // Mid-ride shared stop events
        Task PublishSharedRideStopAddedAsync(object payload, IEnumerable<int> existingPassengerUserIds, int driverId, CancellationToken ct = default);
        Task PublishSharedRideMidRideMatchAsync(object payload, int driverId, CancellationToken ct = default);
    }

    public sealed class SharedRideRealtimeService : ISharedRideRealtimeService
    {
        private readonly IHubContext<TripHub> _hub;
        private readonly ILogger<SharedRideRealtimeService> _log;

        public SharedRideRealtimeService(
            IHubContext<TripHub> hub,
            ILogger<SharedRideRealtimeService> log)
        {
            _hub = hub;
            _log = log;
        }

        public Task PublishSharedRideMatchedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("SharedRideMatched", payload, passengerUserIds, driverId, ct);

        public Task PublishPassengerJoinedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("PassengerJoined", payload, passengerUserIds, driverId, ct);

        public Task PublishPassengerCancelledAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("PassengerCancelled", payload, passengerUserIds, driverId, ct);

        public Task PublishRideLockedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("RideLocked", payload, passengerUserIds, driverId, ct);

        public Task PublishRouteUpdatedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("RouteUpdated", payload, passengerUserIds, driverId, ct);

        public Task PublishFareUpdatedAsync(object payload, int passengerUserId, CancellationToken ct = default)
            => _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("FareUpdated", payload, ct);

        public Task PublishSavingsUpdatedAsync(object payload, int passengerUserId, CancellationToken ct = default)
            => _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("SavingsUpdated", payload, ct);

        public Task PublishPassengerCountUpdatedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("PassengerCountUpdated", payload, passengerUserIds, driverId, ct);

        public Task PublishDriverNavigationUpdatedAsync(object payload, int driverId, CancellationToken ct = default)
            => _hub.Clients.Group($"Driver_{driverId}").SendAsync("DriverNavigationUpdated", payload, ct);

        public Task PublishRideCompletedAsync(object payload, IEnumerable<int> passengerUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("RideCompleted", payload, passengerUserIds, driverId, ct);

        public Task PublishPassengerLocationUpdatedAsync(object payload, IEnumerable<int> recipientUserIds, int? driverId, CancellationToken ct = default)
            => BroadcastAsync("PassengerLocationUpdated", payload, recipientUserIds, driverId, ct);

        public Task PublishReservationCreatedAsync(object payload, int driverId, CancellationToken ct = default)
            => _hub.Clients.Group($"Driver_{driverId}").SendAsync("ReservationCreated", payload, ct);

        public Task PublishReservationCountdownAsync(object payload, int passengerUserId, CancellationToken ct = default)
            => _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("ReservationCountdown", payload, ct);

        public async Task PublishReservationConfirmedAsync(object payload, IEnumerable<int> passengerUserIds, int driverId, CancellationToken ct = default)
        {
            foreach (var uid in passengerUserIds.Distinct())
            {
                await _hub.Clients.Group($"Passenger_{uid}").SendAsync("ReservationConfirmed", payload, ct);
            }
            await _hub.Clients.Group($"Driver_{driverId}").SendAsync("ReservationConfirmed", payload, ct);
        }

        public async Task PublishReservationExpiredAsync(object payload, int passengerUserId, int driverId, CancellationToken ct = default)
        {
            await _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("ReservationExpired", payload, ct);
            await _hub.Clients.Group($"Driver_{driverId}").SendAsync("ReservationExpired", payload, ct);
        }

        public async Task PublishReservationCancelledAsync(object payload, int passengerUserId, int driverId, CancellationToken ct = default)
        {
            await _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("ReservationCancelled", payload, ct);
            await _hub.Clients.Group($"Driver_{driverId}").SendAsync("ReservationCancelled", payload, ct);
        }

        public Task PublishPassengerReservedAsync(object payload, IEnumerable<int> passengerUserIds, int driverId, CancellationToken ct = default)
            => BroadcastAsync("PassengerReserved", payload, passengerUserIds, driverId, ct);

        public Task PublishDriverReservationAcceptedAsync(object payload, int passengerUserId, CancellationToken ct = default)
            => _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("DriverReservationAccepted", payload, ct);

        public Task PublishDriverReservationRejectedAsync(object payload, int passengerUserId, CancellationToken ct = default)
            => _hub.Clients.Group($"Passenger_{passengerUserId}").SendAsync("DriverReservationRejected", payload, ct);

        public async Task PublishSharedRideStopAddedAsync(object payload, IEnumerable<int> existingPassengerUserIds, int driverId, CancellationToken ct = default)
        {
            foreach (var uid in existingPassengerUserIds.Distinct())
                await _hub.Clients.Group($"Passenger_{uid}").SendAsync("SharedRideStopAdded", payload, ct);
        }

        public Task PublishSharedRideMidRideMatchAsync(object payload, int driverId, CancellationToken ct = default)
            => _hub.Clients.Group($"Driver_{driverId}").SendAsync("SharedRideMidRideMatch", payload, ct);

        private async Task BroadcastAsync(
            string eventName,
            object payload,
            IEnumerable<int> passengerUserIds,
            int? driverId,
            CancellationToken ct)
        {
            try
            {
                foreach (int uid in passengerUserIds.Distinct())
                {
                    await _hub.Clients.Group($"Passenger_{uid}")
                        .SendAsync(eventName, payload, ct);
                }

                if (driverId is int did && did > 0)
                {
                    await _hub.Clients.Group($"Driver_{did}")
                        .SendAsync(eventName, payload, ct);
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "SharedRide realtime publish failed for {Event}", eventName);
            }
        }
    }
}
