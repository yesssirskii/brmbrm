namespace BrmBrm.Interfaces;

/// <summary>A driving route between two points.</summary>
public record DrivingRoute(double DistanceMeters, double TravelSeconds);

/// <summary>Driving distance and time between two points. Destination ride prices are based on it.</summary>
public interface IRouteService
{
    /// <summary>Null when no driving route exists (e.g. across the sea).</summary>
    Task<DrivingRoute?> GetDrivingRouteAsync(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, CancellationToken ct);
}
