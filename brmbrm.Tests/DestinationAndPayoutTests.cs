using System.Security.Cryptography;
using System.Text;
using BrmBrm.Common;
using BrmBrm.DTOs;
using BrmBrm.Models;
using BrmBrm.Models.Enums;
using BrmBrm.Services;

namespace BrmBrm.Tests;

public class DestinationAndPayoutTests
{
    [Theory]
    [InlineData(23_449, 23.4)]
    [InlineData(23_450, 23.5)] // rounds half away from zero
    [InlineData(999, 1.0)]
    public void Distance_is_rounded_to_a_tenth_of_a_km(double meters, double expectedKm)
    {
        Assert.Equal((decimal)expectedKm, RidePricing.DistanceKm(meters));
    }

    [Theory]
    [InlineData(2.00, 23.4, 46.80)]
    [InlineData(1.85, 12.3, 22.76)] // 22.755 rounds up
    public void Destination_price_is_price_per_km_times_km(decimal pricePerKm, decimal km, decimal expected)
    {
        Assert.Equal(expected, RidePricing.CalculateDistance(pricePerKm, km));
    }

    [Theory]
    [InlineData(60, 30)]        // a minute's drive still blocks one slot
    [InlineData(29 * 60, 30)]
    [InlineData(30 * 60, 30)]
    [InlineData(31 * 60, 60)]
    [InlineData(2.5 * 3600, 150)]
    public void Duration_is_travel_time_rounded_up_to_the_slot_grid(double seconds, int expectedMinutes)
    {
        Assert.Equal(expectedMinutes, RidePricing.RoundDuration(seconds, 30));
    }

    [Theory]
    [InlineData(100, 15, 15, 85)]
    [InlineData(46.80, 15, 7.02, 39.78)]
    [InlineData(0.99, 15, 0.15, 0.84)] // 0.1485 → 0.15; driver gets the rest
    public void Commission_and_driver_share_always_add_up_to_the_price(decimal price, decimal percent, decimal fee, decimal driver)
    {
        var (platformFee, driverAmount) = RidePricing.Split(price, percent);

        Assert.Equal(fee, platformFee);
        Assert.Equal(driver, driverAmount);
        Assert.Equal(price, platformFee + driverAmount);
    }

    [Fact]
    public async Task Fake_route_is_longer_than_a_straight_line()
    {
        // Zagreb → Split: ~260 km straight, so ~338 km by the fake road factor, at 60 km/h.
        var route = await new FakeRouteService().GetDrivingRouteAsync(45.8150, 15.9819, 43.5081, 16.4402, CancellationToken.None);

        Assert.NotNull(route);
        Assert.InRange(route.DistanceMeters / 1000, 330, 345);
        Assert.InRange(route.TravelSeconds / 3600, 5.5, 5.75);
    }

    [Fact]
    public void Es256_jwt_verifies_with_the_public_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();

        // Railway-style single line with escaped newlines.
        var jwt = Es256Jwt.Create("TEAM123456", "KEY1234567", pem.Replace("\n", "\\n"), DateTimeOffset.UnixEpoch.AddDays(1), TimeSpan.FromMinutes(30));

        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.Contains("\"kid\":\"KEY1234567\"", Encoding.UTF8.GetString(FromBase64Url(parts[0])));
        Assert.Contains("\"iss\":\"TEAM123456\"", Encoding.UTF8.GetString(FromBase64Url(parts[1])));
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), FromBase64Url(parts[2]), HashAlgorithmName.SHA256));
    }

    [Fact]
    public void Earnings_show_waiting_for_setup_when_the_driver_has_no_payout_account()
    {
        var ride = RideWithPayment(RideStatus.Completed, PaymentStatus.Captured, transferDueAt: DateTimeOffset.UtcNow, payoutsEnabled: false);

        Assert.Equal(PayoutStatus.WaitingForSetup, EarningsDto.From(ride)!.PayoutStatus);
    }

    [Theory]
    [InlineData(RideStatus.Confirmed, PaymentStatus.Captured, false, false, PayoutStatus.NotDue)]
    [InlineData(RideStatus.Completed, PaymentStatus.Captured, true, false, PayoutStatus.Scheduled)]
    [InlineData(RideStatus.Completed, PaymentStatus.Captured, true, true, PayoutStatus.Sent)]
    [InlineData(RideStatus.Cancelled, PaymentStatus.Refunded, false, false, PayoutStatus.None)]
    [InlineData(RideStatus.Declined, PaymentStatus.Voided, false, false, PayoutStatus.None)]
    public void Earnings_payout_status(RideStatus rideStatus, PaymentStatus paymentStatus, bool due, bool sent, PayoutStatus expected)
    {
        var ride = RideWithPayment(rideStatus, paymentStatus, due ? DateTimeOffset.UtcNow : null, payoutsEnabled: true);
        if (sent) ride.Payment!.TransferId = "tr_123";

        Assert.Equal(expected, EarningsDto.From(ride)!.PayoutStatus);
    }

    private static Ride RideWithPayment(RideStatus status, PaymentStatus paymentStatus, DateTimeOffset? transferDueAt, bool payoutsEnabled) => new()
    {
        Status = status,
        Driver = new User { DriverProfile = new DriverProfile { PayoutsEnabled = payoutsEnabled } },
        Payment = new Payment
        {
            Status = paymentStatus, Amount = 100, PlatformFeeAmount = 15, DriverAmount = 85, Currency = "EUR", TransferDueAt = transferDueAt,
        },
    };

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
