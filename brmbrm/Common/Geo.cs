namespace BrmBrm.Common;

public static class Geo
{
    /// <summary>
    /// A coordinate rounded to about a kilometre. Anything riders see about where a driver starts from must be
    /// based on this: a few exact distances are enough to work out an address.
    /// </summary>
    public static double Approximate(double coordinate) => Math.Round(coordinate, 2);

    private const double EarthRadiusKm = 6371.0;

    /// <summary>Great-circle distance between two points in kilometres (haversine formula).</summary>
    public static double DistanceKm(double lat1, double lng1, double lat2, double lng2)
    {
        var dLat = ToRadians(lat2 - lat1);
        var dLng = ToRadians(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return EarthRadiusKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    /// <summary>
    /// A lat/lng rectangle that contains the circle of the given radius. Used to cheaply narrow down
    /// candidates in SQL before computing exact distances.
    /// </summary>
    public static (double MinLat, double MaxLat, double MinLng, double MaxLng) BoundingBox(double lat, double lng, double radiusKm)
    {
        var latDelta = radiusKm / 111.32;
        var lngDelta = radiusKm / (111.32 * Math.Max(Math.Cos(ToRadians(lat)), 0.01));
        return (lat - latDelta, lat + latDelta, lng - lngDelta, lng + lngDelta);
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180.0;
}
