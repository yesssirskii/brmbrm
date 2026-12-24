using BrmBrm.Common;
using BrmBrm.Data;
using BrmBrm.DTOs;
using Microsoft.EntityFrameworkCore;

namespace BrmBrm.Tests;

/// <summary>Refresh tokens: a lost answer mustn't log anyone out, a stolen token still must.</summary>
public class SessionTests
{
    private static async Task<string> LoginAsync(TestWorld w) =>
        (await w.New().Auth.LoginAsync(new LoginRequest("rider@example.test", TestWorld.Password), default)).RefreshToken;

    private static async Task<string> RefreshAsync(TestWorld w, string token) =>
        (await w.New().Auth.RefreshAsync(token, default)).RefreshToken;

    private static async Task AssertRefusedAsync(TestWorld w, string token) =>
        Assert.Equal("invalid_refresh_token", (await Assert.ThrowsAsync<ApiException>(() => RefreshAsync(w, token))).Code);

    [DatabaseFact]
    public async Task A_lost_answer_can_be_retried_more_than_once()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await LoginAsync(w);
        await RefreshAsync(w, first); // the answer never arrives
        w.Clock.Now = w.Clock.Now.AddHours(2);
        await RefreshAsync(w, first); // nor does this one
        var token = await RefreshAsync(w, first);
        await RefreshAsync(w, token);
    }

    [DatabaseFact]
    public async Task An_old_token_ends_the_session_once_its_replacement_was_used()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await LoginAsync(w);
        var second = await RefreshAsync(w, first);
        var third = await RefreshAsync(w, second);
        await AssertRefusedAsync(w, first);
        await AssertRefusedAsync(w, third);
    }

    [DatabaseFact]
    public async Task A_thief_who_gets_in_with_the_old_token_is_out_when_the_owner_refreshes()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await LoginAsync(w);
        var owner = await RefreshAsync(w, first);
        var thief = await RefreshAsync(w, first);
        await AssertRefusedAsync(w, owner);
        await AssertRefusedAsync(w, thief);
    }

    [DatabaseFact]
    public async Task The_retry_window_ends_after_a_day_and_retrying_does_not_extend_it()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await LoginAsync(w);
        await RefreshAsync(w, first);
        w.Clock.Now = w.Clock.Now.AddHours(20);
        await RefreshAsync(w, first);
        w.Clock.Now = w.Clock.Now.AddHours(5);
        await AssertRefusedAsync(w, first);
    }

    [DatabaseFact]
    public async Task Logging_out_with_a_token_whose_answer_was_lost_ends_the_session()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await LoginAsync(w);
        var elsewhere = await LoginAsync(w);
        await RefreshAsync(w, first);
        await w.New().Auth.LogoutAsync(first, default);
        await AssertRefusedAsync(w, first);
        await RefreshAsync(w, elsewhere); // another phone stays logged in
    }

    [DatabaseFact]
    public async Task Refreshes_at_the_same_moment_leave_one_working_token()
    {
        await using var w = await TestWorld.CreateAsync();
        var first = await LoginAsync(w);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => RefreshAsync(w, first))));
        Assert.Equal(1, await w.New().Db.RefreshTokens.CountAsync(t => t.UserId == w.RiderId && t.RevokedAt == null));
    }

    [DatabaseFact]
    public async Task Instances_starting_together_on_a_new_database_both_come_up()
    {
        var connection = $"{Environment.GetEnvironmentVariable("BRMBRM_TEST_DB")};Database=brmbrm_test_{Guid.NewGuid():N};Pooling=false";
        AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options, TimeProvider.System);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
            {
                await using var db = Db();
                await using var startupLock = await StartupLock.AcquireAsync(db);
                await db.Database.MigrateAsync();
            })));
            await using var check = Db();
            Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await using var db = Db();
            await db.Database.EnsureDeletedAsync();
        }
    }
}
