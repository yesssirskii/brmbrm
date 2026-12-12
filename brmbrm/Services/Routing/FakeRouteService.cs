using BrmBrm.Common;
using BrmBrm.Interfaces;

namespace BrmBrm.Services;

/// <summary>
/// Local stand-in when no Apple Maps key is configured: straight-line distance × 1.3 (roads aren't
/// straight) at an average 60 km/h. Good enough to try destination rides, never for real prices.
/// </summary>
public class FakeRouteService : IRouteService
{
    public const double RoadFactor = 1.3;
    public const double AverageKmh = 60;

    public Task<DrivingRoute?> GetDrivingRouteAsync(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, CancellationToken ct)
    {
        var km = Geo.DistanceKm(fromLatitude, fromLongitude, toLatitude, toLongitude) * RoadFactor;
        return Task.FromResult<DrivingRoute?>(new DrivingRoute(km * 1000, km / AverageKmh * 3600));
    }
}
