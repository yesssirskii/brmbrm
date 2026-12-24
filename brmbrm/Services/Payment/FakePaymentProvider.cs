using BrmBrm.Interfaces;

namespace BrmBrm.Services;

/// <summary>Local stand-in when no Stripe key is set: every payment succeeds instantly and payout accounts are ready at once.</summary>
public class FakePaymentProvider(ILogger<FakePaymentProvider> logger) : IPaymentProvider
{
    public string Name => "fake";

    public Task<PaymentAuthorizationResult> AuthorizeAsync(Guid rideId, decimal amount, string currency, CancellationToken ct)
    {
        var id = $"fake_{Guid.NewGuid():N}";
        logger.LogInformation("Fake payment {PaymentId}: authorized {Amount} {Currency} for ride {RideId}", id, amount, currency, rideId);
        return Task.FromResult(new PaymentAuthorizationResult(id, Authorized: true, ClientSecret: null, FailureReason: null));
    }

    public Task<string?> CaptureAsync(string providerPaymentId, CancellationToken ct)
    {
        logger.LogInformation("Fake payment {PaymentId}: captured", providerPaymentId);
        return Task.FromResult<string?>(null);
    }

    public Task<bool> VoidAsync(string providerPaymentId, CancellationToken ct)
    {
        logger.LogInformation("Fake payment {PaymentId}: voided", providerPaymentId);
        return Task.FromResult(false);
    }

    public Task RefundAsync(string providerPaymentId, decimal amount, CancellationToken ct)
    {
        logger.LogInformation("Fake payment {PaymentId}: refunded {Amount}", providerPaymentId, amount);
        return Task.CompletedTask;
    }

    // Fake payments are authorized at once, so there's never anything left for the app to do.
    public Task<(ProviderPaymentState State, string? LastError)> GetStateAsync(string providerPaymentId, CancellationToken ct) =>
        Task.FromResult((ProviderPaymentState.Authorized, (string?)null));

    public Task<string?> GetClientSecretAsync(string providerPaymentId, CancellationToken ct) => Task.FromResult<string?>(null);

    // Fake payout accounts are ready at once: no onboarding, no dashboard.
    public Task<string> CreateConnectedAccountAsync(Guid driverId, string email, CancellationToken ct) =>
        Task.FromResult($"acct_fake_{driverId:N}");

    public Task<string?> CreateOnboardingLinkAsync(string accountId, string returnUrl, string refreshUrl, CancellationToken ct) =>
        Task.FromResult<string?>(null);

    public Task<string?> CreateDashboardLinkAsync(string accountId, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task<ConnectedAccountStatus> GetAccountStatusAsync(string accountId, CancellationToken ct) =>
        Task.FromResult(new ConnectedAccountStatus(PayoutsEnabled: true, DetailsSubmitted: true));

    public Task<string> TransferAsync(Guid rideId, string accountId, decimal amount, string currency, string? chargeId, CancellationToken ct)
    {
        var id = $"tr_fake_{Guid.NewGuid():N}";
        logger.LogInformation("Fake transfer {TransferId}: {Amount} {Currency} to {AccountId} for ride {RideId}", id, amount, currency, accountId, rideId);
        return Task.FromResult(id);
    }
}
