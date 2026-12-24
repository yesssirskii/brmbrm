using BrmBrm.Common;
using BrmBrm.DTOs;
using BrmBrm.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace BrmBrm.Tests;

/// <summary>What Stripe did and what the database says must always end up the same, whatever gets in between.</summary>
public class MoneyFlowTests
{
    [DatabaseFact]
    public async Task Confirm_survives_a_dropped_connection()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(6, confirm: false);
        // The pushes at the very end may notice the dropped connection; the ride must be saved by then.
        await Record.ExceptionAsync(() => w.New().Rides.ConfirmAsync(w.DriverId, id, w.DropConnectionAfter("/capture")));

        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Confirmed, PaymentStatus.Captured), (ride.Status, ride.Payment!.Status));
        Assert.NotNull(ride.Payment.ChargeId);
    }

    /// <summary>The API was killed between Stripe's capture and our save.</summary>
    private static async Task<Guid> CapturedButNotSavedAsync(TestWorld w)
    {
        var id = await w.BookAsync(6, confirm: false);
        w.Stripe.Intents[^1].Status = "succeeded";
        return id;
    }

    [DatabaseFact]
    public async Task Confirm_again_finishes_a_capture_that_was_not_saved()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await CapturedButNotSavedAsync(w);
        var ride = await w.New().Rides.ConfirmAsync(w.DriverId, id, default);
        Assert.Equal(RideStatus.Confirmed, ride.Status);
        Assert.Equal(0, w.Stripe.Intents[^1].Refunded);
    }

    [DatabaseFact]
    public async Task Expiry_refunds_a_capture_that_was_not_saved()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await CapturedButNotSavedAsync(w);
        w.Clock.Now = w.Clock.Now.AddDays(1);
        await w.RunWorkerAsync();
        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Expired, PaymentStatus.Refunded), (ride.Status, ride.Payment!.Status));
        Assert.Equal(10000, w.Stripe.Intents[^1].Refunded);
    }

    private static async Task<Guid> BookUnsyncedAsync(TestWorld w, string stripeStatus)
    {
        var ride = await w.New().Rides.CreateAsync(w.RiderId, new CreateRideRequest(w.CarId, w.Clock.Now.AddHours(48), 60,
            MeetingPointType.AgreedLocation, 45.8, 15.9, "Somewhere 1", "note"), default);
        w.Stripe.Intents[^1].Status = stripeStatus;
        return ride.Id;
    }

    [DatabaseFact]
    public async Task A_paid_booking_nobody_reported_is_sent_to_the_driver_instead_of_expiring()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await BookUnsyncedAsync(w, "requires_capture");
        w.Clock.Now = w.Clock.Now.AddMinutes(16);
        await w.RunWorkerAsync();

        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Requested, PaymentStatus.Authorized), (ride.Status, ride.Payment!.Status));
        Assert.Equal("requires_capture", w.Stripe.Intents[^1].Status);
        await using var db = w.New().Db;
        Assert.Equal(NotificationType.RideRequested, (await db.Notifications.SingleAsync(n => n.RideId == id && n.UserId == w.DriverId)).Type);
    }

    [DatabaseFact]
    public async Task A_paid_booking_found_too_late_to_answer_is_released_and_the_rider_is_told()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await BookUnsyncedAsync(w, "requires_capture");
        w.Clock.Now = w.Clock.Now.AddHours(47.5);
        await w.RunWorkerAsync();

        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Expired, PaymentStatus.Voided), (ride.Status, ride.Payment!.Status));
        await using var db = w.New().Db;
        Assert.Equal(w.RiderId, (await db.Notifications.SingleAsync(n => n.RideId == id)).UserId);
    }

    [DatabaseFact]
    public async Task An_unpaid_booking_still_expires_quietly()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await BookUnsyncedAsync(w, "requires_payment_method");
        w.Clock.Now = w.Clock.Now.AddMinutes(16);
        await w.RunWorkerAsync();

        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Expired, PaymentStatus.Voided), (ride.Status, ride.Payment!.Status));
        await using var db = w.New().Db;
        Assert.False(await db.Notifications.AnyAsync(n => n.RideId == id));
    }

    [DatabaseFact]
    public async Task Rider_can_cancel_and_leave_after_a_capture_that_was_not_saved()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await CapturedButNotSavedAsync(w);
        await w.New().Accounts.DeleteAsync(w.RiderId, TestWorld.Password, default);
        Assert.Equal(RideStatus.Cancelled, (await w.RideAsync(id)).Status);
        Assert.Equal(10000, w.Stripe.Intents[^1].Refunded);
    }

    [DatabaseFact]
    public async Task Meeting_point_change_during_confirm_does_not_break_it()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(6, confirm: false);
        Task? change = null;
        w.Stripe.AfterCall = async call =>
        {
            if (!call.EndsWith("/capture")) return;
            change = w.New().Rides.UpdateMeetingPointAsync(w.RiderId, id, new UpdateMeetingPointRequest(45.7, 15.8, "Elsewhere"), default);
            await Task.WhenAny(change, Task.Delay(500));
        };
        await w.New().Rides.ConfirmAsync(w.DriverId, id, default);

        // The rider is told to refresh; the confirm wins.
        await Assert.ThrowsAsync<ApiException>(() => change!);
        Assert.Equal((RideStatus.Confirmed, PaymentStatus.Captured), ((await w.RideAsync(id)).Status, (await w.RideAsync(id)).Payment!.Status));
    }

    [DatabaseFact]
    public async Task Confirm_and_cancel_at_the_same_moment_agree_with_Stripe()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(48, confirm: false);
        Task? cancel = null;
        w.Stripe.AfterCall = async call =>
        {
            if (!call.EndsWith("/capture")) return;
            cancel = w.New().Rides.CancelAsync(w.RiderId, id, null, default);
            await Task.WhenAny(cancel, Task.Delay(500));
        };
        await w.New().Rides.ConfirmAsync(w.DriverId, id, default);
        await cancel!;

        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Cancelled, PaymentStatus.Refunded), (ride.Status, ride.Payment!.Status));
        Assert.Equal(10000, w.Stripe.Intents[^1].Refunded);
    }

    [DatabaseFact]
    public async Task Refund_survives_a_dropped_connection()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(48);
        await Record.ExceptionAsync(() => w.New().Rides.CancelAsync(w.RiderId, id, null, w.DropConnectionAfter("/refunds")));
        var ride = await w.RideAsync(id);
        Assert.Equal((RideStatus.Cancelled, PaymentStatus.Refunded), (ride.Status, ride.Payment!.Status));
    }

    [DatabaseFact]
    public async Task Failed_refund_is_saved_shown_as_refunded_alerted_once_and_retried()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(48);
        w.Stripe.Fails = call => call.EndsWith("/refunds");
        var dto = await w.New().Rides.CancelAsync(w.RiderId, id, null, default);
        Assert.Equal(PaymentStatus.Refunded, dto.Payment!.Status); // installed apps don't know RefundPending
        Assert.Equal(PaymentStatus.RefundPending, (await w.RideAsync(id)).Payment!.Status);

        w.Clock.Now = w.Clock.Now.AddMinutes(6);
        await w.RunWorkerAsync();
        w.Stripe.Fails = _ => false;
        w.Clock.Now = w.Clock.Now.AddMinutes(6);
        await w.RunWorkerAsync();

        Assert.Equal(PaymentStatus.Refunded, (await w.RideAsync(id)).Payment!.Status);
        Assert.Equal(10000, w.Stripe.Intents[^1].Refunded);
        using var stop = new CancellationTokenSource(200);
        var alerts = 0;
        try { await foreach (var _ in w.Emails.ReadAllAsync(stop.Token)) alerts++; } catch (OperationCanceledException) { }
        Assert.Equal(1, alerts);
    }

    [DatabaseFact]
    public async Task Refund_already_made_counts_as_done_after_Stripe_forgot_the_key()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(48);
        w.Stripe.Fails = call => call.EndsWith("/refunds");
        await w.New().Rides.CancelAsync(w.RiderId, id, null, default);
        w.Stripe.Fails = _ => false;
        w.Stripe.Intents[^1].Refunded = 10000;
        w.Clock.Now = w.Clock.Now.AddHours(25);
        await w.RunWorkerAsync();
        Assert.Equal(PaymentStatus.Refunded, (await w.RideAsync(id)).Payment!.Status);
        Assert.Equal(10000, w.Stripe.Intents[^1].Refunded);
    }

    [DatabaseFact]
    public async Task Ban_goes_through_when_one_refund_fails()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await w.BookAsync(24);
        var second = await w.BookAsync(26);
        var refunds = 0;
        w.Stripe.Fails = call => call.EndsWith("/refunds") && ++refunds == 2;
        await w.New().Admin.BanUserAsync(w.AdminId, w.DriverId, "fraud", default);
        w.Clock.Now = w.Clock.Now.AddMinutes(6);
        await w.RunWorkerAsync();

        Assert.NotNull((await w.New().Db.Users.FindAsync(w.DriverId))!.BannedAt);
        foreach (var id in new[] { first, second })
            Assert.Equal((RideStatus.Cancelled, PaymentStatus.Refunded), ((await w.RideAsync(id)).Status, (await w.RideAsync(id)).Payment!.Status));
        Assert.All(w.Stripe.Intents, i => Assert.Equal(10000, i.Refunded));
    }

    private static async Task<Guid> CompleteEarlyAsync(TestWorld w)
    {
        var id = await w.BookAsync(6);
        w.Clock.Now = w.Clock.Now.AddHours(6).AddMinutes(-30);
        await w.New().Rides.StartAsync(w.DriverId, id, default);
        await w.New().Rides.CompleteAsync(w.DriverId, id, default);
        return id;
    }

    [DatabaseFact]
    public async Task Driver_is_paid_85_percent_after_the_booked_end_even_when_completing_early()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await CompleteEarlyAsync(w);
        var end = (await w.RideAsync(id)).EndsAt;
        w.Clock.Now = end.AddMinutes(14);
        await w.RunWorkerAsync();
        Assert.Empty(w.Stripe.Transfers);
        w.Clock.Now = end.AddMinutes(15);
        await w.RunWorkerAsync();
        await w.RunWorkerAsync();
        Assert.Equal(8500, Assert.Single(w.Stripe.Transfers).Amount);
    }

    [DatabaseFact]
    public async Task Banned_driver_is_not_paid()
    {
        await using var w = await TestWorld.CreateAsync();
        await CompleteEarlyAsync(w);
        await w.New().Admin.BanUserAsync(w.AdminId, w.DriverId, "fraud", default);
        w.Clock.Now = w.Clock.Now.AddDays(1);
        await w.RunWorkerAsync();
        Assert.Empty(w.Stripe.Transfers);
    }

    [DatabaseFact]
    public async Task Dashboard_refund_stops_the_payout()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await CompleteEarlyAsync(w);
        await w.New().Rides.RecordRefundAsync(w.Stripe.Intents[^1].Id, 100m, default);
        w.Clock.Now = w.Clock.Now.AddDays(1);
        await w.RunWorkerAsync();
        Assert.Empty(w.Stripe.Transfers);
        Assert.Equal(PaymentStatus.Refunded, (await w.RideAsync(id)).Payment!.Status);
    }

    [DatabaseFact]
    public async Task Dispute_holds_the_payout_until_it_is_won()
    {
        await using var w = await TestWorld.CreateAsync();
        await CompleteEarlyAsync(w);
        var payment = w.Stripe.Intents[^1].Id;
        await w.New().Rides.RecordDisputeAsync(payment, closed: false, won: false, default);
        w.Clock.Now = w.Clock.Now.AddDays(1);
        await w.RunWorkerAsync();
        Assert.Empty(w.Stripe.Transfers);
        await w.New().Rides.RecordDisputeAsync(payment, closed: true, won: true, default);
        await w.RunWorkerAsync();
        Assert.Single(w.Stripe.Transfers);
    }

    [DatabaseFact]
    public async Task Rider_cancelling_after_a_driver_no_show_gets_everything_back()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(6);
        w.Clock.Now = w.Clock.Now.AddHours(6).AddMinutes(20);
        await w.New().Rides.CancelAsync(w.RiderId, id, null, default);
        Assert.Equal(PaymentStatus.Refunded, (await w.RideAsync(id)).Payment!.Status);
        Assert.Equal(10000, w.Stripe.Intents[^1].Refunded);
    }

    [DatabaseFact]
    public async Task Late_cancellation_before_the_start_still_pays_the_driver()
    {
        await using var w = await TestWorld.CreateAsync();
        await w.BookAsync(6);
        await w.New().Rides.CancelAsync(w.RiderId, (await w.New().Db.Rides.SingleAsync()).Id, null, default);
        w.Clock.Now = w.Clock.Now.AddDays(1);
        await w.RunWorkerAsync();
        Assert.Equal(0, w.Stripe.Intents[^1].Refunded);
        Assert.Equal(8500, Assert.Single(w.Stripe.Transfers).Amount);
    }
}
