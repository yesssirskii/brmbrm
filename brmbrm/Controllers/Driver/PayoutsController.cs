using BrmBrm.Common;
using BrmBrm.DTOs;
using BrmBrm.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BrmBrm.Controllers;

/// <summary>Driver payouts: setting up the Stripe payout account and seeing what was paid.</summary>
[Route("api/drivers/me/payouts")]
[Authorize(Policy = Policies.Driver)]
public class PayoutsController(PayoutService payouts) : ApiControllerBase
{
    /// <summary>Whether payouts are set up, plus recent payouts (scheduled, waiting and sent).</summary>
    [HttpGet]
    public Task<DriverPayoutsDto> Get(CancellationToken ct) => payouts.GetAsync(CurrentUserId, ct);

    /// <summary>
    /// A link to Stripe's hosted payout setup. Open it in a web session; when the driver is done (or the link
    /// expires) Stripe sends them to <c>brmbrm://payouts</c>, and the app reloads <see cref="Get"/>.
    /// </summary>
    [HttpPost("onboarding-link")]
    public Task<PayoutLinkDto> OnboardingLink(CancellationToken ct) =>
        payouts.CreateOnboardingLinkAsync(CurrentUserId,
            Url.ActionLink(nameof(StripeReturnController.Return), "StripeReturn")!,
            Url.ActionLink(nameof(StripeReturnController.Refresh), "StripeReturn")!, ct);

    /// <summary>A one-time link to the driver's Stripe Express dashboard (balance, bank payouts, tax info).</summary>
    [HttpPost("dashboard-link")]
    public async Task<PayoutLinkDto> DashboardLink(CancellationToken ct) =>
        new(await payouts.CreateDashboardLinkAsync(CurrentUserId, ct), await payouts.GetAsync(CurrentUserId, ct));
}

/// <summary>
/// Where Stripe's hosted payout setup sends the driver back to. Stripe needs https URLs, so these bounce
/// to the app's own URL scheme, which closes the in-app web session.
/// </summary>
[Route("api/payouts/stripe")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public class StripeReturnController : ControllerBase
{
    [HttpGet("return")]
    public IActionResult Return() => Redirect("brmbrm://payouts?result=done");

    /// <summary>The link expired or was already used: the app asks for a new one.</summary>
    [HttpGet("refresh")]
    public IActionResult Refresh() => Redirect("brmbrm://payouts?result=refresh");
}
