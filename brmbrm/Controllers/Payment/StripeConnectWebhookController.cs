using Microsoft.AspNetCore.RateLimiting;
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
/// Events: account.updated and capability.updated. Accounts created with Accounts v2 (all new ones) send
/// capability.updated when they become able to receive transfers, not always account.updated.
/// </summary>
[DisableRateLimiting] // signed by Stripe, and a refused event would arrive late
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

        // A test-mode endpoint pointed at this server (or the reverse) must never move rides or accounts.
        if (stripeEvent.Livemode != options.Value.IsLiveMode)
        {
            logger.LogWarning("Ignored a Stripe Connect webhook event {EventId} from the other mode (livemode {Livemode}).", stripeEvent.Id, stripeEvent.Livemode);
            return Ok();
        }

        var accountId = stripeEvent.Data.Object switch
        {
            Account account when stripeEvent.Type == "account.updated" => account.Id,
            Capability capability when stripeEvent.Type == "capability.updated" => capability.AccountId ?? stripeEvent.Account,
            _ => null,
        };
        if (accountId is not null)
            await payouts.SyncAccountAsync(accountId, ct);

        return Ok();
    }
}
