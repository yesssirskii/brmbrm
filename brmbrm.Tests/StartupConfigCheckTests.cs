using BrmBrm.Common;
using Microsoft.Extensions.Configuration;

namespace BrmBrm.Tests;

public class StartupConfigCheckTests
{
    // A complete, valid production configuration; each test removes or changes one value.
    private static Dictionary<string, string?> ProductionSettings() => new()
    {
        ["ConnectionStrings:Default"] = "Host=db;Database=brmbrm",
        ["Stripe:SecretKey"] = "sk_live_abc",
        ["Stripe:PublishableKey"] = "pk_live_abc",
        ["Stripe:WebhookSecret"] = "whsec_a",
        ["Stripe:ConnectWebhookSecret"] = "whsec_b",
        ["Apns:TeamId"] = "T", ["Apns:KeyId"] = "K", ["Apns:PrivateKey"] = "P",
        ["AppleMaps:TeamId"] = "T", ["AppleMaps:KeyId"] = "K", ["AppleMaps:PrivateKey"] = "P",
        ["Email:ResendApiKey"] = "re_abc",
        ["Email:From"] = "BrmBrm <hello@brmbrmapp.com>",
        ["Email:AlertTo"] = "team@example.test",
    };

    private static StartupConfigCheck.Result Check(Dictionary<string, string?> settings, string environment = "Production") =>
        StartupConfigCheck.Check(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), environment);

    [Fact]
    public void A_complete_production_config_passes()
    {
        var result = Check(ProductionSettings());
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("Stripe:SecretKey")]
    [InlineData("Stripe:WebhookSecret")]
    [InlineData("Stripe:ConnectWebhookSecret")]
    [InlineData("Apns:PrivateKey")]
    [InlineData("AppleMaps:KeyId")]
    [InlineData("Email:ResendApiKey")]
    [InlineData("ConnectionStrings:Default")]
    public void Production_fails_without_a_required_key(string key)
    {
        var settings = ProductionSettings();
        settings.Remove(key);
        Assert.NotEmpty(Check(settings).Errors);
    }

    [Fact]
    public void Production_fails_on_test_stripe_keys()
    {
        var settings = ProductionSettings();
        settings["Stripe:SecretKey"] = "sk_test_abc";
        settings["Stripe:PublishableKey"] = "pk_test_abc";
        Assert.Contains(Check(settings).Errors, e => e.Contains("test key"));
    }

    [Fact]
    public void Production_fails_on_the_resend_dev_sender_and_demo_data()
    {
        var settings = ProductionSettings();
        settings["Email:From"] = "BrmBrm <onboarding@resend.dev>";
        settings["Database:SeedDemoData"] = "true";
        Assert.Equal(2, Check(settings).Errors.Count);
    }

    [Theory]
    [InlineData("sk_live_abc", "pk_test_abc")]
    [InlineData("rk_test_abc", "pk_live_abc")]
    public void Mixed_stripe_modes_fail_in_any_environment(string secret, string publishable)
    {
        var settings = new Dictionary<string, string?> { ["Stripe:SecretKey"] = secret, ["Stripe:PublishableKey"] = publishable };
        Assert.Contains(Check(settings, "Dev").Errors, e => e.Contains("different modes"));
    }

    [Fact]
    public void Dev_and_local_may_run_on_fallbacks()
    {
        Assert.Empty(Check(new Dictionary<string, string?>(), "Dev").Errors);
        Assert.Empty(Check(new Dictionary<string, string?>(), "Development").Errors);
    }

    [Fact]
    public void A_live_key_outside_production_is_a_warning()
    {
        var settings = new Dictionary<string, string?> { ["Stripe:SecretKey"] = "sk_live_abc", ["Stripe:PublishableKey"] = "pk_live_abc" };
        var result = Check(settings, "Dev");
        Assert.Empty(result.Errors);
        Assert.Single(result.Warnings);
    }

    [Theory]
    [InlineData("sk_live_abc", true)]
    [InlineData("rk_live_abc", true)]
    [InlineData("pk_test_abc", false)]
    [InlineData("whatever", null)]
    [InlineData(null, null)]
    public void Stripe_key_mode_is_read_from_its_prefix(string? key, bool? expected)
    {
        Assert.Equal(expected, StripeOptions.KeyIsLive(key));
    }
}
