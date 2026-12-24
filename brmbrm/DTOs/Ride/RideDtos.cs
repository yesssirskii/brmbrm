using System.ComponentModel.DataAnnotations;
using BrmBrm.Common;
using BrmBrm.Models;
using BrmBrm.Models.Enums;

namespace BrmBrm.DTOs;

public record CreateRideRequest(
    Guid CarId,
    DateTimeOffset StartsAt,
    int DurationMinutes,
    MeetingPointType MeetingPointType,
    [Range(-90, 90)] double? MeetingLatitude,
    [Range(-180, 180)] double? MeetingLongitude,
    [MaxLength(300)] string? MeetingAddress,
    [MaxLength(1000)] string? Note,
    // Destination rides: durationMinutes is ignored (the route decides it) and only
    // driverComesToRider / riderComesToDriver are allowed as the pickup.
    RideType Type = RideType.Joyride,
    [Range(-90, 90)] double? DestinationLatitude = null,
    [Range(-180, 180)] double? DestinationLongitude = null,
    [MaxLength(300)] string? DestinationAddress = null,
    // The price the rider saw. If it no longer matches, nothing is booked and the answer is 409 price_changed.
    decimal? ExpectedPrice = null);

/// <summary>
/// Price check for a destination ride before booking. The pickup is the rider's pin for driverComesToRider,
/// or the driver's base for riderComesToDriver.
/// </summary>
public record RideQuoteRequest(
    Guid CarId,
    MeetingPointType MeetingPointType,
    [Range(-90, 90)] double? PickupLatitude,
    [Range(-180, 180)] double? PickupLongitude,
    [Range(-90, 90)] double DestinationLatitude,
    [Range(-180, 180)] double DestinationLongitude);

/// <summary>
/// What a destination ride will cost. <see cref="DurationMinutes"/> is how long it blocks the driver
/// (the travel time rounded up to the slot grid): pass it to the slots endpoint.
/// </summary>
public record RideQuoteDto(
    decimal DistanceKm,
    int TravelMinutes,
    int DurationMinutes,
    decimal PricePerKm,
    decimal Price,
    string Currency,
    int FreeCancellationHours);

public record UpdateMeetingPointRequest(
    [Range(-90, 90)] double Latitude,
    [Range(-180, 180)] double Longitude,
    [MaxLength(300)] string? Address);

public record ReasonRequest([MaxLength(500)] string? Reason);

public record CreateReviewRequest([Range(1, 5)] int Rating, [MaxLength(1000)] string? Comment);

public enum RideListView
{
    /// <summary>Awaiting payment, requested, confirmed or in progress. Soonest first.</summary>
    Upcoming,
    /// <summary>Completed, declined, cancelled or expired. Most recent first.</summary>
    Past,
    /// <summary>Driver only: requests waiting for a confirm/decline. Most urgent first.</summary>
    Requests,
    /// <summary>
    /// Confirmed rides that were never started, so the system closed them and refunded the rider,
    /// in the last <c>Rides:TimedOutVisibleDays</c>. Most recent first. (They're in Past as well.)
    /// </summary>
    TimedOut
}

public record MeetingPointDto(MeetingPointType Type, double? Latitude, double? Longitude, string? Address);

public record DestinationDto(double Latitude, double Longitude, string? Address);

/// <summary>Where the driver's share of a ride stands.</summary>
public enum PayoutStatus
{
    /// <summary>The ride isn't finished yet (or not paid yet).</summary>
    NotDue,
    /// <summary>Will be sent at <see cref="EarningsDto.DueAt"/>.</summary>
    Scheduled,
    /// <summary>Due, but the driver has to finish setting up payouts first.</summary>
    WaitingForSetup,
    Sent,
    /// <summary>Nothing to pay: the ride was refunded, declined or expired.</summary>
    None
}

/// <summary>Driver only: how the ride price is split.</summary>
public record EarningsDto(decimal Price, decimal PlatformFee, decimal DriverAmount, string Currency, PayoutStatus PayoutStatus, DateTimeOffset? DueAt, DateTimeOffset? SentAt)
{
    public static EarningsDto? From(Ride r)
    {
        if (r.Payment is not { } p)
            return null;
        var status = p switch
        {
            { TransferId: not null } => PayoutStatus.Sent,
            { Status: PaymentStatus.Voided or PaymentStatus.Failed or PaymentStatus.Refunded or PaymentStatus.RefundPending } => PayoutStatus.None,
            { TransferDueAt: null } when Ride.FinishedStatuses.Contains(r.Status) => PayoutStatus.None,
            { TransferDueAt: null } => PayoutStatus.NotDue,
            _ when r.Driver.DriverProfile is { PayoutsEnabled: false } => PayoutStatus.WaitingForSetup,
            _ => PayoutStatus.Scheduled,
        };
        return new EarningsDto(p.Amount, p.PlatformFeeAmount, p.DriverAmount, p.Currency, status, p.TransferDueAt, p.TransferredAt);
    }
}

/// <summary>The other person on the ride. Phone number is only shared once the ride is confirmed.</summary>
public record RideParticipantDto(Guid Id, string DisplayName, string? AvatarUrl, double RatingAverage, int RatingCount, string? PhoneNumber);

/// <summary><see cref="ClientSecret"/> is only set right after booking, when a real payment provider needs the app to finish paying.</summary>
public record PaymentDto(PaymentStatus Status, decimal Amount, decimal RefundedAmount, string Currency, string? ClientSecret)
{
    // Installed apps can't read a status they don't know, so the internal ones never leave the API.
    public static PaymentDto From(Payment p, string? clientSecret) => p.Status switch
    {
        PaymentStatus.RefundPending => new(PaymentStatus.Refunded, p.Amount, p.Amount, p.Currency, clientSecret),
        PaymentStatus.Disputed => new(PaymentStatus.Captured, p.Amount, p.RefundedAmount, p.Currency, clientSecret),
        _ => new(p.Status, p.Amount, p.RefundedAmount, p.Currency, clientSecret),
    };
}

/// <summary>
/// Everything the app needs to show Stripe's payment sheet (cards and Apple Pay) for one ride.
/// The publishable key comes from here so it isn't built into the app.
/// </summary>
public record PaymentSheetDto(
    string ClientSecret,
    string PublishableKey,
    string MerchantDisplayName,
    string ApplePayMerchantId,
    string MerchantCountryCode,
    decimal Amount,
    string Currency);

public record ReviewDto(Guid Id, int Rating, string? Comment, string AuthorName, string? AuthorAvatarUrl, DateTimeOffset CreatedAt)
{
    public static ReviewDto From(Review r) =>
        new(r.Id, r.Rating, r.Comment, UserNames.Display(r.Author), r.Author.AvatarUrl, r.CreatedAt);
}

public record RideDto(
    Guid Id,
    RideStatus Status,
    RideType Type,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    int DurationMinutes,
    CarSummaryDto Car,
    RideParticipantDto Rider,
    RideParticipantDto Driver,
    MeetingPointDto MeetingPoint,
    DestinationDto? Destination,
    decimal? DistanceKm,
    decimal? PricePerKm,
    string? RiderNote,
    decimal Price,
    string Currency,
    // The rider gets a full refund when cancelling before this.
    DateTimeOffset FreeCancellationUntil,
    DateTimeOffset? RespondBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset? DeclinedAt,
    string? DeclineReason,
    DateTimeOffset? CancelledAt,
    bool? CancelledByMe,
    string? CancellationReason,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    PaymentDto? Payment,
    // Only for the ride's driver.
    EarningsDto? Earnings,
    bool CanReview,
    // The driver's time zone, where the ride happens. The app shows the ride's times in it.
    string? TimeZoneId)
{
    /// <summary>Needs Rider.RiderProfile, Driver.DriverProfile, Car.Photos, Payment and Reviews loaded.</summary>
    public static RideDto From(Ride r, Guid viewerId, int freeCancellationHours, string? clientSecret = null)
    {
        var sharePhone = r.Status is RideStatus.Confirmed or RideStatus.InProgress;
        return new RideDto(
            r.Id, r.Status, r.Type, r.StartsAt, r.EndsAt, r.DurationMinutes,
            CarSummaryDto.From(r.Car),
            new RideParticipantDto(r.Rider.Id, UserNames.Display(r.Rider), r.Rider.AvatarUrl,
                r.Rider.RiderProfile?.RatingAverage ?? 0, r.Rider.RiderProfile?.RatingCount ?? 0,
                sharePhone ? r.Rider.PhoneNumber : null),
            new RideParticipantDto(r.Driver.Id, UserNames.Display(r.Driver), r.Driver.AvatarUrl,
                r.Driver.DriverProfile?.RatingAverage ?? 0, r.Driver.DriverProfile?.RatingCount ?? 0,
                sharePhone ? r.Driver.PhoneNumber : null),
            new MeetingPointDto(r.MeetingPointType, r.MeetingLatitude, r.MeetingLongitude, r.MeetingAddress),
            r.DestinationLatitude is { } lat && r.DestinationLongitude is { } lng ? new DestinationDto(lat, lng, r.DestinationAddress) : null,
            r.DistanceKm, r.PricePerKm,
            r.RiderNote, r.Price, r.Currency, r.StartsAt.AddHours(-freeCancellationHours), r.RespondBy, r.CreatedAt, r.ConfirmedAt, r.DeclinedAt, r.DeclineReason,
            r.CancelledAt, r.CancelledById is null ? null : r.CancelledById == viewerId, r.CancellationReason,
            r.StartedAt, r.CompletedAt,
            r.Payment is null ? null : PaymentDto.From(r.Payment, clientSecret),
            r.DriverId == viewerId ? EarningsDto.From(r) : null,
            CanReview: r.Status == RideStatus.Completed && r.Reviews.All(rev => rev.AuthorId != viewerId),
            r.Driver.DriverProfile?.TimeZoneId);
    }
}
