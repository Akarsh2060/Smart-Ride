namespace SmartRide.Services;

public interface IRouteDeviationService
{
    /// <summary>
    /// Returns the shortest distance in metres from driverPos to the
    /// line segment defined by segmentStart → segmentEnd.
    /// Uses the Haversine formula for all great-circle distances.
    /// If the driver's projection onto the segment falls outside [0,1],
    /// returns the distance to the nearest endpoint.
    /// </summary>
    double PointToSegmentMetres(
        (double Lat, double Lng) driverPos,
        (double Lat, double Lng) segmentStart,
        (double Lat, double Lng) segmentEnd);

    /// <summary>
    /// Returns true when the driver is more than the configured threshold
    /// (default 500 m) away from the segment.
    /// </summary>
    bool IsDeviation(
        (double Lat, double Lng) driverPos,
        (double Lat, double Lng) segmentStart,
        (double Lat, double Lng) segmentEnd);
}
