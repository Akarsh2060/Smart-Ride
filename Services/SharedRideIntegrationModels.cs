using SmartRide.Models;

namespace SmartRide.Services
{
    /// <summary>
    /// Anonymous stop on a shared-ride navigation plan.
    /// Never includes PII (name, phone, email, chat).
    /// </summary>
    public sealed class SharedRideStop
    {
        /// <summary>"Pickup" or "Drop".</summary>
        public string StopType { get; init; } = "Pickup";

        /// <summary>1-based anonymous index (Passenger A = 1, B = 2, …).</summary>
        public int AnonymousIndex { get; init; }

        public int TripId { get; init; }
        public double Lat { get; init; }
        public double Lng { get; init; }
        public int Order { get; init; }
        public string Label { get; init; } = "";
    }

    /// <summary>
    /// Ordered multi-stop plan for driver navigation and passenger maps.
    /// Sequence: Pickup A → Pickup B → Drop A → Drop B (enrollment order).
    /// </summary>
    public sealed class SharedRideNavigationPlan
    {
        public string GroupKey { get; init; } = "";
        public int PassengerCount { get; init; }
        public bool IsLocked { get; init; }
        public IReadOnlyList<SharedRideStop> Stops { get; init; } = Array.Empty<SharedRideStop>();
        public double EstimatedTotalKm { get; init; }
        public double EstimatedEtaMinutes { get; init; }
    }

    /// <summary>Result of cancelling a passenger from a shared group.</summary>
    public sealed class CancelSharedResult
    {
        public bool   Success      { get; init; }
        public string? ErrorReason { get; init; }

        /// <summary>True when the whole group was dissolved (Passenger A cancelled).</summary>
        public bool GroupDissolved { get; init; }

        /// <summary>True when only the cancelling passenger left and others remain.</summary>
        public bool PassengerRemoved { get; init; }

        public int? GroupId { get; init; }
        public string? GroupKey { get; init; }
    }
}
