using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using SmartRide.Models;

namespace SmartRide.Services
{
    public class AIFareService
    {
        private readonly HttpClient _httpClient;
        private readonly string _apiKey;
        private readonly string _model;
        private readonly decimal _maxSurge;
        private readonly decimal _minSurge;

        public AIFareService(HttpClient httpClient, IConfiguration configuration)
        {
            _httpClient = httpClient;
            _apiKey = configuration["OpenAI:ApiKey"] ?? "";
            _model = configuration["OpenAI:Model"] ?? "gpt-3.5-turbo";
            _maxSurge = decimal.TryParse(configuration["OpenAI:MaxSurgeMultiplier"], out var max) ? max : 1.5m;
            _minSurge = decimal.TryParse(configuration["OpenAI:MinSurgeMultiplier"], out var min) ? min : 0.9m;
        }

        public async Task<AIFareResult> GetSmartFareAsync(
            double distanceKm, string cabTypeName, decimal baseFarePerKm, decimal minimumFare,
            RideType rideType, int seatsRequired,
            double pickupLat, double pickupLng, double dropLat, double dropLng,
            int activeRidesInArea)
        {
            decimal baseFare = Math.Max(minimumFare, (decimal)distanceKm * baseFarePerKm);

            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                return new AIFareResult
                {
                    SurgeMultiplier = 1.0m,
                    AdjustedFare = baseFare,
                    Reasoning = "Standard pricing applied",
                    Factors = new List<string> { "Base Rate" }
                };
            }

            try
            {
                var now = DateTime.Now;
                var prompt = $@"You are a ride-hailing fare optimization AI for SmartRide cab booking platform in India.

CONTEXT:
- Base fare calculated: ₹{baseFare:F2} for {distanceKm:F1} km in a {cabTypeName}
- Base rate: ₹{baseFarePerKm}/km, Minimum fare: ₹{minimumFare}
- Ride type: {rideType} ({seatsRequired} seats)
- Current time: {now:hh:mm tt}, Day: {now:dddd}, Date: {now:dd MMM yyyy}
- Pickup location: ({pickupLat:F4}, {pickupLng:F4})
- Drop location: ({dropLat:F4}, {dropLng:F4})
- Active rides in this area right now: {activeRidesInArea}

ANALYZE these factors and return a JSON surge multiplier:

1. TIME FACTOR:
   - Morning rush (7:30-10:00 AM): 1.10 to 1.25
   - Evening rush (5:00-8:30 PM): 1.15 to 1.30
   - Late night (11:00 PM - 5:00 AM): 1.05 to 1.15
   - Normal hours: 1.00
   
2. DEMAND FACTOR:
   - {activeRidesInArea} active rides in area
   - 0-2 rides: 1.00 (low demand)
   - 3-5 rides: 1.05 to 1.10 (moderate)
   - 6-10 rides: 1.10 to 1.20 (high)
   - 10+ rides: 1.20 to 1.35 (surge)

3. DAY FACTOR:
   - Weekend (Sat/Sun): 1.05
   - Weekday: 1.00
   - Major Indian holidays: 1.10

4. WEATHER ESTIMATION (based on season/time):
   - Monsoon season (Jun-Sep) evening: 1.05 to 1.15
   - Winter morning fog (Dec-Jan, 5-8AM): 1.05
   - Normal: 1.00

5. DISTANCE FACTOR:
   - Very short trip (<2km): 1.00 (minimum fare applies anyway)
   - Long trip (>25km): 0.95 (slight discount for long rides)
   - Normal: 1.00

RULES:
- Multiply ALL applicable factors together
- Final multiplier MUST be between {_minSurge} and {_maxSurge}
- If shared ride, reduce surge by 10% (incentivize sharing)
- Round to 2 decimal places

RESPOND WITH ONLY THIS JSON (no markdown, no code blocks):
{{
  ""surgeMultiplier"": 1.00,
  ""factors"": [""Factor name +X%"", ""Factor name +Y%""],
  ""reasoning"": ""One short sentence explaining the pricing""
}}";

                var response = await CallOpenAIAsync(prompt);
                
                if (response != null)
                {
                    var surge = Math.Clamp(response.SurgeMultiplier, _minSurge, _maxSurge);
                    var adjustedFare = Math.Round(baseFare * surge, 2);

                    return new AIFareResult
                    {
                        SurgeMultiplier = surge,
                        AdjustedFare = Math.Max(minimumFare, adjustedFare),
                        Reasoning = response.Reasoning ?? "AI-optimized pricing",
                        Factors = response.Factors ?? new List<string>()
                    };
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"AI_FARE_ERROR: {ex.Message}");
            }

            return new AIFareResult
            {
                SurgeMultiplier = 1.0m,
                AdjustedFare = baseFare,
                Reasoning = "Standard pricing applied",
                Factors = new List<string> { "Base Rate" }
            };
        }

        private async Task<OpenAIResponse?> CallOpenAIAsync(string prompt)
        {
            var url = "https://api.openai.com/v1/chat/completions";

            var requestBody = new
            {
                model = _model,
                messages = new[]
                {
                    new { role = "system", content = "You are a fare calculation AI. Always respond with valid JSON only." },
                    new { role = "user", content = prompt }
                },
                temperature = 0.7,
                max_tokens = 300,
                response_format = new { type = "json_object" }
            };

            var json = JsonSerializer.Serialize(requestBody);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            
            _httpClient.DefaultRequestHeaders.Clear();
            _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");

            var httpResponse = await _httpClient.PostAsync(url, content);

            if (!httpResponse.IsSuccessStatusCode)
            {
                var errorBody = await httpResponse.Content.ReadAsStringAsync();
                Console.WriteLine($"OPENAI_API_ERROR: {httpResponse.StatusCode} - {errorBody}");
                return null;
            }

            var responseJson = await httpResponse.Content.ReadAsStringAsync();
            var openaiResponse = JsonSerializer.Deserialize<OpenAIChatResponse>(responseJson);

            var textContent = openaiResponse?.Choices?.FirstOrDefault()?.Message?.Content;
            if (string.IsNullOrEmpty(textContent)) return null;

            textContent = textContent.Trim();
            if (textContent.StartsWith("```"))
            {
                textContent = textContent.Split('\n').Skip(1).SkipLast(1).Aggregate((a, b) => a + "\n" + b);
            }

            var result = JsonSerializer.Deserialize<OpenAIResponse>(textContent, new JsonSerializerOptions 
            { 
                PropertyNameCaseInsensitive = true 
            });

            return result;
        }

        /// <summary>
        /// Ranks a list of available driver candidates by AI-assessed route compatibility,
        /// returning scored suggestions for shared ride matching.
        /// </summary>
        public async Task<AIMatchResult> GetSharedCabRankingAsync(
            List<SharedCabCandidate> candidates,
            double passengerPickupLat, double passengerPickupLng,
            double passengerDropLat, double passengerDropLng,
            string passengerPickupAddress, string passengerDropAddress,
            int seatsRequired, string cabTypeName, decimal farePerKm)
        {
            if (!candidates.Any())
                return new AIMatchResult();

            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                // Fallback: rank by availability (empty cabs first) and rating
                var fallback = candidates
                    .OrderByDescending(c => c.HasExistingPassenger ? 0 : 1)
                    .ThenByDescending(c => c.AverageRating)
                    .Select((c, i) => new AIRankedDriver
                    {
                        DriverId = c.DriverId,
                        CompatibilityScore = Math.Max(40, 90 - (i * 15)),
                        RouteOverlapPercent = c.HasExistingPassenger ? 60 : 0,
                        ProjectedSavings = c.HasExistingPassenger ? Math.Round((decimal)(farePerKm * 5) * 0.3m, 2) : 0,
                        Reason = c.HasExistingPassenger
                            ? $"Sharing with existing passenger. Rating: {c.AverageRating:F1}★"
                            : $"Private cab. {c.AvailableSeats} seats available. Rating: {c.AverageRating:F1}★"
                    }).ToList();

                return new AIMatchResult { RankedDrivers = fallback };
            }

            try
            {
                var candidateDescriptions = candidates.Select((c, idx) =>
                {
                    if (c.HasExistingPassenger)
                        return $"  Driver {idx + 1} (ID: {c.DriverId}, Name: {c.DriverName}, Rating: {c.AverageRating:F1}, Seats left: {c.AvailableSeats}): Currently at ({c.DriverLat:F4},{c.DriverLng:F4}), picking up from '{c.ExistingPickupAddress}' dropping to '{c.ExistingDropAddress}'";
                    else
                        return $"  Driver {idx + 1} (ID: {c.DriverId}, Name: {c.DriverName}, Rating: {c.AverageRating:F1}, Seats left: {c.AvailableSeats}): Free cab at ({c.DriverLat:F4},{c.DriverLng:F4}), no existing passengers";
                });

                var prompt = $@"You are an AI for a ride-hailing platform in India. Rank these {cabTypeName} drivers for a new shared ride request.

NEW PASSENGER needs:
- Pickup: '{passengerPickupAddress}' ({passengerPickupLat:F4},{passengerPickupLng:F4})
- Drop: '{passengerDropAddress}' ({passengerDropLat:F4},{passengerDropLng:F4})
- Seats needed: {seatsRequired}

AVAILABLE DRIVERS:
{string.Join("\n", candidateDescriptions)}

SCORING RULES (0-100):
- Route overlap with existing passenger: +40 pts max (higher = better match)
- Driver proximity to new pickup: +25 pts max (closer = better)
- Driver rating: +20 pts (5★=20, 4★=16, 3★=12)
- Seats availability: +15 pts (enough seats = full score)

Respond ONLY with this JSON (no markdown):
{{
  ""rankedDrivers"": [
    {{
      ""driverId"": ""<exact driver ID from input>"",
      ""compatibilityScore"": 85,
      ""routeOverlapPercent"": 70,
      ""projectedSavings"": 45.00,
      ""reason"": ""Short reason (max 10 words)""
    }}
  ]
}}";

                var url = "https://api.openai.com/v1/chat/completions";
                var requestBody = new
                {
                    model = _model,
                    messages = new[]
                    {
                        new { role = "system", content = "You are a ride-matching AI. Always respond with valid JSON only." },
                        new { role = "user", content = prompt }
                    },
                    temperature = 0.3,
                    max_tokens = 600,
                    response_format = new { type = "json_object" }
                };

                var json = JsonSerializer.Serialize(requestBody);
                var httpContent = new StringContent(json, Encoding.UTF8, "application/json");

                _httpClient.DefaultRequestHeaders.Clear();
                _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");

                var httpResponse = await _httpClient.PostAsync(url, httpContent);
                if (!httpResponse.IsSuccessStatusCode)
                {
                    Console.WriteLine($"AI_MATCH_API_ERROR: {httpResponse.StatusCode}");
                    return new AIMatchResult();
                }

                var responseJson = await httpResponse.Content.ReadAsStringAsync();
                var openaiResponse = JsonSerializer.Deserialize<OpenAIChatResponse>(responseJson);
                var textContent = openaiResponse?.Choices?.FirstOrDefault()?.Message?.Content?.Trim();

                if (string.IsNullOrEmpty(textContent)) return new AIMatchResult();

                if (textContent.StartsWith("```"))
                    textContent = textContent.Split('\n').Skip(1).SkipLast(1).Aggregate((a, b) => a + "\n" + b);

                var matchResult = JsonSerializer.Deserialize<AIMatchResultRaw>(textContent, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (matchResult?.RankedDrivers == null) return new AIMatchResult();

                return new AIMatchResult
                {
                    RankedDrivers = matchResult.RankedDrivers.Select(r => new AIRankedDriver
                    {
                        DriverId = r.DriverId,
                        CompatibilityScore = r.CompatibilityScore,
                        RouteOverlapPercent = r.RouteOverlapPercent,
                        ProjectedSavings = r.ProjectedSavings,
                        Reason = r.Reason ?? string.Empty
                    }).ToList()
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"AI_MATCH_ERROR: {ex.Message}");
                return new AIMatchResult();
            }
        }

        private class AIMatchResultRaw
        {
            [JsonPropertyName("rankedDrivers")]
            public List<AIRankedDriverRaw>? RankedDrivers { get; set; }
        }

        private class AIRankedDriverRaw
        {
            [JsonPropertyName("driverId")]
            public string DriverId { get; set; } = string.Empty;

            [JsonPropertyName("compatibilityScore")]
            public double CompatibilityScore { get; set; }

            [JsonPropertyName("routeOverlapPercent")]
            public double RouteOverlapPercent { get; set; }

            [JsonPropertyName("projectedSavings")]
            public decimal ProjectedSavings { get; set; }

            [JsonPropertyName("reason")]
            public string? Reason { get; set; }
        }

        private class OpenAIChatResponse
        {
            [JsonPropertyName("choices")]
            public List<OpenAIChoice>? Choices { get; set; }
        }

        private class OpenAIChoice
        {
            [JsonPropertyName("message")]
            public OpenAIMessage? Message { get; set; }
        }

        private class OpenAIMessage
        {
            [JsonPropertyName("content")]
            public string? Content { get; set; }
        }

        private class OpenAIResponse
        {
            [JsonPropertyName("surgeMultiplier")]
            public decimal SurgeMultiplier { get; set; } = 1.0m;

            [JsonPropertyName("factors")]
            public List<string>? Factors { get; set; }

            [JsonPropertyName("reasoning")]
            public string? Reasoning { get; set; }
        }
    }
}
