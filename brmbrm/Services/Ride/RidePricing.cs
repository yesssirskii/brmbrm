namespace BrmBrm.Services;

public static class RidePricing
{
    /// <summary>Joyride: price per hour × duration.</summary>
    public static decimal Calculate(decimal pricePerHour, int durationMinutes) =>
        Math.Round(pricePerHour * durationMinutes / 60m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Destination ride: driving distance in km, rounded to 0.1 km so the rider can check the sum.</summary>
    public static decimal DistanceKm(double distanceMeters) =>
        Math.Round((decimal)distanceMeters / 1000m, 1, MidpointRounding.AwayFromZero);

    /// <summary>Destination ride: price per km × km.</summary>
    public static decimal CalculateDistance(decimal pricePerKm, decimal distanceKm) =>
        Math.Round(pricePerKm * distanceKm, 2, MidpointRounding.AwayFromZero);

    /// <summary>How long a destination ride blocks the driver: the travel time rounded up to the slot grid.</summary>
    public static int RoundDuration(double travelSeconds, int stepMinutes)
    {
        var steps = (int)Math.Ceiling(travelSeconds / 60.0 / stepMinutes);
        return Math.Max(1, steps) * stepMinutes;
    }

    /// <summary>
    /// Splits a ride price into BrmBrm's commission and the driver's share. The fee is rounded to the cent and
    /// the driver gets the rest, so the two always add up to the price.
    /// </summary>
    public static (decimal PlatformFee, decimal DriverAmount) Split(decimal price, decimal commissionPercent)
    {
        var fee = Math.Round(price * commissionPercent / 100m, 2, MidpointRounding.AwayFromZero);
        return (fee, price - fee);
    }
}
