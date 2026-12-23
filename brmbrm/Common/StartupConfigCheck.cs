using Microsoft.Extensions.Hosting;

namespace BrmBrm.Common;

/// <summary>
/// Checks the configuration before the app starts. Every outside service quietly falls back to a fake or a
/// log when its key is missing, which is handy on Local but would be a disaster in production (a missing
/// Stripe key means every payment "succeeds" without money moving). So in Production a missing key stops
/// the app from starting, and in every environment a mixed-up pair of Stripe keys does too.
/// </summary>
public static class StartupConfigCheck
{
    public record Result(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

    public static Result Check(IConfiguration config, string environmentName)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var isProduction = string.Equals(environmentName, Environments.Production, StringComparison.OrdinalIgnoreCase);

        var stripe = config.GetSection(StripeOptions.SectionName).Get<StripeOptions>() ?? new StripeOptions();
        var secretIsLive = StripeOptions.KeyIsLive(stripe.SecretKey);
        var publishableIsLive = StripeOptions.KeyIsLive(stripe.PublishableKey);

        // Easy to do when pasting variables: a live secret key with a test publishable key, or the reverse.
        if (secretIsLive is not null && publishableIsLive is not null && secretIsLive != publishableIsLive)
            errors.Add("Stripe:SecretKey and Stripe:PublishableKey are from different modes (one live, one test).");

        if (secretIsLive == true && !isProduction)
            warnings.Add($"A live Stripe key is set in the {environmentName} environment: real cards will be charged.");

        if (!isProduction)
            return new Result(errors, warnings);

        void Require(string key)
        {
            if (string.IsNullOrWhiteSpace(config[key]))
                errors.Add($"{key} must be set in Production.");
        }

        Require("ConnectionStrings:Default");
        Require("Stripe:SecretKey");
        Require("Stripe:PublishableKey");
        Require("Stripe:WebhookSecret");
        Require("Stripe:ConnectWebhookSecret");
        if (secretIsLive == false)
            errors.Add("Stripe:SecretKey is a test key; Production needs live keys.");

        if (config.GetSection(ApnsOptions.SectionName).Get<ApnsOptions>() is not { IsConfigured: true })
            errors.Add("Apns:TeamId, Apns:KeyId and Apns:PrivateKey must be set in Production.");
        if (config.GetSection(AppleMapsOptions.SectionName).Get<AppleMapsOptions>() is not { IsConfigured: true })
            errors.Add("AppleMaps:TeamId, AppleMaps:KeyId and AppleMaps:PrivateKey must be set in Production.");

        Require("Email:ResendApiKey");
        var from = config["Email:From"] ?? "";
        if (from.Contains("resend.dev", StringComparison.OrdinalIgnoreCase))
            errors.Add("Email:From must be an address on BrmBrm's verified domain in Production, not resend.dev.");

        if (config.GetValue<bool>("Database:SeedDemoData"))
            errors.Add("Database:SeedDemoData must be off in Production.");
        if (string.IsNullOrWhiteSpace(config["Email:AlertTo"]))
            warnings.Add("Email:AlertTo is empty: failed refunds, failed payouts and disputes are only written to the log.");
        if (!config.GetValue("BackgroundJobs:Enabled", true))
            warnings.Add("BackgroundJobs:Enabled is off: rides won't expire or complete and drivers won't be paid.");

        return new Result(errors, warnings);
    }
}
