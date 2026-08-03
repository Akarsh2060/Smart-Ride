using System.Collections.Concurrent;

namespace SmartRide.Services
{
    /// <summary>
    /// In-memory last-known GPS for online drivers (booking-map markers).
    /// Cleared when driver goes offline.
    /// </summary>
    public class DriverPresenceService
    {
        private readonly ConcurrentDictionary<int, PresencePoint> _points = new();

        public void Upsert(int driverId, double lat, double lng)
        {
            if (lat == 0 && lng == 0) return;
            _points[driverId] = new PresencePoint(lat, lng, DateTime.UtcNow);
        }

        public void Remove(int driverId) => _points.TryRemove(driverId, out _);

        public bool TryGet(int driverId, out double lat, out double lng)
        {
            if (_points.TryGetValue(driverId, out var p) &&
                (DateTime.UtcNow - p.At) < TimeSpan.FromMinutes(5))
            {
                lat = p.Lat;
                lng = p.Lng;
                return true;
            }
            lat = 0; lng = 0;
            return false;
        }

        public IEnumerable<(int DriverId, double Lat, double Lng)> GetAllFresh()
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-5);
            foreach (var kv in _points)
            {
                if (kv.Value.At >= cutoff)
                    yield return (kv.Key, kv.Value.Lat, kv.Value.Lng);
            }
        }

        private sealed record PresencePoint(double Lat, double Lng, DateTime At);
    }
}
