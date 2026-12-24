using BrmBrm.Common;
using BrmBrm.Interfaces;
using Microsoft.Extensions.Options;
using Stripe;

namespace BrmBrm.Services;

/// <summary>
/// Stripe PaymentIntents with capture_method=manual:
/// booking creates the intent (the app pays it with the payment sheet, which holds the money),
/// the driver confirming captures it, and a ride that doesn't happen cancels or refunds it.
/// Card holds last about 7 days, which is plenty: drivers answer within 24 hours.
/// </summary>
public class StripePaymentProvider(IStripeClient stripe, IOptions<StripeOptions> options, ILogger<StripePaymentProvider> logger)
    : IPaymentProvider
{
    public string Name => "stripe";

    /// <summary>Stripe's error code when a payment isn't in a state that allows the call, e.g. capturing it twice.</summary>
    private const string UnexpectedState = "payment_intent_unexpected_state";

    private readonly PaymentIntentService _intents = new(stripe);
    private readonly RefundService _refunds = new(stripe);
    private readonly Stripe.AccountService _accounts = new(stripe);
    // Drivers' payout accounts are created and onboarded with Accounts v2: Stripe blocks v1 account creation
    // for new Connect platforms. The v1 calls below (status, login links, transfers) work with v2 accounts too.
    private readonly Stripe.V2.Core.AccountService _accountsV2 = V2(stripe).Core.Accounts;
    private readonly Stripe.V2.Core.AccountLinkService _accountLinksV2 = V2(stripe).Core.AccountLinks;
    private readonly AccountLoginLinkService _loginLinks = new(stripe);
    private readonly TransferService _transfers = new(stripe);

    public async Task<PaymentAuthorizationResult> AuthorizeAsync(Guid rideId, decimal amount, string currency, CancellationToken ct)
    {
        var intent = await _intents.CreateAsync(new PaymentIntentCreateOptions
        {
            Amount = ToMinorUnits(amount),
            Currency = currency.ToLowerInvariant(),
            CaptureMethod = "manual",
            // Cards and Apple Pay; no payment methods that send the rider off to another website.
            AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions { Enabled = true, AllowRedirects = "never" },
            Description = $"{options.Value.MerchantDisplayName} ride",
            Metadata = new Dictionary<string, string> { ["ride_id"] = rideId.ToString() },
            // Ties the charge to the driver's payout for this ride in the Stripe dashboard.
            TransferGroup = TransferGroup(rideId),
        }, new RequestOptions { IdempotencyKey = $"ride-{rideId}-authorize" }, ct);

        logger.LogInformation("Stripe payment {PaymentId} created for ride {RideId}", intent.Id, rideId);
        return new PaymentAuthorizationResult(intent.Id, Authorized: false, intent.ClientSecret, FailureReason: null);
    }

    public async Task<string?> CaptureAsync(string providerPaymentId, CancellationToken ct)
    {
        if (IsFake(providerPaymentId)) return null;
        PaymentIntent intent;
        try
        {
            intent = await _intents.CaptureAsync(providerPaymentId, cancellationToken: ct);
        }
        catch (StripeException ex) when (ex.StripeError?.Code == UnexpectedState)
        {
            intent = await _intents.GetAsync(providerPaymentId, cancellationToken: ct);
            if (intent.Status == "canceled")
                throw ApiException.Conflict("The rider's payment is no longer held, so this ride can't be confirmed.", "payment_not_held");
            // Taken by an earlier try whose answer never reached us.
            if (intent.Status != "succeeded")
                throw;
        }
        logger.LogInformation("Stripe payment {PaymentId} captured", providerPaymentId);
        return intent.LatestChargeId;
    }

    public async Task<bool> VoidAsync(string providerPaymentId, CancellationToken ct)
    {
        if (IsFake(providerPaymentId)) return false;
        try
        {
            await _intents.CancelAsync(providerPaymentId, cancellationToken: ct);
            logger.LogInformation("Stripe payment {PaymentId} canceled", providerPaymentId);
            return false;
        }
        catch (StripeException ex) when (ex.StripeError?.Code == UnexpectedState)
        {
            var intent = await _intents.GetAsync(providerPaymentId, cancellationToken: ct);
            switch (intent.Status)
            {
                case "canceled":
                    return false; // Already released, e.g. a retry after a timeout.
                case "succeeded":
                    await RefundAsync(providerPaymentId, intent.Amount / 100m, ct);
                    return true;
                default:
                    throw;
            }
        }
    }

    public async Task RefundAsync(string providerPaymentId, decimal amount, CancellationToken ct)
    {
        if (IsFake(providerPaymentId)) return;
        try
        {
            await _refunds.CreateAsync(new RefundCreateOptions
            {
                PaymentIntent = providerPaymentId,
                Amount = ToMinorUnits(amount),
            }, new RequestOptions { IdempotencyKey = $"{providerPaymentId}-refund-{ToMinorUnits(amount)}" }, ct);
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "charge_already_refunded")
        {
            // Refunded by an earlier try (Stripe forgets idempotency keys after a day) or in the dashboard.
        }
        logger.LogInformation("Stripe payment {PaymentId} refunded {Amount}", providerPaymentId, amount);
    }

    public async Task<(ProviderPaymentState State, string? LastError)> GetStateAsync(string providerPaymentId, CancellationToken ct)
    {
        if (IsFake(providerPaymentId)) return (ProviderPaymentState.Authorized, null);
        var intent = await _intents.GetAsync(providerPaymentId, cancellationToken: ct);
        var state = intent.Status switch
        {
            "requires_capture" => ProviderPaymentState.Authorized,
            "succeeded" => ProviderPaymentState.Captured,
            "canceled" => ProviderPaymentState.Canceled,
            _ => ProviderPaymentState.Pending, // requires_payment_method, requires_action, processing…
        };
        return (state, intent.LastPaymentError?.Message);
    }

    public async Task<string?> GetClientSecretAsync(string providerPaymentId, CancellationToken ct) =>
        IsFake(providerPaymentId) ? null : (await _intents.GetAsync(providerPaymentId, cancellationToken: ct)).ClientSecret;

    /// <summary>
    /// A "recipient" account (Accounts v2): it can receive transfers from BrmBrm's balance and pay them out to the
    /// driver's bank, nothing more. Express dashboard, so drivers see their balance and payouts. BrmBrm pays Stripe's
    /// fees and is liable for losses, which the Express dashboard requires.
    /// </summary>
    public async Task<string> CreateConnectedAccountAsync(Guid driverId, string email, CancellationToken ct)
    {
        var account = await _accountsV2.CreateAsync(new Stripe.V2.Core.AccountCreateOptions
        {
            ContactEmail = email,
            Dashboard = "express",
            Identity = new Stripe.V2.Core.AccountCreateIdentityOptions
            {
                Country = options.Value.MerchantCountryCode.ToLowerInvariant(),
                EntityType = "individual",
            },
            Configuration = new Stripe.V2.Core.AccountCreateConfigurationOptions
            {
                Recipient = new Stripe.V2.Core.AccountCreateConfigurationRecipientOptions
                {
                    Capabilities = new Stripe.V2.Core.AccountCreateConfigurationRecipientCapabilitiesOptions
                    {
                        StripeBalance = new Stripe.V2.Core.AccountCreateConfigurationRecipientCapabilitiesStripeBalanceOptions
                        {
                            StripeTransfers = new Stripe.V2.Core.AccountCreateConfigurationRecipientCapabilitiesStripeBalanceStripeTransfersOptions
                            {
                                Requested = true,
                            },
                        },
                    },
                },
            },
            Defaults = new Stripe.V2.Core.AccountCreateDefaultsOptions
            {
                Currency = "eur",
                Responsibilities = new Stripe.V2.Core.AccountCreateDefaultsResponsibilitiesOptions
                {
                    FeesCollector = "application",
                    LossesCollector = "application",
                },
            },
            Metadata = new Dictionary<string, string> { ["driver_id"] = driverId.ToString() },
        }, new RequestOptions { IdempotencyKey = $"driver-{driverId}-account-v2" }, ct);
        logger.LogInformation("Stripe account {AccountId} created for driver {DriverId}", account.Id, driverId);
        return account.Id;
    }

    public async Task<string?> CreateOnboardingLinkAsync(string accountId, string returnUrl, string refreshUrl, CancellationToken ct)
    {
        var link = await _accountLinksV2.CreateAsync(new Stripe.V2.Core.AccountLinkCreateOptions
        {
            Account = accountId,
            UseCase = new Stripe.V2.Core.AccountLinkCreateUseCaseOptions
            {
                Type = "account_onboarding",
                AccountOnboarding = new Stripe.V2.Core.AccountLinkCreateUseCaseAccountOnboardingOptions
                {
                    ReturnUrl = returnUrl,
                    RefreshUrl = refreshUrl,
                },
            },
        }, cancellationToken: ct);
        return link.Url;
    }

    public async Task<string?> CreateDashboardLinkAsync(string accountId, CancellationToken ct) =>
        (await _loginLinks.CreateAsync(accountId, cancellationToken: ct)).Url;

    public async Task<ConnectedAccountStatus> GetAccountStatusAsync(string accountId, CancellationToken ct)
    {
        var account = await _accounts.GetAsync(accountId, cancellationToken: ct);
        return new ConnectedAccountStatus(account.PayoutsEnabled, account.DetailsSubmitted);
    }

    public async Task<string> TransferAsync(Guid rideId, string accountId, decimal amount, string currency, string? chargeId, CancellationToken ct)
    {
        var transfer = await _transfers.CreateAsync(new TransferCreateOptions
        {
            Amount = ToMinorUnits(amount),
            Currency = currency.ToLowerInvariant(),
            Destination = accountId,
            // Funds the transfer from this ride's charge, so it works before the charge's money is available.
            SourceTransaction = chargeId,
            TransferGroup = TransferGroup(rideId),
            Description = $"{options.Value.MerchantDisplayName} ride payout",
            Metadata = new Dictionary<string, string> { ["ride_id"] = rideId.ToString() },
        }, new RequestOptions { IdempotencyKey = $"ride-{rideId}-transfer" }, ct);
        logger.LogInformation("Stripe transfer {TransferId} of {Amount} to {AccountId} for ride {RideId}", transfer.Id, amount, accountId, rideId);
        return transfer.Id;
    }

    /// <summary>The v2 services are only reachable from the concrete client (Program.cs registers a <see cref="StripeClient"/>).</summary>
    private static Stripe.V2Services V2(IStripeClient stripe) =>
        stripe is StripeClient client ? client.V2 : throw new InvalidOperationException("Stripe Accounts v2 needs a StripeClient.");

    private static string TransferGroup(Guid rideId) => $"ride-{rideId}";

    /// <summary>
    /// Bookings made before Stripe was switched on were paid with <see cref="FakePaymentProvider"/>.
    /// That money never existed at Stripe, so capturing, releasing or refunding it simply succeeds.
    /// </summary>
    private static bool IsFake(string providerPaymentId) => providerPaymentId.StartsWith("fake_", StringComparison.Ordinal);

    /// <summary>12.50 EUR → 1250 cents. BrmBrm only uses two-decimal currencies (EUR).</summary>
    private static long ToMinorUnits(decimal amount) => (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
}
