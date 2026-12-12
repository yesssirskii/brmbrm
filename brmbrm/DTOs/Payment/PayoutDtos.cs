using BrmBrm.Models.Enums;

namespace BrmBrm.DTOs;

/// <summary>The driver's payouts screen: whether payouts are set up, and their recent earnings.</summary>
public record DriverPayoutsDto(
    // The driver has started setup (a payout account exists).
    bool HasAccount,
    // Stripe can send money to the driver's bank. Until then payouts wait.
    bool PayoutsEnabled,
    // There's no payouts dashboard to open (local fake payments).
    bool HasDashboard,
    decimal CommissionPercent,
    // Due or scheduled but not sent yet.
    decimal PendingAmount,
    decimal PaidAmount,
    string Currency,
    IReadOnlyList<PayoutItemDto> Items);

public record PayoutItemDto(
    Guid RideId,
    RideType RideType,
    DateTimeOffset StartsAt,
    string CarName,
    decimal Price,
    decimal PlatformFee,
    decimal DriverAmount,
    string Currency,
    PayoutStatus Status,
    DateTimeOffset? DueAt,
    DateTimeOffset? SentAt);

/// <summary>
/// Where to send the driver to set up payouts. When <see cref="Url"/> is null nothing needs filling in
/// (local fake payments) and <see cref="Payouts"/> already shows the account as ready.
/// </summary>
public record PayoutLinkDto(string? Url, DriverPayoutsDto Payouts);
