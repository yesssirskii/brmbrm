using System.Globalization;
using BrmBrm.Common;
using BrmBrm.Data;
using BrmBrm.DTOs;
using BrmBrm.Interfaces;
using BrmBrm.Models;
using BrmBrm.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// Paying drivers (Stripe Connect recipient accounts with the Express dashboard, separate charges and transfers):
/// <list type="number">
/// <item>The driver sets up a payout account once, on Stripe's hosted onboarding (identity and bank account).</item>
/// <item>The rider's payment is captured into BrmBrm's balance when the driver confirms, as before.</item>
/// <item>When the ride completes (or the rider cancels too late for a refund), <see cref="RideService"/> sets
/// <see cref="Payment.TransferDueAt"/>. Once it's due, <see cref="ProcessDueTransfersAsync"/> transfers the
/// driver's share to their account; BrmBrm's commission stays behind. Stripe then pays the driver's bank.</item>
/// </list>
/// A payout for a driver who hasn't finished setup waits until they have.
/// </summary>
public class PayoutService(
    AppDbContext db,
    IPaymentProvider payments,
    NotificationService notifications,
    AlertService alerts,
    IOptions<PayoutOptions> payoutOptions,
    TimeProvider clock,
    ILogger<PayoutService> logger)
{
    private readonly PayoutOptions _options = payoutOptions.Value;

    public async Task<DriverPayoutsDto> GetAsync(Guid driverId, CancellationToken ct)
    {
        var profile = await LoadProfileAsync(driverId, ct);
        if (profile.StripeAccountId is not null && !profile.PayoutsEnabled)
        {
            // Back from onboarding before the webhook arrived (or running without webhooks locally): ask Stripe.
            await RefreshStatusAsync(profile, ct);
            await db.SaveChangesAsync(ct);
        }
        return await BuildAsync(profile, ct);
    }

    /// <summary>Starts or continues payout setup. Creates the payout account the first time.</summary>
    public async Task<PayoutLinkDto> CreateOnboardingLinkAsync(Guid driverId, string returnUrl, string refreshUrl, CancellationToken ct)
    {
        var profile = await LoadProfileAsync(driverId, ct);
        if (profile.StripeAccountId is null)
        {
            profile.StripeAccountId = await payments.CreateConnectedAccountAsync(driverId, profile.User.Email, ct);
            profile.PayoutsUpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        var url = await payments.CreateOnboardingLinkAsync(profile.StripeAccountId, returnUrl, refreshUrl, ct);
        if (url is null)
        {
            await RefreshStatusAsync(profile, ct);
            await db.SaveChangesAsync(ct);
        }
        return new PayoutLinkDto(url, await BuildAsync(profile, ct));
    }

    public async Task<string> CreateDashboardLinkAsync(Guid driverId, CancellationToken ct)
    {
        var profile = await LoadProfileAsync(driverId, ct);
        if (profile.StripeAccountId is null || !profile.PayoutsEnabled)
            throw ApiException.Conflict("Finish setting up payouts first.", "payouts_not_set_up");
        return await payments.CreateDashboardLinkAsync(profile.StripeAccountId, ct)
               ?? throw ApiException.Conflict("There's no payouts dashboard in this environment.", "no_dashboard");
    }

    /// <summary>The Connect webhook's way in: Stripe says a payout account changed.</summary>
    public async Task SyncAccountAsync(string accountId, CancellationToken ct)
    {
        var profile = await db.DriverProfiles.FirstOrDefaultAsync(p => p.StripeAccountId == accountId, ct);
        if (profile is null)
        {
            logger.LogWarning("Connect webhook for unknown account {AccountId}", accountId);
            return;
        }
        await RefreshStatusAsync(profile, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Called every minute by <see cref="RideExpiryWorker"/>: sends the driver's share of every ride whose
    /// payout is due, and tells drivers without a ready payout account that money is waiting for them.
    /// </summary>
    public async Task<int> ProcessDueTransfersAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.Payments
            .Include(p => p.Ride).ThenInclude(r => r.Car)
            .Include(p => p.Ride).ThenInclude(r => r.Driver).ThenInclude(u => u.DriverProfile)
            .Where(p => p.Status == PaymentStatus.Captured && p.TransferId == null && p.TransferDueAt <= now
                        && p.Ride.Driver.DriverProfile!.PayoutsEnabled
                        // A banned driver's money waits for a person to decide.
                        && p.Ride.Driver.BannedAt == null)
            .OrderBy(p => p.TransferDueAt)
            .Take(50)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var payment in due)
        {
            var ride = payment.Ride;
            try
            {
                if (payment.ProviderPaymentId?.StartsWith("fake_", StringComparison.Ordinal) == true && payments.Name != "fake")
                {
                    // Paid before Stripe was switched on: there's no real money to pass on.
                    payment.TransferId = "skipped_fake_payment";
                }
                else
                {
                    payment.TransferId = await payments.TransferAsync(ride.Id, ride.Driver.DriverProfile!.StripeAccountId!,
                        payment.DriverAmount, payment.Currency, payment.ChargeId, ct);
                    notifications.Add(ride.DriverId, NotificationType.PayoutSent, "Payout on its way 💸",
                        $"{payment.DriverAmount.ToString("0.00", CultureInfo.InvariantCulture)} {payment.Currency} for your ride on {RideService.FormatLocal(ride, ride.StartsAt)} " +
                        "was sent to your payout account.", ride.Id);
                    sent++;
                }
                payment.TransferredAt = now;
                payment.TransferFailureReason = null;
                payment.UpdatedAt = now;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Payout for ride {RideId} failed", ride.Id);
                if (payment.TransferFailureReason is null)
                    alerts.Send("Driver payout failed", $"The payout for ride {ride.Id} failed and is retried every hour: {ex.Message}");
                notifications.DiscardPending();
                db.ChangeTracker.Clear();
                // Try again in an hour rather than every minute.
                await db.Payments.Where(p => p.Id == payment.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.TransferFailureReason, Truncate(ex.Message, 500))
                    .SetProperty(p => p.TransferDueAt, now.AddHours(1)), ct);
                // The rest of the list is no longer tracked, so it couldn't be saved. The next run takes it.
                break;
            }
        }

        await RemindDriversWithoutPayoutsAsync(now, ct);
        await notifications.SendPushesAsync(ct);
        return sent;
    }

    private async Task RemindDriversWithoutPayoutsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var waiting = await db.Payments
            .Where(p => p.Status == PaymentStatus.Captured && p.TransferId == null && p.TransferDueAt <= now
                        && !p.Ride.Driver.DriverProfile!.PayoutsEnabled && p.Ride.Driver.BannedAt == null
                        && p.Ride.Driver.DriverProfile.PayoutSetupReminderSentAt == null)
            .GroupBy(p => new { p.Ride.DriverId, p.Currency })
            .Select(g => new { g.Key.DriverId, g.Key.Currency, Amount = g.Sum(p => p.DriverAmount) })
            .ToListAsync(ct);
        if (waiting.Count == 0)
            return;

        var driverIds = waiting.Select(w => w.DriverId).Distinct().ToList();
        var profiles = await db.DriverProfiles.Where(p => driverIds.Contains(p.UserId)).ToListAsync(ct);
        foreach (var profile in profiles)
        {
            profile.PayoutSetupReminderSentAt = now;
            var amounts = string.Join(" + ", waiting.Where(w => w.DriverId == profile.UserId).Select(w => $"{w.Amount.ToString("0.00", CultureInfo.InvariantCulture)} {w.Currency}"));
            notifications.Add(profile.UserId, NotificationType.PayoutSetupNeeded, "Set up payouts to get paid",
                $"You have {amounts} waiting. Open Profile › Payouts to add your bank account.");
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task RefreshStatusAsync(DriverProfile profile, CancellationToken ct)
    {
        var status = await payments.GetAccountStatusAsync(profile.StripeAccountId!, ct);
        if (status.PayoutsEnabled != profile.PayoutsEnabled)
        {
            profile.PayoutsEnabled = status.PayoutsEnabled;
            profile.PayoutsUpdatedAt = clock.GetUtcNow();
            // Remind again if the account stops working later.
            if (status.PayoutsEnabled)
                profile.PayoutSetupReminderSentAt = null;
        }
    }

    private async Task<DriverPayoutsDto> BuildAsync(DriverProfile profile, CancellationToken ct)
    {
        var rides = await db.Rides
            .AsNoTracking()
            .Include(r => r.Car)
            .Include(r => r.Payment)
            .Where(r => r.DriverId == profile.UserId && r.Payment!.TransferDueAt != null)
            .OrderByDescending(r => r.StartsAt)
            .Take(50)
            .ToListAsync(ct);

        var items = rides.Select(r =>
        {
            var p = r.Payment!;
            var status = p.TransferId is not null ? PayoutStatus.Sent
                : !profile.PayoutsEnabled && p.TransferDueAt <= clock.GetUtcNow() ? PayoutStatus.WaitingForSetup
                : PayoutStatus.Scheduled;
            return new PayoutItemDto(r.Id, r.Type, r.StartsAt, $"{r.Car.Make} {r.Car.Model}", p.Amount, p.PlatformFeeAmount,
                p.DriverAmount, p.Currency, status, p.TransferDueAt, p.TransferredAt);
        }).ToList();

        return new DriverPayoutsDto(
            profile.StripeAccountId is not null,
            profile.PayoutsEnabled,
            HasDashboard: payments.Name != "fake",
            _options.CommissionPercent,
            items.Where(i => i.Status != PayoutStatus.Sent).Sum(i => i.DriverAmount),
            items.Where(i => i.Status == PayoutStatus.Sent).Sum(i => i.DriverAmount),
            items.FirstOrDefault()?.Currency ?? "EUR",
            items);
    }

    private async Task<DriverProfile> LoadProfileAsync(Guid driverId, CancellationToken ct) =>
        await db.DriverProfiles.Include(p => p.User).FirstOrDefaultAsync(p => p.UserId == driverId, ct)
        ?? throw ApiException.NotFound("Driver");

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
