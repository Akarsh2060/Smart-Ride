namespace SmartRide.Services
{
    /// <summary>
    /// Pure-math geometry helpers for the shared-ride matching engine.
    ///
    /// All methods are static and dependency-free so they can be called from
    /// both the service and the unit-test project without any DI setup.
    ///
    /// Coordinate convention throughout: (Lat, Lng) in decimal degrees WGS-84.
    /// </summary>
    public static class SharedRideGeoHelper
    {
        private const double EarthRadiusKm = 6371.0;

        // ── Distance ─────────────────────────────────────────────────────────

        /// <summary>
        /// Haversine great-circle distance in kilometres.
        /// Road distance ≈ 1.3 × straight-line — use <see cref="RoadDistanceKm"/>
        /// for fare/detour calculations.
        /// </summary>
        public static double HaversineKm(
            double lat1, double lng1,
            double lat2, double lng2)
        {
            double dLat = ToRad(lat2 - lat1);
            double dLng = ToRad(lng2 - lng1);
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                     + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2))
                     * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
            return 2 * EarthRadiusKm * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        /// <summary>
        /// Estimated road distance in kilometres (Haversine × 1.3 road factor,
        /// clamped to a minimum of 0.1 km).
        /// </summary>
        public static double RoadDistanceKm(
            double lat1, double lng1,
            double lat2, double lng2)
            => Math.Max(0.1, HaversineKm(lat1, lng1, lat2, lng2) * 1.3);

        // ── Bearing ───────────────────────────────────────────────────────────

        /// <summary>
        /// Initial bearing in degrees [0, 360) from point 1 → point 2.
        /// </summary>
        public static double BearingDegrees(
            double lat1, double lng1,
            double lat2, double lng2)
        {
            double φ1 = ToRad(lat1), φ2 = ToRad(lat2);
            double Δλ = ToRad(lng2 - lng1);
            double y = Math.Sin(Δλ) * Math.Cos(φ2);
            double x = Math.Cos(φ1) * Math.Sin(φ2)
                     - Math.Sin(φ1) * Math.Cos(φ2) * Math.Cos(Δλ);
            return (ToDeg(Math.Atan2(y, x)) + 360.0) % 360.0;
        }

        /// <summary>
        /// Shortest angular difference between two bearings in degrees [0, 180].
        /// </summary>
        public static double BearingDifference(double b1, double b2)
        {
            double diff = Math.Abs(b1 - b2) % 360.0;
            return diff > 180.0 ? 360.0 - diff : diff;
        }

        // ── Route-overlap geometry ────────────────────────────────────────────

        /// <summary>
        /// Estimates the shared travel distance (km) between two point-to-point
        /// routes using segment projection.
        ///
        /// Algorithm
        /// ─────────
        /// 1. Project candidate pickup onto the anchor route segment.
        /// 2. Project candidate drop onto the anchor route segment.
        /// 3. The overlap is the chord between those two projected points,
        ///    clamped to [0, min(anchorDist, candidateDist)].
        ///
        /// This is O(1) and works without any OSRM call.
        /// </summary>
        public static double OverlapKm(
            double aPickLat, double aPickLng, double aDropLat, double aDropLng,
            double bPickLat, double bPickLng, double bDropLat, double bDropLng)
        {
            double anchorDist = HaversineKm(aPickLat, aPickLng, aDropLat, aDropLng);
            if (anchorDist < 0.01) return 0;

            // Project B-pickup onto A's route
            double tBPick = ProjectionParameter(
                aPickLat, aPickLng, aDropLat, aDropLng, bPickLat, bPickLng);

            // Project B-drop onto A's route
            double tBDrop = ProjectionParameter(
                aPickLat, aPickLng, aDropLat, aDropLng, bDropLat, bDropLng);

            // Sorted overlap interval along A
            double tStart = Math.Max(0, Math.Min(tBPick, tBDrop));
            double tEnd   = Math.Min(1, Math.Max(tBPick, tBDrop));

            if (tEnd <= tStart) return 0;

            return (tEnd - tStart) * anchorDist;
        }

        /// <summary>
        /// Route overlap as a percentage of the shorter of the two routes [0, 100].
        /// </summary>
        public static double OverlapPercent(
            double aPickLat, double aPickLng, double aDropLat, double aDropLng,
            double bPickLat, double bPickLng, double bDropLat, double bDropLng)
        {
            double overlapKm = OverlapKm(
                aPickLat, aPickLng, aDropLat, aDropLng,
                bPickLat, bPickLng, bDropLat, bDropLng);

            double aLen = HaversineKm(aPickLat, aPickLng, aDropLat, aDropLng);
            double bLen = HaversineKm(bPickLat, bPickLng, bDropLat, bDropLng);
            double minLen = Math.Min(aLen, bLen);

            return minLen < 0.01 ? 0 : Math.Min(100.0, (overlapKm / minLen) * 100.0);
        }

        // ── Detour ────────────────────────────────────────────────────────────

        /// <summary>
        /// Calculates the detour in kilometres the driver must take to add a
        /// candidate pickup and drop into the existing route.
        ///
        /// Simplified route model:
        ///   Original: driverPos → anchorDrop
        ///   With detour: driverPos → candidatePick → anchorDrop (→ candidateDrop
        ///   handled by overlapping segment cost, not counted here)
        ///
        /// detourKm = dist(driverPos, candidatePick)
        ///          + dist(candidatePick, anchorDrop)
        ///          - dist(driverPos, anchorDrop)
        /// </summary>
        public static double DetourKm(
            double driverLat, double driverLng,
            double anchorDropLat, double anchorDropLng,
            double candidatePickLat, double candidatePickLng)
        {
            double original = HaversineKm(driverLat, driverLng, anchorDropLat, anchorDropLng);
            double withDetour = HaversineKm(driverLat, driverLng, candidatePickLat, candidatePickLng)
                              + HaversineKm(candidatePickLat, candidatePickLng, anchorDropLat, anchorDropLng);
            return Math.Max(0, withDetour - original);
        }

        // ── Ahead-of-driver check ─────────────────────────────────────────────

        /// <summary>
        /// Returns true when the candidate pickup is "ahead" of the driver
        /// (i.e. the driver has not yet passed it) using bearing alignment.
        ///
        /// A pickup is "ahead" when:
        ///   |bearing(driver→anchorDrop) - bearing(driver→candidatePick)| ≤ thresholdDeg
        /// AND the driver is not already within passedThresholdKm of the pickup.
        /// </summary>
        public static bool IsPickupAheadOfDriver(
            double driverLat,    double driverLng,
            double anchorDropLat, double anchorDropLng,
            double candidatePickLat, double candidatePickLng,
            double bearingThresholdDeg = 90.0,
            double passedThresholdKm  = 0.5)
        {
            // If driver is already very close to or past the pickup → not ahead
            double distToPickup = HaversineKm(driverLat, driverLng, candidatePickLat, candidatePickLng);
            if (distToPickup < passedThresholdKm) return true; // within pickup radius — still valid

            double bearingToDestination = BearingDegrees(driverLat, driverLng, anchorDropLat, anchorDropLng);
            double bearingToPickup      = BearingDegrees(driverLat, driverLng, candidatePickLat, candidatePickLng);
            double diff = BearingDifference(bearingToDestination, bearingToPickup);

            return diff <= bearingThresholdDeg;
        }

        // ── Fare helpers ──────────────────────────────────────────────────────

        /// <summary>
        /// Calculates the solo fare for a single trip leg using the existing
        /// per-km + base-fare pricing model.
        /// </summary>
        public static decimal SoloFare(double distanceKm, decimal baseFare, decimal perKmFare)
            => baseFare + (decimal)distanceKm * perKmFare;

        /// <summary>
        /// Calculates the shared fare for a passenger given their private and
        /// shared distance segments.
        ///
        /// Formula (matches DynamicFareEngine):
        ///   sharedFare = (baseFare / passengerCount)
        ///              + (privateKm × perKmFare)
        ///              + (sharedKm  × perKmFare / passengerCount)
        ///
        /// When passengerCount = 1, apply a 15% discount for opting into shared mode.
        /// </summary>
        public static decimal SharedFare(
            double privateKm,
            double sharedKm,
            int passengerCount,
            decimal baseFare,
            decimal perKmFare)
        {
            if (passengerCount < 1) passengerCount = 1;

            // If no sharing yet (single passenger), apply 15% discount for shared mode
            if (passengerCount == 1)
            {
                double totalKm = privateKm + sharedKm;
                decimal fullFare = baseFare + (decimal)totalKm * perKmFare;
                return Math.Round(fullFare * 0.85m, 2); // 15% discount for shared mode
            }

            // Shared fare: split base fare and shared distance cost among passengers
            decimal fare = (baseFare / passengerCount)
                         + (decimal)privateKm * perKmFare
                         + ((decimal)sharedKm * perKmFare / passengerCount);
            return Math.Round(fare, 2);
        }

        /// <summary>
        /// Finds the shortest route sequence of stops starting from the driver's current position.
        /// Respects the chronological constraint: for any TripId, Pickup must happen before Drop.
        /// </summary>
        public static List<SharedRideStop> OptimizeStopSequence(
            double driverLat, double driverLng,
            List<SharedRideStop> stops)
        {
            if (stops == null || stops.Count <= 1) return stops ?? new List<SharedRideStop>();

            var bestSeq = new List<SharedRideStop>();
            double minDistance = double.MaxValue;

            // Generate all permutations
            var permutations = GetPermutations(stops, stops.Count);

            foreach (var perm in permutations)
            {
                if (IsValidSequence(perm))
                {
                    double dist = TotalSequenceDistance(driverLat, driverLng, perm);
                    if (dist < minDistance)
                    {
                        minDistance = dist;
                        bestSeq = perm;
                    }
                }
            }

            // Assign clean ordered index numbers
            var result = new List<SharedRideStop>();
            for (int i = 0; i < bestSeq.Count; i++)
            {
                var s = bestSeq[i];
                result.Add(new SharedRideStop
                {
                    StopType = s.StopType,
                    AnonymousIndex = s.AnonymousIndex,
                    TripId = s.TripId,
                    Lat = s.Lat,
                    Lng = s.Lng,
                    Order = i + 1,
                    Label = s.Label
                });
            }

            return result;
        }

        private static bool IsValidSequence(List<SharedRideStop> seq)
        {
            var pickupIndices = new Dictionary<int, int>();
            var dropIndices = new Dictionary<int, int>();

            for (int i = 0; i < seq.Count; i++)
            {
                var stop = seq[i];
                if (stop.StopType == "Pickup")
                {
                    pickupIndices[stop.TripId] = i;
                }
                else if (stop.StopType == "Drop")
                {
                    dropIndices[stop.TripId] = i;
                }
            }

            foreach (var kvp in dropIndices)
            {
                if (pickupIndices.TryGetValue(kvp.Key, out int pickIdx))
                {
                    if (pickIdx > kvp.Value) return false; // Pickup is after Drop!
                }
            }

            return true;
        }

        private static double TotalSequenceDistance(double startLat, double startLng, List<SharedRideStop> seq)
        {
            double dist = 0;
            double curLat = startLat;
            double curLng = startLng;

            foreach (var stop in seq)
            {
                dist += HaversineKm(curLat, curLng, stop.Lat, stop.Lng);
                curLat = stop.Lat;
                curLng = stop.Lng;
            }

            return dist;
        }

        private static List<List<T>> GetPermutations<T>(List<T> list, int length)
        {
            if (length == 1) return list.Select(t => new List<T> { t }).ToList();

            var result = new List<List<T>>();
            var subPerms = GetPermutations(list, length - 1);
            foreach (var sub in subPerms)
            {
                for (int i = 0; i <= sub.Count; i++)
                {
                    var copy = new List<T>(sub);
                    copy.Insert(i, list[length - 1]);
                    result.Add(copy);
                }
            }
            return result;
        }

        // ── Private helpers ───────────────────────────────────────────────────

        /// <summary>
        /// Scalar projection parameter t ∈ [0, 1] of point P onto segment AB.
        /// t = 0 → nearest to A; t = 1 → nearest to B.
        /// Works in lat/lng space (good enough for distances &lt; 500 km).
        /// </summary>
        public static double ProjectionParameter(
            double aLat, double aLng,
            double bLat, double bLng,
            double pLat, double pLng)
        {
            double dLat = bLat - aLat;
            double dLng = bLng - aLng;
            double lenSq = dLat * dLat + dLng * dLng;
            if (lenSq < 1e-12) return 0;
            double t = ((pLat - aLat) * dLat + (pLng - aLng) * dLng) / lenSq;
            return Math.Clamp(t, 0, 1);
        }

        private static double ToRad(double deg) => deg * Math.PI / 180.0;
        private static double ToDeg(double rad) => rad * 180.0 / Math.PI;
    }
}
