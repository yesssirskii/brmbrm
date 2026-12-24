using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using BrmBrm.Common;
using BrmBrm.Data;
using BrmBrm.DTOs;
using BrmBrm.Interfaces;
using BrmBrm.Models;
using BrmBrm.Models.Enums;
using BrmBrm.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BrmBrm.Tests;

/// <summary>A test that needs Postgres. Skipped unless BRMBRM_TEST_DB is set (CI sets it).</summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BRMBRM_TEST_DB")))
            Skip = "Set BRMBRM_TEST_DB to a Postgres server to run this.";
    }
}

public sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// Follows the Stripe rules the app depends on: a payment can be captured or cancelled once, a charge can't be
/// refunded beyond its amount, and an idempotency key repeats the first answer for 24 hours.
/// </summary>
public sealed class StripeStub(TestClock clock) : HttpMessageHandler
{
    public sealed class Intent
    {
        public required string Id { get; init; }
        public required long Amount { get; init; }
        public string Status { get; set; } = "requires_payment_method";
        public long Refunded { get; set; }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset At, int Code, string Body)> _keys = [];
    private int _next;

    public List<Intent> Intents { get; } = [];
    public List<(long Amount, DateTimeOffset At)> Transfers { get; } = [];
    /// <summary>Runs after Stripe did its work but before the app hears about it.</summary>
    public Func<string, Task> AfterCall { get; set; } = _ => Task.CompletedTask;
    public Func<string, bool> Fails { get; set; } = _ => false;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var form = HttpUtility.ParseQueryString(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        var call = $"{request.Method} {Regex.Replace(path, "pi_[0-9]+", "{id}")}";
        var key = request.Headers.TryGetValues("Idempotency-Key", out var values) && request.Method == HttpMethod.Post ? values.First() : null;
        int code;
        string body;
        lock (_gate)
        {
            if (Fails(call))
                (code, body) = (400, Error("api_error", "Stub failure."));
            else if (key is not null && _keys.TryGetValue(key, out var first) && clock.Now - first.At < TimeSpan.FromHours(24))
                (code, body) = (first.Code, first.Body);
            else
            {
                (code, body) = Handle(call, path, form);
                if (key is not null) _keys[key] = (clock.Now, code, body);
            }
        }
        await AfterCall(call);
        ct.ThrowIfCancellationRequested();
        return new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body, Encoding.UTF8, "application/json"), RequestMessage = request };
    }

    private (int, string) Handle(string call, string path, NameValueCollection form)
    {
        var id = path.Split('/').FirstOrDefault(p => p.StartsWith("pi_")) ?? form["payment_intent"];
        var intent = Intents.FirstOrDefault(i => i.Id == id);
        switch (call)
        {
            case "POST /v1/payment_intents":
                intent = new Intent { Id = $"pi_{++_next}", Amount = long.Parse(form["amount"]!) };
                Intents.Add(intent);
                return (200, Json(intent));
            case "GET /v1/payment_intents/{id}":
                return (200, Json(intent!));
            case "POST /v1/payment_intents/{id}/capture":
                if (intent!.Status != "requires_capture") return (400, Error("payment_intent_unexpected_state", "Can't capture."));
                intent.Status = "succeeded";
                return (200, Json(intent));
            case "POST /v1/payment_intents/{id}/cancel":
                if (intent!.Status is "succeeded" or "canceled") return (400, Error("payment_intent_unexpected_state", "Can't cancel."));
                intent.Status = "canceled";
                return (200, Json(intent));
            case "POST /v1/refunds":
                var amount = long.Parse(form["amount"]!);
                if (intent!.Refunded + amount > intent.Amount) return (400, Error("charge_already_refunded", "Already refunded."));
                intent.Refunded += amount;
                return (200, """{"id":"re_1","object":"refund"}""");
            case "POST /v1/transfers":
                Transfers.Add((long.Parse(form["amount"]!), clock.Now));
                return (200, $$"""{"id":"tr_{{++_next}}","object":"transfer"}""");
            default:
                return (404, Error("unknown", $"The stub doesn't know {call}."));
        }
    }

    private static string Json(Intent i) => JsonSerializer.Serialize(new
    {
        id = i.Id, @object = "payment_intent", status = i.Status, amount = i.Amount, currency = "eur",
        client_secret = $"{i.Id}_secret", latest_charge = i.Status == "succeeded" ? $"ch_{i.Id}" : null,
    });

    private static string Error(string code, string message) =>
        JsonSerializer.Serialize(new { error = new { type = "invalid_request_error", code, message } });
}

/// <summary>A fresh database with a rider, a driver with one car, and an admin, plus the real services on top.</summary>
public sealed class TestWorld : IAsyncDisposable
{
    public const string Password = "correct horse";
    public const double BaseLatitude = 45.81234, BaseLongitude = 15.97654;

    private readonly string _connection =
        $"{Environment.GetEnvironmentVariable("BRMBRM_TEST_DB")};Database=brmbrm_test_{Guid.NewGuid():N};Pooling=false";

    public string ConnectionString => _connection;
    public TestClock Clock { get; } = new();
    public StripeStub Stripe { get; }
    public EmailQueue Emails { get; } = new();
    public Guid RiderId { get; private set; }
    public Guid DriverId { get; private set; }
    public Guid AdminId { get; private set; }
    public Guid CarId { get; private set; }

    private TestWorld() => Stripe = new StripeStub(Clock);

    /// <summary>What one request (or one worker run) gets: its own database context and services.</summary>
    public sealed record Scope(AppDbContext Db, RideService Rides, PayoutService Payouts, AdminService Admin, AccountService Accounts, CarService Cars, AuthService Auth, UserService Users, ReportService Reports);

    public Scope New()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connection).UseSnakeCaseNamingConvention().Options, Clock);
        var rides = Options.Create(new RideOptions());
        var payouts = Options.Create(new PayoutOptions());
        var stripe = Options.Create(new StripeOptions());
        var email = Options.Create(new EmailOptions { AlertTo = "team@example.test" });
        var jwt = Options.Create(new JwtOptions { Issuer = "test", Audience = "test", SigningKey = "only-for-tests-only-for-tests-only-for-tests" });
        var client = new Stripe.StripeClient("sk_test_stub", httpClient: new Stripe.SystemNetHttpClient(new HttpClient(Stripe, disposeHandler: false), maxNetworkRetries: 0));
        var payments = new StripePaymentProvider(client, stripe, NullLogger<StripePaymentProvider>.Instance);
        var notifications = new NotificationService(db, new NoPushes(), Clock, NullLogger<NotificationService>.Instance);
        var availability = new AvailabilityService(db, rides, Clock);
        var alerts = new AlertService(Emails, email, NullLogger<AlertService>.Instance);
        var rideService = new RideService(db, availability, payments, notifications, new FakeRouteService(), rides, payouts, stripe, alerts, Clock, NullLogger<RideService>.Instance);
        var cars = new CarService(db, new NoFiles(), availability, Clock);
        return new Scope(db, rideService,
            new PayoutService(db, payments, notifications, alerts, payouts, Clock, NullLogger<PayoutService>.Instance),
            new AdminService(db, cars, rideService, notifications, Clock),
            new AccountService(db, rideService, new PasswordHasher<User>(), new NoFiles(), Clock, NullLogger<AccountService>.Instance),
            cars,
            new AuthService(db, new TokenService(jwt, Clock), new PasswordHasher<User>(), jwt, Emails, email, Clock, NullLogger<AuthService>.Instance),
            new UserService(db, new NoFiles()),
            new ReportService(db, alerts));
    }

    public static async Task<TestWorld> CreateAsync()
    {
        var world = new TestWorld();
        await using var db = world.New().Db;
        await db.Database.MigrateAsync();

        var admin = NewUser("admin", UserRole.Admin);
        var rider = NewUser("rider", UserRole.JoyRider);
        rider.RiderProfile = new RiderProfile();
        var driver = NewUser("driver", UserRole.JoyDriver);
        var car = new Car
        {
            Make = "Porsche", Model = "911", Year = 2023, Color = "Blue", Horsepower = 500, PassengerSeats = 1,
            PricePerHour = 100, Status = CarStatus.Approved, IsActive = true,
        };
        driver.DriverProfile = new DriverProfile
        {
            BaseLatitude = BaseLatitude, BaseLongitude = BaseLongitude, ServiceRadiusKm = 50, StripeAccountId = "acct_driver", PayoutsEnabled = true,
            WeeklyAvailability = Enum.GetValues<DayOfWeek>()
                .Select(d => new DriverWeeklyAvailability { DayOfWeek = d, StartTime = new TimeOnly(8, 0), EndTime = new TimeOnly(20, 0) }).ToList(),
            Cars = [car],
        };
        db.Users.AddRange(admin, rider, driver);
        await db.SaveChangesAsync();
        (world.AdminId, world.RiderId, world.DriverId, world.CarId) = (admin.Id, rider.Id, driver.Id, car.Id);
        return world;
    }

    private static User NewUser(string name, UserRole role)
    {
        var user = new User { Email = $"{name}@example.test", Username = name, FirstName = name, LastName = "Test", Role = role };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, Password);
        return user;
    }

    /// <summary>A one-hour, €100 ride that's paid (held), and confirmed unless told otherwise.</summary>
    public async Task<Guid> BookAsync(double hoursAhead, bool confirm = true)
    {
        var ride = await New().Rides.CreateAsync(RiderId, new CreateRideRequest(CarId, Clock.Now.AddHours(hoursAhead), 60,
            MeetingPointType.AgreedLocation, 45.8, 15.9, "Somewhere 1", "note"), default);
        Stripe.Intents[^1].Status = "requires_capture";
        await New().Rides.SyncPaymentAsync(RiderId, ride.Id, default);
        if (confirm)
            await New().Rides.ConfirmAsync(DriverId, ride.Id, default);
        return ride.Id;
    }

    public async Task RunWorkerAsync()
    {
        await New().Rides.ExpireStaleAsync(default);
        await New().Payouts.ProcessDueTransfersAsync(default);
    }

    public async Task<Ride> RideAsync(Guid id)
    {
        await using var db = New().Db;
        return await db.Rides.AsNoTracking().Include(r => r.Payment).SingleAsync(r => r.Id == id);
    }

    /// <summary>A connection that drops right after Stripe handled the given call.</summary>
    public CancellationToken DropConnectionAfter(string callEnd)
    {
        var connection = new CancellationTokenSource();
        Stripe.AfterCall = call =>
        {
            if (call.EndsWith(callEnd)) connection.Cancel();
            return Task.CompletedTask;
        };
        return connection.Token;
    }

    public async ValueTask DisposeAsync()
    {
        await using var db = New().Db;
        await db.Database.EnsureDeletedAsync();
    }

    private sealed class NoPushes : IPushSender
    {
        public Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<PushDevice> devices, PushMessage message, CancellationToken ct) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }

    private sealed class NoFiles : IFileStorage
    {
        public Task<string> SaveAsync(string folder, IFormFile file, CancellationToken ct) => Task.FromResult("");
        public Task DeleteAsync(string publicPath, CancellationToken ct) => Task.CompletedTask;
    }
}
