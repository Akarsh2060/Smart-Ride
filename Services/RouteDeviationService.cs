using Microsoft.Extensions.Configuration;

namespace SmartRide.Services;

/// <summary>
/// Stateless service that determines whether a driver has deviated from
/// a straight-line route segment using the Haversine great-circle formula.
/// </summary>
public class RouteDeviationService : IRouteDeviationService
{
    private const double EarthRadiusMetres = 6_371_000.0;

    private readonly double _thresholdMetres;

    public RouteDeviationService(IConfiguration configuration)
    {
        if (!double.TryParse(
                configuration["Sos:DeviationThresholdMetres"],
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out double threshold) || threshold <= 0)
        {
            threshold = 500.0;
        }

        _thresholdMetres = threshold;
    }

    /// <inheritdoc />
    public double PointToSegmentMetres(
        (double Lat, double Lng) driverPos,
        (double Lat, double Lng) segmentStart,
        (double Lat, double Lng) segmentEnd)
    {
        // Work in plain lat/lng space for the projection parameter t.
        double dLat = segmentEnd.Lat - segmentStart.Lat;
        double dLng = segmentEnd.Lng - segmentStart.Lng;

        double segLenSq = dLat * dLat + dLng * dLng;

        double t;
        if (segLenSq == 0.0)
        {
            // Segment is a single point — distance to that point.
            t = 0.0;
        }
        else
        {
            // Project driverPos onto the segment in lat/lng space.
            t = ((driverPos.Lat - segmentStart.Lat) * dLat
               + (driverPos.Lng - segmentStart.Lng) * dLng)
               / segLenSq;

            // Clamp to [0, 1].
            t = Math.Clamp(t, 0.0, 1.0);
        }

        // Compute the nearest point on the segment via linear interpolation.
        var nearest = (
            Lat: segmentStart.Lat + t * dLat,
            Lng: segmentStart.Lng + t * dLng
        );

        return HaversineMetres(driverPos, nearest);
    }

    /// <inheritdoc />
    public bool IsDeviation(
        (double Lat, double Lng) driverPos,
        (double Lat, double Lng) segmentStart,
        (double Lat, double Lng) segmentEnd)
    {
        return PointToSegmentMetres(driverPos, segmentStart, segmentEnd) > _thresholdMetres;
    }

    // ------------------------------------------------------------------ //
    //  Haversine great-circle distance                                     //
    // ------------------------------------------------------------------ //

    /// <summary>
    /// Returns the Haversine distance in metres between two (lat, lng) points.
    /// Latitude and longitude must be in decimal degrees.
    /// </summary>
    private static double HaversineMetres(
        (double Lat, double Lng) p1,
        (double Lat, double Lng) p2)
    {
        double lat1 = DegreesToRadians(p1.Lat);
        double lat2 = DegreesToRadians(p2.Lat);
        double deltaLat = DegreesToRadians(p2.Lat - p1.Lat);
        double deltaLng = DegreesToRadians(p2.Lng - p1.Lng);

        double sinHalfLat = Math.Sin(deltaLat / 2.0);
        double sinHalfLng = Math.Sin(deltaLng / 2.0);

        double a = sinHalfLat * sinHalfLat
                 + Math.Cos(lat1) * Math.Cos(lat2) * sinHalfLng * sinHalfLng;

        double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));

        return EarthRadiusMetres * c;
    }

    private static double DegreesToRadians(double degrees) =>
        degrees * Math.PI / 180.0;
}
