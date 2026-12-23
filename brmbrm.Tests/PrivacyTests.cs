using System.ComponentModel.DataAnnotations;
using BrmBrm.Common;
using BrmBrm.DTOs;
using BrmBrm.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace BrmBrm.Tests;

public class PrivacyTests
{
    [DatabaseFact]
    public async Task Explore_only_reveals_the_rounded_base()
    {
        await using var w = await TestWorld.CreateAsync();
        var result = await w.New().Cars.SearchNearbyAsync(new NearbyCarsQuery(45.90, 16.10, 50, null, null, null, 1, 20), w.RiderId, default);
        var expected = Geo.DistanceKm(45.90, 16.10, Math.Round(TestWorld.BaseLatitude, 2), Math.Round(TestWorld.BaseLongitude, 2));
        Assert.Equal(Math.Round(expected, 1), Assert.Single(result.Items).DistanceKm);
    }

    [DatabaseFact]
    public async Task Explore_radius_cannot_be_used_to_find_the_exact_base()
    {
        await using var w = await TestWorld.CreateAsync();
        // A hair inside the rounded point's distance finds nothing, a hair outside finds the car.
        var distance = Geo.DistanceKm(45.90, 16.10, Math.Round(TestWorld.BaseLatitude, 2), Math.Round(TestWorld.BaseLongitude, 2));
        foreach (var (radius, found) in new[] { (distance - 0.01, 0), (distance + 0.01, 1) })
            Assert.Equal(found, (await w.New().Cars.SearchNearbyAsync(new NearbyCarsQuery(45.90, 16.10, radius, null, null, null, 1, 20), w.RiderId, default)).Items.Count);
    }

    [DatabaseFact]
    public async Task Deleting_an_account_removes_typed_reasons_and_the_name_in_other_inboxes()
    {
        await using var w = await TestWorld.CreateAsync();
        var id = await w.BookAsync(48);
        await w.New().Rides.CancelAsync(w.RiderId, id, "Moving to Ana's place", default);
        Assert.Contains(await w.New().Db.Notifications.ToListAsync(), n => n.Body.Contains("rider T."));
        await w.New().Accounts.DeleteAsync(w.RiderId, TestWorld.Password, default);

        Assert.Null((await w.RideAsync(id)).CancellationReason);
        var inbox = await w.New().Db.Notifications.Where(n => n.UserId == w.DriverId).ToListAsync();
        Assert.DoesNotContain(inbox, n => n.Body.Contains("rider T."));
        Assert.Contains(inbox, n => n.Type == NotificationType.RideCancelled && n.Body.StartsWith("Deleted user"));
    }

    [DatabaseFact]
    public async Task Reset_code_allows_five_tries_even_when_sent_at_once()
    {
        await using var w = await TestWorld.CreateAsync();
        await w.New().Auth.ForgotPasswordAsync("rider@example.test", default);
        var code = await w.New().Db.PasswordResetCodes.SingleAsync();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => Record.ExceptionAsync(() =>
            w.New().Auth.ResetPasswordAsync(new ResetPasswordRequest("rider@example.test", "x" + i, "new password"), default)))));
        Assert.Equal(5, (await w.New().Db.PasswordResetCodes.SingleAsync(c => c.Id == code.Id)).Attempts);
    }

    [Theory]
    [InlineData("EUR", true)]
    [InlineData(null, true)]
    [InlineData("JPY", false)]
    public void Cars_are_priced_in_euros(string? currency, bool valid)
    {
        var parameter = typeof(UpsertCarRequest).GetConstructors().Single().GetParameters().Single(p => p.Name == "Currency");
        var rules = parameter.GetCustomAttributes(typeof(ValidationAttribute), false).Cast<ValidationAttribute>();
        Assert.Equal(valid, rules.All(r => r.IsValid(currency)));
    }
}
