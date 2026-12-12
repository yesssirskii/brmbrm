namespace BrmBrm.Common;

/// <summary>How drivers are paid, bound from the "Payouts" config section.</summary>
public class PayoutOptions
{
    public const string SectionName = "Payouts";

    /// <summary>BrmBrm's share of every ride price, in percent. Stripe's card fee comes out of this share.</summary>
    public decimal CommissionPercent { get; set; } = 15;

    /// <summary>How long after a ride completes the driver's share is sent to them.</summary>
    public int TransferDelayMinutes { get; set; } = 15;
}
