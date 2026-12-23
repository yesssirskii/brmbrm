namespace BrmBrm.Interfaces;

/// <summary>
/// Result of starting a payment. With a real provider (Stripe) the payment usually isn't authorized
/// straight away: the app gets <see cref="ClientSecret"/>, completes payment with the Stripe SDK, and
/// a webhook (or the app asking us to check) tells us when it's authorized.
/// </summary>
public record PaymentAuthorizationResult(string ProviderPaymentId, bool Authorized, string? ClientSecret, string? FailureReason);

/// <summary>Where a payment stands at the provider.</summary>
public enum ProviderPaymentState
{
    /// <summary>The rider hasn't finished paying yet (or has to try again with another card).</summary>
    Pending,
    /// <summary>The money is held and can be captured.</summary>
    Authorized,
    Captured,
    Canceled,
}

/// <summary>Where a driver's payout account stands at the provider.</summary>
public record ConnectedAccountStatus(bool PayoutsEnabled, bool DetailsSubmitted);

/// <summary>
/// Hold money at booking, take it when the driver confirms, release or refund it otherwise.
/// Maps directly onto Stripe PaymentIntents with capture_method=manual.
/// Drivers are paid with Stripe Connect (Accounts v2 recipient accounts with the Express dashboard, separate charges and transfers): the rider's
/// money lands in BrmBrm's balance, and the driver's share is transferred to their account after the ride.
/// </summary>
public interface IPaymentProvider
{
    string Name { get; }
    Task<PaymentAuthorizationResult> AuthorizeAsync(Guid rideId, decimal amount, string currency, CancellationToken ct);

    /// <summary>
    /// Takes the held money. Returns the charge it created (what driver payouts are funded from), if any.
    /// Safe to repeat: money that was already taken counts as success.
    /// </summary>
    Task<string?> CaptureAsync(string providerPaymentId, CancellationToken ct);
    /// <summary>
    /// Releases the hold. Safe to repeat. Returns true when the money had already been taken, in which case it
    /// was refunded in full instead.
    /// </summary>
    Task<bool> VoidAsync(string providerPaymentId, CancellationToken ct);

    /// <summary>Refunds part or all of the charge. Safe to repeat: a charge that's already fully refunded counts as success.</summary>
    Task RefundAsync(string providerPaymentId, decimal amount, CancellationToken ct);

    /// <summary>Asks the provider where the payment stands, plus the last error the rider got, if any.</summary>
    Task<(ProviderPaymentState State, string? LastError)> GetStateAsync(string providerPaymentId, CancellationToken ct);

    /// <summary>What the app needs to show the payment sheet again, e.g. after it was closed. Null when not needed.</summary>
    Task<string?> GetClientSecretAsync(string providerPaymentId, CancellationToken ct);

    // ---- Driver payouts (Stripe Connect) ----

    /// <summary>Creates the driver's payout account. Returns its id.</summary>
    Task<string> CreateConnectedAccountAsync(Guid driverId, string email, CancellationToken ct);

    /// <summary>
    /// A one-time link to the provider's hosted onboarding (identity, bank account). Null when there's nothing
    /// to fill in (the fake provider), in which case the account is ready at once.
    /// </summary>
    Task<string?> CreateOnboardingLinkAsync(string accountId, string returnUrl, string refreshUrl, CancellationToken ct);

    /// <summary>A one-time link to the driver's own payouts dashboard (balance, bank payouts). Null when there's none.</summary>
    Task<string?> CreateDashboardLinkAsync(string accountId, CancellationToken ct);

    Task<ConnectedAccountStatus> GetAccountStatusAsync(string accountId, CancellationToken ct);

    /// <summary>Sends the driver's share of a ride to their account. Returns the transfer id. Safe to retry.</summary>
    Task<string> TransferAsync(Guid rideId, string accountId, decimal amount, string currency, string? chargeId, CancellationToken ct);
}
