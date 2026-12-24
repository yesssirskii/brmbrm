using System.Security.Cryptography;
using System.Text;
using BrmBrm.Common;
using BrmBrm.Controllers;
using BrmBrm.Models.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BrmBrm.Tests;

/// <summary>Signed events, as Stripe sends them, through the real webhook controller.</summary>
public class StripeWebhookTests
{
    private const string Secret = "stub-signing-secret";

    private static async Task<IActionResult> SendAsync(TestWorld w, string type, string dataObject)
    {
        var json = $$"""
            {"id":"evt_1","object":"event","api_version":"{{Stripe.StripeConfiguration.ApiVersion}}","type":"{{type}}","livemode":false,
             "created":1,"pending_webhooks":1,"request":{"id":null,"idempotency_key":null},"data":{"object":{{dataObject}} } }
            """;
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"{time}.{json}")));
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        http.Request.Headers["Stripe-Signature"] = $"t={time},v1={signature}";
        var controller = new StripeWebhookController(w.New().Rides,
            Options.Create(new StripeOptions { SecretKey = "sk_test_stub", WebhookSecret = Secret }), NullLogger<StripeWebhookController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
        return await controller.Receive(default);
    }

    [DatabaseFact]
    public async Task Dashboard_refund_is_recorded()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(6);
        var payment = w.Stripe.Intents[^1].Id;
        Assert.IsType<OkResult>(await SendAsync(w, "charge.refunded",
            $$"""{"id":"ch_1","object":"charge","payment_intent":"{{payment}}","amount":10000,"amount_refunded":10000,"refunded":true}"""));
        Assert.Equal(PaymentStatus.Refunded, (await w.RideAsync(id)).Payment!.Status);
    }

    [DatabaseFact]
    public async Task Dispute_is_recorded_and_released_when_won()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(6);
        var payment = w.Stripe.Intents[^1].Id;
        string Dispute(string status) => $$"""{"id":"dp_1","object":"dispute","payment_intent":"{{payment}}","status":"{{status}}"}""";
        Assert.IsType<OkResult>(await SendAsync(w, "charge.dispute.created", Dispute("needs_response")));
        Assert.Equal(PaymentStatus.Disputed, (await w.RideAsync(id)).Payment!.Status);
        Assert.IsType<OkResult>(await SendAsync(w, "charge.dispute.closed", Dispute("won")));
        Assert.Equal(PaymentStatus.Captured, (await w.RideAsync(id)).Payment!.Status);
    }
}
