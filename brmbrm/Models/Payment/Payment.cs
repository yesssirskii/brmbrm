using BrmBrm.Models.Enums;

namespace BrmBrm.Models;

/// <summary>
/// One payment per ride. Money is authorized (held) when the rider books, captured when the
/// driver confirms, and voided/refunded if the ride doesn't happen.
/// </summary>
public class Payment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid RideId { get; set; }
    public Ride Ride { get; set; } = null!;

    /// <summary>"fake" for now, later e.g. "stripe".</summary>
    public string Provider { get; set; } = null!;
    public string? ProviderPaymentId { get; set; }

    public decimal Amount { get; set; }
    public decimal RefundedAmount { get; set; }
    public string Currency { get; set; } = "EUR";
    public PaymentStatus Status { get; set; }
    public string? FailureReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? AuthorizedAt { get; set; }
    public DateTimeOffset? CapturedAt { get; set; }
    public DateTimeOffset? RefundedAt { get; set; }

    /// <summary>The Stripe charge created by the capture; payouts to the driver are funded from it.</summary>
    public string? ChargeId { get; set; }

    /// <summary>BrmBrm's commission and the driver's share of <see cref="Amount"/>, fixed at booking.</summary>
    public decimal PlatformFeeAmount { get; set; }
    public decimal DriverAmount { get; set; }

    /// <summary>When the driver's share should be sent. Set when the ride completes (or is cancelled late by the rider).</summary>
    public DateTimeOffset? TransferDueAt { get; set; }
    public string? TransferId { get; set; }
    public DateTimeOffset? TransferredAt { get; set; }
    public string? TransferFailureReason { get; set; }
}
