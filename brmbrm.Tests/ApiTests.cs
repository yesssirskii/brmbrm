using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BrmBrm.Interfaces;
using BrmBrm.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BrmBrm.Tests;

/// <summary>The whole API over HTTP: limits, uploads and sign-up.</summary>
public class ApiTests
{
    private sealed class Api(TestWorld world, Dictionary<string, string>? settings = null) : WebApplicationFactory<Program>
    {
        private readonly string _webRoot = Directory.CreateTempSubdirectory("brmbrm-test-").FullName;
        public LogLines Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing"); // so nobody's user secrets are read
            builder.UseWebRoot(_webRoot);
            builder.UseSetting("ConnectionStrings:Default", world.ConnectionString);
            builder.UseSetting("Jwt:SigningKey", "only-for-tests-only-for-tests-only-for-tests");
            builder.UseSetting("BackgroundJobs:Enabled", "false");
            builder.UseSetting("RateLimiting:AuthPermitsPerMinute", "1000");
            foreach (var (key, value) in settings ?? [])
                builder.UseSetting(key, value);
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }

        public async Task<HttpClient> LoginAsync(string name)
        {
            var client = CreateClient();
            var response = await client.PostAsJsonAsync("/api/auth/login", new { email = $"{name}@example.test", password = TestWorld.Password });
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.GetProperty("accessToken").GetString());
            return client;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Directory.Exists(_webRoot)) Directory.Delete(_webRoot, recursive: true);
        }
    }

    private sealed class LogLines : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
            Lines.Enqueue(format(state, ex) + ex);
        public void Dispose() { }
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;

    [DatabaseFact]
    public async Task General_limit_is_per_user_and_leaves_health_and_webhooks_alone()
    {
        await using var w = await TestWorld.CreateAsync();
        await using var api = new Api(w, new() { ["RateLimiting:PermitsPerMinute"] = "5" });
        var rider = await api.LoginAsync("rider");
        var driver = await api.LoginAsync("driver");
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await rider.GetAsync("/api/me")).StatusCode);

        var refused = await rider.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        Assert.Equal("too_many_requests", await CodeAsync(refused));
        Assert.Equal(HttpStatusCode.OK, (await driver.GetAsync("/api/me")).StatusCode);

        var anyone = api.CreateClient();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await anyone.GetAsync("/health")).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await anyone.PostAsync("/api/payments/stripe/webhook", new StringContent("{}"))).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await anyone.PostAsync("/api/payments/stripe/connect-webhook", new StringContent("{}"))).StatusCode);
        }
    }

    [DatabaseFact]
    public async Task Stricter_limits_apply_to_uploads_messages_and_quotes()
    {
        await using var w = await TestWorld.CreateAsync();
        await using var api = new Api(w, new()
        {
            ["RateLimiting:UploadsPerMinute"] = "2", ["RateLimiting:MessagesPerMinute"] = "2", ["RateLimiting:QuotesPerMinute"] = "2",
        });
        var rider = await api.LoginAsync("rider");
        foreach (var path in new[] { "/api/me/avatar", "/api/conversations", "/api/rides/quote" })
        {
            var codes = new List<HttpStatusCode>();
            for (var i = 0; i < 3; i++)
                codes.Add((path.EndsWith("avatar") ? await UploadAsync(rider, Png, "image/png") : await rider.PostAsJsonAsync(path, new { })).StatusCode);
            Assert.Equal([false, false, true], codes.Select(c => c == HttpStatusCode.TooManyRequests));
        }
        Assert.Equal(HttpStatusCode.OK, (await rider.GetAsync("/api/me")).StatusCode);
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, byte[] bytes, string type)
    {
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        return client.PostAsync("/api/me/avatar", new MultipartFormDataContent { { file, "file", "photo" } });
    }

    [DatabaseFact]
    public async Task Only_real_images_are_stored_and_served_as_what_they_are()
    {
        await using var w = await TestWorld.CreateAsync();
        await using var api = new Api(w);
        var rider = await api.LoginAsync("rider");

        foreach (var (bytes, type) in new[] { ("<html><script>"u8.ToArray(), "image/jpeg"), ("\0\0\0\u0018ftypheic"u8.ToArray(), "image/heic"), ([0xFF], "image/jpeg") })
            Assert.Equal("invalid_file_type", await CodeAsync(await UploadAsync(rider, bytes, type)));

        var url = (await (await UploadAsync(rider, Png, "image/jpeg")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("avatarUrl").GetString()!;
        Assert.EndsWith(".png", url);
        var served = await rider.GetAsync(url);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", served.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Png, await served.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public void Images_are_recognised_by_their_first_bytes()
    {
        Assert.Equal(".jpg", LocalFileStorage.ImageExtension([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal(".png", LocalFileStorage.ImageExtension(Png));
        Assert.Equal(".webp", LocalFileStorage.ImageExtension("RIFF\0\0\0\0WEBP"u8));
        Assert.Null(LocalFileStorage.ImageExtension("RIFF\0\0\0\0WAVE"u8));
        Assert.Null(LocalFileStorage.ImageExtension([]));
    }

    [DatabaseFact]
    public async Task Sign_up_records_age_and_terms_and_still_works_for_older_apps()
    {
        await using var w = await TestWorld.CreateAsync();
        await using var api = new Api(w);
        var client = api.CreateClient();
        Dictionary<string, object> Person(string name) => new()
        {
            ["email"] = $"{name}@example.test", ["username"] = name, ["password"] = "long enough", ["firstName"] = "A", ["lastName"] = "B", ["role"] = "joyRider",
        };
        var agreed = new Dictionary<string, object>(Person("newer")) { ["acceptedTerms"] = true, ["confirmedAdult"] = true };
        var minor = new Dictionary<string, object>(Person("minor")) { ["acceptedTerms"] = true, ["confirmedAdult"] = false };

        Assert.True((await client.PostAsJsonAsync("/api/auth/register", agreed)).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("/api/auth/register", Person("older"))).IsSuccessStatusCode);
        Assert.Equal("terms_not_accepted", await CodeAsync(await client.PostAsJsonAsync("/api/auth/register", minor)));

        var users = await w.New().Db.Users.Where(u => u.Role == Models.Enums.UserRole.JoyRider).ToDictionaryAsync(u => u.Username);
        Assert.NotNull(users["newer"].TermsAcceptedAt);
        Assert.NotNull(users["newer"].AdultConfirmedAt);
        Assert.Null(users["older"].TermsAcceptedAt);
        Assert.False(users.ContainsKey("minor"));
    }

    [DatabaseFact]
    public async Task Push_tokens_stay_out_of_the_log()
    {
        await using var w = await TestWorld.CreateAsync();
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        await using var api = new Api(w, new() { ["Apns:TeamId"] = "TEAM", ["Apns:KeyId"] = "KEY", ["Apns:PrivateKey"] = key.ExportPkcs8PrivateKeyPem() });
        // The real sender and its real HttpClient setup, with only the network replaced.
        await using var offline = api.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => new Refusing()))));
        var sender = offline.Services.GetRequiredService<IPushSender>();
        Assert.IsType<ApnsPushSender>(sender);
        await sender.SendAsync([new PushDevice("secret-device-token", "sandbox")], new PushMessage("t", "b", new Dictionary<string, string>()), default);
        Assert.Contains(api.Logs.Lines, l => l.Contains("APNs refused a push"));
        Assert.DoesNotContain(api.Logs.Lines, l => l.Contains("secret-device-token"));
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
    }
}
