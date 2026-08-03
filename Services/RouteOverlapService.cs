namespace SmartRide.Services
{
    /// <summary>
    /// Concrete implementation of <see cref="IRouteOverlapService"/>.
    ///
    /// Algorithm — Two-Passenger Route Decomposition
    /// ─────────────────────────────────────────────
    /// Given A(pick, drop) and B(pick, drop) the driver visits four GPS points.
    /// The two meaningful orderings are:
    ///
    ///   Sequence 1 (A first):  A.pick → B.pick → [shared leg] → A.drop → B.drop
    ///   Sequence 2 (B first):  B.pick → A.pick → [shared leg] → B.drop → A.drop
    ///
    /// For each sequence we model the route as three phases:
    ///   Phase 1 (solo leg to second pickup)   — only first passenger on board
    ///   Phase 2 (shared leg)                  — both passengers on board
    ///   Phase 3 (tail leg after first drop)   — only remaining passenger on board
    ///
    /// Shared leg definition
    /// ─────────────────────
    /// The shared leg is the road segment from the second pickup to the first
    /// drop-off.  We compute it as:
    ///   SharedKm = dist(secondPickup, firstDrop)
    ///
    /// where firstDrop is whichever drop-off comes first along the route,
    /// determined by projecting each drop onto the pickup-to-pickup vector.
    ///
    /// All distances use <see cref="SharedRideGeoHelper.RoadDistanceKm"/>
    /// (Haversine × 1.3) for consistency with the rest of the project.
    ///
    /// Pickup order
    /// ────────────
    /// We evaluate both sequences and pick the one with the lower total driver
    /// distance (minimises detour).
    ///
    /// Registration: Singleton — stateless, no DB access.
    /// </summary>
    public sealed class RouteOverlapService : IRouteOverlapService
    {
        /// <inheritdoc/>
        public RouteOverlapResult Compute(
            double aPickLat, double aPickLng, double aDropLat, double aDropLng,
            double bPickLat, double bPickLng, double bDropLat, double bDropLng)
        {
            var seq1 = ComputeSequence(
                aPickLat, aPickLng, aDropLat, aDropLng,   // first passenger = A
                bPickLat, bPickLng, bDropLat, bDropLng,   // second passenger = B
                aPickedUpFirst: true);

            var seq2 = ComputeSequence(
                bPickLat, bPickLng, bDropLat, bDropLng,   // first passenger = B
                aPickLat, aPickLng, aDropLat, aDropLng,   // second passenger = A
                aPickedUpFirst: false);

            // Choose the sequence with the lower total driver travel distance
            double total1 = seq1.PrivateAKm + seq1.SharedKm + seq1.PrivateBKm;
            double total2 = seq2.PrivateAKm + seq2.SharedKm + seq2.PrivateBKm;

            return total1 <= total2 ? seq1 : seq2;
        }

        // ── Private: compute one pickup-order sequence ────────────────────────

        /// <summary>
        /// Computes the distance breakdown for a single pickup ordering:
        ///   first.pick → second.pick → shared → first.drop → second.drop
        ///   (or → second.drop → first.drop depending on which drop comes first)
        ///
        /// In the returned result PrivateAKm always refers to Passenger A regardless
        /// of who is first; the caller controls mapping via <paramref name="aPickedUpFirst"/>.
        /// </summary>
        private static RouteOverlapResult ComputeSequence(
            double firstPickLat,  double firstPickLng,
            double firstDropLat,  double firstDropLng,
            double secondPickLat, double secondPickLng,
            double secondDropLat, double secondDropLng,
            bool aPickedUpFirst)
        {
            // Leg 1: first pickup to second pickup (first passenger alone)
            double soloLeg1 = Road(firstPickLat, firstPickLng,
                                   secondPickLat, secondPickLng);

            // Determine drop-off order: which passenger exits first?
            // Use projection of each drop onto the (secondPick → furthestDrop) axis.
            // If first's drop is closer to secondPick than second's drop, first exits first.
            double distFirstDrop  = Road(secondPickLat, secondPickLng, firstDropLat,  firstDropLng);
            double distSecondDrop = Road(secondPickLat, secondPickLng, secondDropLat, secondDropLng);

            double sharedKm;
            double tailFirst;
            double tailSecond;

            if (distFirstDrop <= distSecondDrop)
            {
                // First passenger exits first
                sharedKm    = distFirstDrop;                                        // secondPick → firstDrop
                tailSecond  = Road(firstDropLat, firstDropLng, secondDropLat, secondDropLng); // firstDrop → secondDrop
                tailFirst   = 0;
            }
            else
            {
                // Second passenger exits first
                sharedKm    = distSecondDrop;                                        // secondPick → secondDrop
                tailFirst   = Road(secondDropLat, secondDropLng, firstDropLat, firstDropLng); // secondDrop → firstDrop
                tailSecond  = 0;
            }

            // Detour = how much extra distance the driver travels to pick up second
            // (compared to going straight from firstPick to firstDrop)
            double directFirstLeg = Road(firstPickLat, firstPickLng, firstDropLat, firstDropLng);
            double driverTotal    = soloLeg1 + sharedKm + tailFirst + tailSecond;
            double detour         = Math.Max(0, driverTotal - directFirstLeg);

            // Map back to A / B
            // PrivateAKm = the leg driven with only A on board
            // PrivateBKm = the leg driven with only B on board
            double privateAKm, privateBKm, totalAKm, totalBKm;

            if (aPickedUpFirst)
            {
                // A is the first passenger: solo leg 1 belongs to A
                privateAKm = soloLeg1 + tailFirst;
                privateBKm = tailSecond;
            }
            else
            {
                // B is the first passenger: solo leg 1 belongs to B
                privateBKm = soloLeg1 + tailFirst;
                privateAKm = tailSecond;
            }

            totalAKm = privateAKm + sharedKm;
            totalBKm = privateBKm + sharedKm;

            return new RouteOverlapResult
            {
                PrivateAKm   = Math.Round(privateAKm, 3),
                PrivateBKm   = Math.Round(privateBKm, 3),
                SharedKm     = Math.Round(sharedKm,   3),
                TotalAKm     = Math.Round(totalAKm,   3),
                TotalBKm     = Math.Round(totalBKm,   3),
                APickedUpFirst = aPickedUpFirst,
                DetourKm     = Math.Round(detour,     3)
            };
        }

        // ── Shorthand ─────────────────────────────────────────────────────────

        private static double Road(double lat1, double lng1, double lat2, double lng2)
            => SharedRideGeoHelper.RoadDistanceKm(lat1, lng1, lat2, lng2);
    }
}
