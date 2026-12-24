using BrmBrm.Common;
using BrmBrm.DTOs;
using BrmBrm.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace BrmBrm.Tests;

public class AppStoreReadinessTests
{
    private static CreateRideRequest Booking(TestWorld w, decimal? expectedPrice) =>
        new(w.CarId, w.Clock.Now.AddHours(48), 60, MeetingPointType.AgreedLocation, 45.8, 15.9, "Somewhere 1", null, ExpectedPrice: expectedPrice);

    [DatabaseFact]
    public async Task Booking_at_a_price_the_rider_did_not_see_is_refused()
    {
        await using var w = await TestWorld.CreateAsync();
        var error = await Assert.ThrowsAsync<ApiException>(() => w.New().Rides.CreateAsync(w.RiderId, Booking(w, 50), default));
        Assert.Equal("price_changed", error.Code);
        Assert.Empty(w.Stripe.Intents);
        Assert.False(await w.New().Db.Rides.AnyAsync());
    }

    [DatabaseFact]
    public async Task Booking_at_the_shown_price_works_and_tells_the_time_zone()
    {
        await using var w = await TestWorld.CreateAsync();
        var ride = await w.New().Rides.CreateAsync(w.RiderId, Booking(w, 100), default);
        Assert.Equal(100, ride.Price);
        Assert.Equal("Europe/Zagreb", ride.TimeZoneId);
        // Older versions of the app don't send a price.
        await w.New().Rides.CancelAsync(w.RiderId, ride.Id, null, default);
        await w.New().Rides.CreateAsync(w.RiderId, Booking(w, null), default);
    }

    [DatabaseFact]
    public async Task Each_person_is_notified_in_their_own_language()
    {
        await using var w = await TestWorld.CreateAsync();
        await w.New().Users.UpdateLanguageAsync(w.RiderId, Languages.Croatian, default);
        // The clock is at 8:00 UTC on 1 March 2027, so 48 hours ahead is Wednesday 9:00 in Zagreb.
        await w.BookAsync(48);

        var inbox = await w.New().Db.Notifications.ToListAsync();
        var toDriver = Assert.Single(inbox, n => n.UserId == w.DriverId);
        Assert.Equal("New ride request 🔑", toDriver.Title);
        Assert.Contains("Wed 3 Mar at 09:00", toDriver.Body);
        var toRider = Assert.Single(inbox, n => n.UserId == w.RiderId);
        Assert.Equal("Vožnja potvrđena! 🏁", toRider.Title);
        Assert.Equal("Vozač driver T. prihvaća tvoju vožnju: Porsche 911, sri 3. 3. u 09:00.", toRider.Body);
    }

    [DatabaseFact]
    public async Task A_deleted_persons_name_is_replaced_in_croatian_too()
    {
        await using var w = await TestWorld.CreateAsync();
        await w.New().Users.UpdateLanguageAsync(w.DriverId, Languages.Croatian, default);
        var id = await w.BookAsync(48);
        await w.New().Rides.CancelAsync(w.RiderId, id, null, default);
        await w.New().Accounts.DeleteAsync(w.RiderId, TestWorld.Password, default);
        var cancelled = await w.New().Db.Notifications.SingleAsync(n => n.UserId == w.DriverId && n.Type == NotificationType.RideCancelled);
        Assert.StartsWith("Izbrisani korisnik otkazuje", cancelled.Body);
    }

    [DatabaseFact]
    public async Task A_new_report_emails_the_team_without_personal_data()
    {
        await using var w = await TestWorld.CreateAsync();
        await w.New().Reports.CreateAsync(w.RiderId, new CreateReportRequest(w.DriverId, null, null, ReportReason.Other, "secret details"), default);
        await using var emails = w.Emails.ReadAllAsync(default).GetAsyncEnumerator();
        Assert.True(await emails.MoveNextAsync());
        var email = emails.Current;
        Assert.Contains("New report", email.Subject);
        Assert.DoesNotContain("secret details", email.Text);
        Assert.DoesNotContain("driver T.", email.Text);
    }

    [DatabaseFact]
    public async Task Offensive_names_are_refused_at_sign_up_and_when_editing()
    {
        await using var w = await TestWorld.CreateAsync();
        RegisterRequest SignUp(string username, string first, string last) =>
            new($"{Guid.NewGuid():N}@example.test", username, "correct horse", first, last, null, UserRole.JoyRider);

        foreach (var bad in new[] { SignUp("kurac", "Ana", "Kos"), SignUp("ana.kos", "Fuck", "You") })
            Assert.Equal("objectionable_content", (await Assert.ThrowsAsync<ApiException>(() => w.New().Auth.RegisterAsync(bad, default))).Code);
        await w.New().Auth.RegisterAsync(SignUp("ana.kos", "Dick", "Balija"), default);
        Assert.Equal("objectionable_content", (await Assert.ThrowsAsync<ApiException>(() =>
            w.New().Users.UpdateMeAsync(w.RiderId, new UpdateMeRequest("rider", "Ana", "Kurac", null), default))).Code);
    }
}
