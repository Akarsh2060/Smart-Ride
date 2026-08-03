using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using SmartRide.Models;
using SmartRide.Hubs;

namespace SmartRide.Services
{
    public class BookingService : IBookingService
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<TripHub> _tripHub;
        private readonly AIFareService _aiFareService;
        private readonly ISharedRideMatchingService? _sharedMatching;

        public BookingService(
            ApplicationDbContext context,
            IHubContext<TripHub> tripHub,
            AIFareService aiFareService,
            ISharedRideMatchingService? sharedMatching = null)
        {
            _context = context;
            _tripHub = tripHub;
            _aiFareService = aiFareService;
            _sharedMatching = sharedMatching;
        }

        // ──────────────────────────────────────────────
        // FARE ESTIMATE
        // ──────────────────────────────────────────────

        public async Task<FareEstimateDto> GetFareEstimateAsync(
            double pickupLat, double pickupLng,
            double dropLat, double dropLng,
            string cabTypeName,
            RideType rideType = RideType.Private,
            int seatsRequired = 1,
            int? driverId = null)
        {
            var cabType = await _context.CabTypes
                .FirstOrDefaultAsync(c => c.Name.ToLower().Trim() == cabTypeName.ToLower().Trim());
            if (cabType == null) throw new Exception($"Cab type '{cabTypeName}' not found.");

            double distance = CalculateDistance(pickupLat, pickupLng, dropLat, dropLng);

            // MinimumFare maps to BaseFare, FarePerKm maps to PerKmFare
            decimal soloFare = (decimal)distance * cabType.PerKmFare + cabType.BaseFare;
            decimal finalFare = soloFare;
            double sharedDistance = 0;
            int seatsOccupied = 0;

            if (rideType == RideType.Shared)
            {
                // Look for an existing shared trip to join
                var existingTrip = await _context.Trips
                    .Where(t => t.RideMode == "Shared"
                             && (t.Status == "Pending" || t.Status == "Confirmed" || t.Status == "Started")
                             && (driverId.HasValue ? t.Driver_ID == driverId.Value : t.CabType == cabTypeName))
                    .FirstOrDefaultAsync();

                if (existingTrip != null)
                {
                    // Build a minimal participant list from DB trip + new passenger for segmented calculation
                    var existingParticipant = new SimpleParticipant
                    {
                        PickupLat = existingTrip.PickupLat, PickupLng = existingTrip.PickupLng,
                        DropLat = existingTrip.DropLat, DropLng = existingTrip.DropLng,
                        SeatsBooked = existingTrip.Seats
                    };
                    var newParticipant = new SimpleParticipant
                    {
                        PickupLat = pickupLat, PickupLng = pickupLng,
                        DropLat = dropLat, DropLng = dropLng,
                        SeatsBooked = seatsRequired
                    };

                    var participants = new List<SimpleParticipant> { existingParticipant, newParticipant };
                    finalFare = CalculateSegmentedFare(participants, cabType, newParticipant);
                    seatsOccupied = existingParticipant.SeatsBooked + seatsRequired;

                    sharedDistance = CalculateOverlap(
                        existingTrip.PickupLat, existingTrip.PickupLng, existingTrip.DropLat, existingTrip.DropLng,
                        pickupLat, pickupLng, dropLat, dropLng);
                }
                else
                {
                    // First passenger in a shared ride — apply 15% discount for opting into shared mode
                    finalFare = soloFare * 0.85m;
                }
            }

            // ═══ AI SMART FARE ═══
            int activeRidesInArea = await _context.Trips
                .CountAsync(t => (t.Status == "Pending" || t.Status == "Confirmed" || t.Status == "Started")
                    && Math.Abs(t.PickupLat - pickupLat) < 0.05 && Math.Abs(t.PickupLng - pickupLng) < 0.05);

            var aiFare = await _aiFareService.GetSmartFareAsync(
                distance, cabType.Name, cabType.PerKmFare, cabType.BaseFare,
                rideType, seatsRequired,
                pickupLat, pickupLng, dropLat, dropLng,
                activeRidesInArea);

            decimal aiAdjustedFare = Math.Round(finalFare * aiFare.SurgeMultiplier, 2);
            decimal aiAdjustedSolo = Math.Round(soloFare * aiFare.SurgeMultiplier, 2);

            Console.WriteLine($"AI_FARE: Base=₹{finalFare}, Surge={aiFare.SurgeMultiplier}x, Final=₹{aiAdjustedFare}, Reason={aiFare.Reasoning}");

            return new FareEstimateDto
            {
                EstimatedFare = aiAdjustedFare,
                TotalBaseFare = aiAdjustedSolo,
                SavingsAmount = Math.Round(aiAdjustedSolo - aiAdjustedFare, 2),
                PotentialSharedFare = Math.Round(aiAdjustedSolo / cabType.Capacity, 2),
                DistanceKm = Math.Round(distance, 2),
                SharedDistanceKm = Math.Round(sharedDistance, 2),
                Duration = $"{(int)(distance * 2)} mins",
                SeatsOccupied = seatsOccupied,
                TotalSeats = cabType.Capacity,
                YourSeats = seatsRequired,
                SurgeMultiplier = aiFare.SurgeMultiplier,
                AiReason = aiFare.Reasoning,
                PricingFactors = aiFare.Factors
            };
        }

        // ──────────────────────────────────────────────
        // CREATE RIDE
        // ──────────────────────────────────────────────

        public async Task<RideDto> CreateRideAsync(int customerId, CreateBookingDto dto)
        {
            DriverViewModel? driver = null;
            CabType? cabType = null;
            var notifyUserIds = new List<int>();
            var existingSharedTrips = new List<TripModel>();

            // Auto-assign: ignore any client-preferred DriverId
            dto.DriverId = null;

            cabType = await _context.CabTypes
                .FirstOrDefaultAsync(c => c.Name.ToLower().Trim() == dto.CabTypeName.ToLower().Trim());
            if (cabType == null) throw new Exception($"Invalid cab type: '{dto.CabTypeName}'.");

            var estimate = await GetFareEstimateAsync(
                dto.PickupLat, dto.PickupLng, dto.DropLat, dto.DropLng,
                cabType.Name, dto.RideType, dto.SeatsRequired, null);

            // Build the new TripModel
            string? groupId = null;

            if (dto.RideType == RideType.Shared)
            {
                groupId = Guid.NewGuid().ToString("N")[..8];
            }

            var trip = new TripModel
            {
                User_ID = customerId,
                PickupLocation = dto.PickupAddress,
                Destination = dto.DropAddress,
                PickupLat = dto.PickupLat,
                PickupLng = dto.PickupLng,
                DropLat = dto.DropLat,
                DropLng = dto.DropLng,
                Distance = estimate.DistanceKm.ToString("F2"),
                TotalFare = estimate.EstimatedFare.ToString("F2"),
                OriginalFare = estimate.EstimatedFare.ToString("F2"),
                RideMode = dto.RideType.ToString(),
                CabType = cabType.Name,
                Seats = dto.SeatsRequired,
                Status = "Pending",
                BookingDate = DateTime.Now,
                ScheduledDate = dto.ScheduledAt,
                Driver_ID = null,
                SharedRideGroupId = groupId
            };

            _context.Trips.Add(trip);

            // Progressive discount for existing passengers in the same shared group
            if (dto.RideType == RideType.Shared && !string.IsNullOrEmpty(groupId))
            {
                existingSharedTrips = await _context.Trips
                    .Where(t => t.SharedRideGroupId == groupId
                             && (t.Status == "Pending" || t.Status == "Confirmed" || t.Status == "Started"))
                    .ToListAsync();

                if (existingSharedTrips.Any())
                {
                    // All participants including the new one
                    var allParticipants = existingSharedTrips
                        .Select(t => new SimpleParticipant
                        {
                            PickupLat = t.PickupLat, PickupLng = t.PickupLng,
                            DropLat = t.DropLat, DropLng = t.DropLng,
                            SeatsBooked = t.Seats,
                            TripId = t.Trip_ID
                        }).ToList();

                    var newParticipant = new SimpleParticipant
                    {
                        PickupLat = dto.PickupLat, PickupLng = dto.PickupLng,
                        DropLat = dto.DropLat, DropLng = dto.DropLng,
                        SeatsBooked = dto.SeatsRequired,
                        TripId = 0 // new, not saved yet
                    };
                    allParticipants.Add(newParticipant);

                    foreach (var existingTrip in existingSharedTrips)
                    {
                        var existingP = allParticipants.First(p => p.TripId == existingTrip.Trip_ID);
                        decimal newSegmentedFare = CalculateSegmentedFare(allParticipants, cabType, existingP);

                        // Guaranteed at least 15% off their current fare (whichever is lower)
                        if (decimal.TryParse(existingTrip.TotalFare, out decimal currentFare))
                        {
                            decimal guaranteedDiscount = currentFare * 0.85m;
                            decimal newFare = Math.Min(newSegmentedFare, guaranteedDiscount);

                            if (newFare < currentFare)
                            {
                                existingTrip.TotalFare = Math.Round(newFare, 2).ToString("F2");
                                notifyUserIds.Add(existingTrip.User_ID);
                            }
                        }
                    }
                }
            }

            // Concurrency-safe save with retry
            bool saved = false;
            int retries = 3;
            while (!saved && retries > 0)
            {
                try
                {
                    await _context.SaveChangesAsync();
                    saved = true;
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    retries--;
                    if (retries == 0) throw;

                    foreach (var entry in ex.Entries)
                    {
                        var dbValues = await entry.GetDatabaseValuesAsync();
                        if (dbValues == null)
                            entry.State = EntityState.Detached;
                        else
                            entry.OriginalValues.SetValues(dbValues);
                    }

                    // Re-fetch and recalculate on concurrency conflict
                    if (dto.RideType == RideType.Shared && !string.IsNullOrEmpty(groupId))
                    {
                        var refreshed = await _context.Trips
                            .Where(t => t.SharedRideGroupId == groupId
                                     && (t.Status == "Pending" || t.Status == "Confirmed" || t.Status == "Started"))
                            .ToListAsync();

                        var refreshedParticipants = refreshed.Select(t => new SimpleParticipant
                        {
                            PickupLat = t.PickupLat, PickupLng = t.PickupLng,
                            DropLat = t.DropLat, DropLng = t.DropLng,
                            SeatsBooked = t.Seats, TripId = t.Trip_ID
                        }).ToList();

                        refreshedParticipants.Add(new SimpleParticipant
                        {
                            PickupLat = dto.PickupLat, PickupLng = dto.PickupLng,
                            DropLat = dto.DropLat, DropLng = dto.DropLng,
                            SeatsBooked = dto.SeatsRequired, TripId = 0
                        });

                        foreach (var t in refreshed)
                        {
                            var p = refreshedParticipants.First(x => x.TripId == t.Trip_ID);
                            decimal newFare = CalculateSegmentedFare(refreshedParticipants, cabType, p);
                            if (decimal.TryParse(t.TotalFare, out decimal cur) && newFare < cur)
                            {
                                t.TotalFare = Math.Round(newFare, 2).ToString("F2");
                                if (!notifyUserIds.Contains(t.User_ID)) notifyUserIds.Add(t.User_ID);
                            }
                        }
                    }

                    await Task.Delay(new Random().Next(150, 450));
                }
            }

            // ─── Real-time notifications (fire-and-forget) ───
            try
            {
                var dto2 = MapToDto(trip, driver);
                await _tripHub.Clients.Group($"Passenger_{customerId}").SendAsync("TripStatusUpdate", dto2);

                // For shared rides, only notify drivers with route overlap > 0
                if (trip.RideMode == "Shared")
                {
                    var eligibleDrivers = await GetEligibleSharedDriversAsync(trip.PickupLat, trip.PickupLng, trip.DropLat, trip.DropLng, cabType.Name);
                    foreach (var driverId in eligibleDrivers)
                    {
                        await _tripHub.Clients.Group($"Driver_{driverId}").SendAsync("NewTripRequest", dto2);
                    }
                }
                else
                {
                    await _tripHub.Clients.Group("AllDrivers").SendAsync("NewTripRequest", dto2);
                }

                // Notify passengers who got a price drop
                foreach (var uid in notifyUserIds)
                {
                    var affectedTrip = existingSharedTrips.FirstOrDefault(t => t.User_ID == uid);
                    if (affectedTrip != null)
                    {
                        var fareUpdate = new
                        {
                            tripId = affectedTrip.Trip_ID,
                            newFare = affectedTrip.TotalFare,
                            message = "✨ Another rider joined your shared ride — your fare dropped!"
                        };
                        await _tripHub.Clients.Group($"Passenger_{uid}").SendAsync("FareUpdated", fareUpdate);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("NOTIFICATION_ERROR: " + ex.Message);
            }

            return MapToDto(trip, driver);
        }

        // ──────────────────────────────────────────────
        // GET CUSTOMER RIDES
        // ──────────────────────────────────────────────

        public async Task<IEnumerable<RideDto>> GetCustomerRidesAsync(int customerId)
        {
            var rides = await _context.Trips
                .Where(t => t.User_ID == customerId)
                .OrderByDescending(t => t.BookingDate)
                .ToListAsync();

            // Auto-expire stale pending rides (older than 5 min)
            bool changed = false;
            var expirationLimit = DateTime.Now.AddMinutes(-5);
            foreach (var r in rides)
            {
                if (r.Status == "Pending" && r.BookingDate < expirationLimit)
                {
                    r.Status = "Cancelled";
                    changed = true;
                }
            }
            if (changed) await _context.SaveChangesAsync();

            return rides.Select(r => MapToDto(r)).ToList();
        }

        // ──────────────────────────────────────────────
        // GET RIDE DETAILS
        // ──────────────────────────────────────────────

        public async Task<RideDto?> GetRideDetailsAsync(int tripId)
        {
            var trip = await _context.Trips.FindAsync(tripId);
            if (trip == null) return null;

            // Auto-expire if stale
            if (trip.Status == "Pending" && trip.BookingDate < DateTime.Now.AddMinutes(-5))
            {
                trip.Status = "Cancelled";
                await _context.SaveChangesAsync();
            }

            DriverViewModel? driver = null;
            if (trip.Driver_ID.HasValue)
                driver = await _context.Drivers.FindAsync(trip.Driver_ID.Value);

            return MapToDto(trip, driver);
        }

        // ──────────────────────────────────────────────
        // CANCEL RIDE
        // ──────────────────────────────────────────────

        public async Task<bool> CancelRideAsync(int tripId, int userId, string reason)
        {
            var trip = await _context.Trips.FindAsync(tripId);
            if (trip == null) return false;

            // Ownership check — only the trip owner can cancel
            if (trip.User_ID != userId) return false;

            // Only cancel active trips
            if (trip.Status == "Cancelled" || trip.Status == "Completed") return true;

            int? driverId = trip.Driver_ID;

            if (_sharedMatching is not null &&
                (!string.IsNullOrEmpty(trip.SharedRideGroupId) || trip.SharedRidePassengerId.HasValue))
            {
                var result = await _sharedMatching.CancelSharedPassengerAsync(tripId, userId);
                if (!result.Success) return false;
            }
            else
            {
                trip.Status = "Cancelled";
                await _context.SaveChangesAsync();
            }

            // Only notify the assigned driver — never broadcast to AllDrivers on cancel
            if (driverId.HasValue)
                await _tripHub.Clients.Group($"Driver_{driverId.Value}")
                    .SendAsync("TripCancelled", new { tripId = tripId, reason = "passenger" });

            return true;
        }

        // ──────────────────────────────────────────────
        // OTP VERIFY + START RIDE
        // ──────────────────────────────────────────────

        public async Task<bool> VerifyOtpAndStartRideAsync(int tripId, int driverId, string otp)
        {
            var trip = await _context.Trips.FindAsync(tripId);
            if (trip == null) throw new Exception("Ride not found.");
            if (trip.Driver_ID != driverId) throw new Exception("Driver does not belong to this ride.");
            if (trip.Status != "Confirmed" && trip.Status != "Arrived")
                throw new Exception($"Ride status is '{trip.Status}', cannot start.");
            if (!OtpService.Verify(trip, otp)) throw new Exception("Invalid or expired OTP.");

            // Invalidate OTP so it cannot be reused
            OtpService.Invalidate(trip);
            trip.Status = "Started";
            await _context.SaveChangesAsync();

            var dto = MapToDto(trip);
            await _tripHub.Clients.Group($"Passenger_{trip.User_ID}").SendAsync("TripStatusUpdate", dto);
            await _tripHub.Clients.Group($"Driver_{driverId}").SendAsync("TripStatusUpdate", dto);

            // Notify all passengers in the same shared group
            if (!string.IsNullOrEmpty(trip.SharedRideGroupId))
            {
                var group = await _context.SharedRideGroups.FirstOrDefaultAsync(g => g.GroupKey == trip.SharedRideGroupId);
                if (group != null && _sharedMatching != null)
                {
                    await _sharedMatching.RecalculateStopSequenceAsync(group.Id, trip.DriverCurrentLat, trip.DriverCurrentLng);
                    
                    // Broadcast updated route plan to driver and group members
                    var plan = await _sharedMatching.GetNavigationPlanAsync(trip.Trip_ID);
                    if (plan != null)
                    {
                        var groupTrips = await _context.Trips
                            .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId && t.Status != "Cancelled" && t.Status != "Completed")
                            .ToListAsync();
                        var uids = groupTrips.Select(t => t.User_ID).ToList();
                        
                        await _tripHub.Clients.Group($"Driver_{driverId}").SendAsync("DriverNavigationUpdated", plan);
                        foreach (var uid in uids)
                        {
                            await _tripHub.Clients.Group($"Passenger_{uid}").SendAsync("RouteUpdated", plan);
                        }
                    }
                }

                var groupTripsForNotify = await _context.Trips
                    .Where(t => t.SharedRideGroupId == trip.SharedRideGroupId && t.Trip_ID != tripId)
                    .ToListAsync();
                foreach (var gt in groupTripsForNotify)
                    await _tripHub.Clients.Group($"Passenger_{gt.User_ID}").SendAsync("TripStatusUpdate", MapToDto(gt));
            }

            return true;
        }

        // ──────────────────────────────────────────────
        // GET AVAILABLE CABS (with AI ranking)
        // ──────────────────────────────────────────────

        public async Task<IEnumerable<AvailableCabDto>> GetAvailableCabsAsync(
            string cabTypeName,
            RideType rideType,
            int seatsRequired,
            double pickupLat, double pickupLng,
            double dropLat = 0, double dropLng = 0,
            string pickupAddress = "", string dropAddress = "")
        {
            var cabType = await _context.CabTypes
                .FirstOrDefaultAsync(c => c.Name.ToLower().Trim() == cabTypeName.ToLower().Trim());
            if (cabType == null) return new List<AvailableCabDto>();

            // Drivers matching cab type, active and approved
            var drivers = await _context.Drivers
                .Where(d => d.AccountStatus == "Active"
                         && d.IsVerified == "Approved"
                         && d.IsActive
                         && (d.CabTypeId == cabType.Id || d.CarModel != null))
                .ToListAsync();

            // Filter further by cab type name match on CarModel if CabTypeId not set
            drivers = drivers
                .Where(d => d.CabTypeId == cabType.Id
                         || (d.CabTypeId == null && IsCabModelMatch(d.CarModel, cabTypeName)))
                .ToList();

            var availableCabs = new List<AvailableCabDto>();
            var sharedCabCandidates = new List<SharedCabCandidate>();

            foreach (var driver in drivers)
            {
                var activeTrips = await _context.Trips
                    .Where(t => t.Driver_ID == driver.DriverId
                             && (t.Status == "Confirmed" || t.Status == "Started"))
                    .ToListAsync();

                AvailableCabDto? cabToAdd = null;
                double distToDriver = 0;
                double simLat = pickupLat, simLng = pickupLng;

                if (!activeTrips.Any())
                {
                    if (seatsRequired <= cabType.Capacity && driver.IsAvailable)
                    {
                        // Simulate nearby position (1-4 km)
                        var rng = new Random();
                        distToDriver = rng.NextDouble() * 3 + 1;
                        simLat = pickupLat + (rng.NextDouble() - 0.5) * 0.05;
                        simLng = pickupLng + (rng.NextDouble() - 0.5) * 0.05;

                        cabToAdd = new AvailableCabDto
                        {
                            DriverId = driver.DriverId,
                            DriverName = driver.Name ?? "Driver",
                            DriverPhone = driver.Phone,
                            VehicleNo = driver.VehicleNo ?? driver.LicenseNo,
                            CabTypeName = cabTypeName,
                            AvailableSeats = cabType.Capacity,
                            AverageRating = driver.AverageRating
                        };
                    }
                }
                else if (rideType == RideType.Shared)
                {
                    // Only join if ALL active trips are shared
                    if (activeTrips.All(t => t.RideMode == "Shared"))
                    {
                        int takenSeats = activeTrips.Sum(t => t.Seats);
                        int seatsLeft = cabType.Capacity - takenSeats;
                        if (seatsLeft >= seatsRequired)
                        {
                            var first = activeTrips.First();
                            simLat = first.PickupLat;
                            simLng = first.PickupLng;
                            distToDriver = CalculateDistance(pickupLat, pickupLng, simLat, simLng);

                            cabToAdd = new AvailableCabDto
                            {
                                DriverId = driver.DriverId,
                                DriverName = driver.Name ?? "Driver",
                                DriverPhone = driver.Phone,
                                VehicleNo = driver.VehicleNo ?? driver.LicenseNo,
                                CabTypeName = cabTypeName,
                                AvailableSeats = seatsLeft,
                                AverageRating = driver.AverageRating,
                                CurrentRoute = activeTrips
                                    .SelectMany(t => new[] { t.PickupLocation, t.Destination })
                                    .Where(a => !string.IsNullOrWhiteSpace(a))
                                    .Select(a => a!.Split(',')[0].Trim())
                                    .Distinct()
                                    .ToList()
                            };
                        }
                    }
                }

                if (cabToAdd != null)
                {
                    int etaMinutes = (int)(distToDriver * 3) + 2;
                    cabToAdd.ETA = $"{etaMinutes} mins";
                    availableCabs.Add(cabToAdd);

                    // Build AI candidate
                    var candidate = new SharedCabCandidate
                    {
                        DriverId = driver.DriverId.ToString(),
                        DriverName = driver.Name ?? "Driver",
                        DriverLat = simLat, DriverLng = simLng,
                        AverageRating = driver.AverageRating,
                        AvailableSeats = cabToAdd.AvailableSeats,
                        HasExistingPassenger = activeTrips.Any()
                    };

                    if (activeTrips.Any())
                    {
                        var firstTrip = activeTrips.First();
                        candidate.ExistingPickupLat = firstTrip.PickupLat;
                        candidate.ExistingPickupLng = firstTrip.PickupLng;
                        candidate.ExistingDropLat = firstTrip.DropLat;
                        candidate.ExistingDropLng = firstTrip.DropLng;
                        candidate.ExistingPickupAddress = firstTrip.PickupLocation ?? string.Empty;
                        candidate.ExistingDropAddress = firstTrip.Destination ?? string.Empty;
                    }

                    sharedCabCandidates.Add(candidate);
                }
            }

            // ═══ AI SHARED CAB MATCHING ═══
            if (availableCabs.Count > 0 && rideType == RideType.Shared)
            {
                try
                {
                    var aiRanking = await _aiFareService.GetSharedCabRankingAsync(
                        sharedCabCandidates,
                        pickupLat, pickupLng, dropLat, dropLng,
                        pickupAddress, dropAddress,
                        seatsRequired, cabTypeName, cabType.PerKmFare);

                    if (aiRanking.RankedDrivers.Count > 0)
                    {
                        var filteredCabs = new List<AvailableCabDto>();
                        foreach (var ranked in aiRanking.RankedDrivers)
                        {
                            var cab = availableCabs.FirstOrDefault(c =>
                                c.DriverId.ToString() == ranked.DriverId);
                            if (cab != null)
                            {
                                cab.CompatibilityScore = ranked.CompatibilityScore;
                                cab.RouteOverlapPercent = ranked.RouteOverlapPercent;
                                cab.ProjectedSavings = ranked.ProjectedSavings;
                                cab.AiPickReason = ranked.Reason;

                                if (ranked.CompatibilityScore >= 30)
                                    filteredCabs.Add(cab);
                            }
                        }

                        var bestDriver = filteredCabs.OrderByDescending(c => c.CompatibilityScore).FirstOrDefault();
                        if (bestDriver != null) bestDriver.IsAiRecommended = true;

                        availableCabs = filteredCabs.OrderByDescending(c => c.CompatibilityScore).ToList();
                        Console.WriteLine($"AI_MATCH: Ranked {availableCabs.Count} drivers. Top pick: {availableCabs.FirstOrDefault()?.DriverName} ({availableCabs.FirstOrDefault()?.CompatibilityScore}%)");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"AI_MATCH_ERROR: {ex.Message} — using default order");
                }
            }

            return availableCabs;
        }

        // ──────────────────────────────────────────────
        // CLEAR CUSTOMER RIDES
        // ──────────────────────────────────────────────

        public async Task ClearCustomerRidesAsync(int customerId)
        {
            var rides = await _context.Trips
                .Where(t => t.User_ID == customerId
                         && (t.Status == "Pending" || t.Status == "Confirmed"))
                .ToListAsync();

            foreach (var r in rides) r.Status = "Cancelled";

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                // Ignore — intent was just to clean up
            }
        }

        // ──────────────────────────────────────────────
        // PRIVATE HELPERS
        // ──────────────────────────────────────────────

        /// <summary>
        /// Haversine distance in kilometres — accurate for any coordinates on Earth.
        /// Replaces the previous flat-earth Euclidean approximation which was
        /// inaccurate for non-equatorial routes and produced different fares than
        /// UserController (which already used Haversine).
        /// </summary>
        private double CalculateDistance(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371.0;
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                     + Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0)
                     * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            // Apply ~1.3x road multiplier to match UserController's Haversine
            return Math.Round(R * c * 1.3, 2);
        }

        /// <summary>
        /// Calculates the fare for a target participant by splitting the shared route into
        /// segments and charging proportionally based on how many passengers are active per segment.
        /// </summary>
        private decimal CalculateSegmentedFare(
            List<SimpleParticipant> participants,
            CabType cabType,
            SimpleParticipant target)
        {
            if (participants.Count <= 1)
            {
                double dist = CalculateDistance(target.PickupLat, target.PickupLng, target.DropLat, target.DropLng);
                decimal fullFare = Math.Max(cabType.BaseFare, (decimal)dist * cabType.PerKmFare);
                return Math.Round(fullFare * 0.85m, 2); // 15% discount for shared mode
            }

            double oLat = participants[0].PickupLat;
            double oLng = participants[0].PickupLng;

            var events = new List<(double dist, bool isPickup, SimpleParticipant p)>();
            foreach (var p in participants)
            {
                events.Add((CalculateDistance(oLat, oLng, p.PickupLat, p.PickupLng), true, p));
                events.Add((CalculateDistance(oLat, oLng, p.DropLat, p.DropLng), false, p));
            }

            var sorted = events.OrderBy(e => e.dist).ThenByDescending(e => e.isPickup).ToList();
            decimal myTotalFare = 0;
            var active = new List<SimpleParticipant>();

            for (int i = 0; i < sorted.Count - 1; i++)
            {
                var current = sorted[i];
                var next = sorted[i + 1];

                if (current.isPickup) active.Add(current.p);
                else active.Remove(current.p);

                double segmentDist = next.dist - current.dist;
                if (segmentDist <= 0.01) continue;

                if (active.Contains(target))
                {
                    int totalSeats = active.Sum(p => p.SeatsBooked);
                    if (totalSeats > 0)
                    {
                        decimal segmentPrice = (decimal)segmentDist * cabType.PerKmFare;
                        decimal myShare = (segmentPrice / totalSeats) * target.SeatsBooked;
                        myTotalFare += myShare * 0.75m; // shared segment discount
                    }
                }
            }

            // Floor: 20% of minimum fare per seat (allow AI savings to shine)
            decimal sharedFloor = (cabType.BaseFare * target.SeatsBooked) * 0.2m;
            return Math.Max(sharedFloor, myTotalFare);
        }

        /// <summary>Calculates the scalar overlap (in km) between two routes.</summary>
        private double CalculateOverlap(
            double p1Lat, double p1Lng, double d1Lat, double d1Lng,
            double p2Lat, double p2Lng, double d2Lat, double d2Lng)
        {
            double oLat = p1Lat, oLng = p1Lng;
            double e1 = CalculateDistance(oLat, oLng, d1Lat, d1Lng);
            double s2 = CalculateDistance(oLat, oLng, p2Lat, p2Lng);
            double e2 = CalculateDistance(oLat, oLng, d2Lat, d2Lng);

            double overlap = Math.Min(e1, e2) - Math.Max(0, s2);
            double myDist = CalculateDistance(p2Lat, p2Lng, d2Lat, d2Lng);

            // Snap to full distance when overlap is near 100%
            if (overlap > myDist * 0.9) overlap = myDist;

            return Math.Max(0, Math.Min(overlap, myDist));
        }

        /// <summary>
        /// Maps a TripModel to a RideDto.
        /// If the group has multiple trips, FareNote will mention the passenger count.
        /// </summary>
        private static RideDto MapToDto(TripModel t, DriverViewModel? driver = null)
        {
            return new RideDto
            {
                Id = t.Trip_ID,
                PickupAddress = t.PickupLocation ?? string.Empty,
                DropAddress = t.Destination ?? string.Empty,
                TotalFare = decimal.TryParse(t.TotalFare, out decimal fare) ? fare : 0,
                OriginalFare = decimal.TryParse(t.OriginalFare ?? t.TotalFare, out decimal orig) ? orig : 0,
                TotalDistanceKm = double.TryParse(t.Distance, out double dist) ? dist : 0,
                Status = t.Status,
                RideType = t.RideMode ?? "Private",
                CreatedAt = t.BookingDate,
                ScheduledAt = t.ScheduledDate,
                DriverId = t.Driver_ID,
                DriverName = driver?.Name,
                DriverPhone = driver?.Phone,
                VehicleNo = driver?.VehicleNo ?? driver?.LicenseNo,
                VehicleModel = driver?.VehicleModel ?? driver?.CarModel,
                CabTypeName = t.CabType,
                SeatsBooked = t.Seats,
                PickupLat = t.PickupLat,
                PickupLng = t.PickupLng,
                DropLat = t.DropLat,
                DropLng = t.DropLng,
                OtpCode = null,   // never expose the plain-text OTP in API responses
                SharedGroupId = t.SharedRideGroupId
            };
        }

        /// <summary>
        /// Gets eligible drivers for shared rides by checking route overlap with existing trips.
        /// Only returns drivers who have at least some common distance with the new request.
        /// </summary>
        private async Task<List<int>> GetEligibleSharedDriversAsync(
            double pickupLat, double pickupLng, double dropLat, double dropLng, string cabTypeName)
        {
            var eligibleDriverIds = new List<int>();

            // Get active drivers with shared trips
            var cabType = await _context.CabTypes
                .FirstOrDefaultAsync(c => c.Name.ToLower().Trim() == cabTypeName.ToLower().Trim());
            if (cabType == null) return eligibleDriverIds;

            var driversWithSharedTrips = await _context.Trips
                .Where(t => t.RideMode == "Shared"
                         && (t.Status == "Confirmed" || t.Status == "Started")
                         && t.Driver_ID.HasValue)
                .Select(t => new { t.Driver_ID, t.PickupLat, t.PickupLng, t.DropLat, t.DropLng })
                .Distinct()
                .ToListAsync();

            foreach (var driverTrip in driversWithSharedTrips)
            {
                if (!driverTrip.Driver_ID.HasValue) continue;

                // Calculate overlap using SharedRideGeoHelper
                double overlapKm = SharedRideGeoHelper.OverlapKm(
                    driverTrip.PickupLat, driverTrip.PickupLng, driverTrip.DropLat, driverTrip.DropLng,
                    pickupLat, pickupLng, dropLat, dropLng);

                // Only include drivers with > 0 common distance
                if (overlapKm > 0)
                {
                    eligibleDriverIds.Add(driverTrip.Driver_ID.Value);
                }
            }

            return eligibleDriverIds;
        }

        /// <summary>True if a car model string is plausibly of the requested cab class.</summary>
        private static bool IsCabModelMatch(string? carModel, string cabTypeName)
        {
            if (string.IsNullOrWhiteSpace(carModel)) return false;
            var miniModels  = new[] { "Swift", "i10", "Alto", "Figo", "WagonR", "Santro" };
            var sedanModels = new[] { "Dzire", "Etios", "City", "Ciaz", "Amaze", "Aspire" };
            var suvModels   = new[] { "Ertiga", "Innova", "Scorpio", "XUV500", "Bolero", "Safari" };

            var models = cabTypeName.ToLower() switch
            {
                "mini"  => miniModels,
                "sedan" => sedanModels,
                "suv"   => suvModels,
                _ => Array.Empty<string>()
            };

            return models.Any(m => carModel.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // ──────────────────────────────────────────────
        // INNER HELPER TYPE
        // ──────────────────────────────────────────────

        /// <summary>Lightweight participant record for segmented fare calculation (avoids direct TripModel coupling).</summary>
        private class SimpleParticipant
        {
            public int TripId { get; set; }
            public double PickupLat { get; set; }
            public double PickupLng { get; set; }
            public double DropLat { get; set; }
            public double DropLng { get; set; }
            public int SeatsBooked { get; set; } = 1;
        }
    }
}
