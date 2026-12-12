using BrmBrm.Common;
using BrmBrm.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Stripe;

namespace BrmBrm.Controllers;

/// <summary>
/// Stripe Connect events about drivers' payout accounts. In the Stripe dashboard this is a separate webhook
/// endpoint that listens to "Connected accounts", with its own signing secret (Stripe__ConnectWebhookSecret).
/// Events: account.updated.
/// </summary>
[Route("api/payments/stripe/connect-webhook")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public class StripeConnectWebhookController(BrmBrm.Services.PayoutService payouts, IOptions<StripeOptions> options, ILogger<StripeConnectWebhookController> logger)
    : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        var secret = options.Value.ConnectWebhookSecret;
        if (string.IsNullOrWhiteSpace(secret))
            return NotFound();

        string? signature = Request.Headers["Stripe-Signature"];
        if (string.IsNullOrWhiteSpace(signature))
            return BadRequest();

        var json = await new StreamReader(Request.Body).ReadToEndAsync(ct);
        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(json, signature, secret, throwOnApiVersionMismatch: false);
        }
        catch (StripeException ex)
        {
            logger.LogWarning("Rejected a Stripe Connect webhook: {Message}", ex.Message);
            return BadRequest();
        }

        if (stripeEvent.Type == "account.updated" && stripeEvent.Data.Object is Account account)
            await payouts.SyncAccountAsync(account.Id, ct);

        return Ok();
    }
}
