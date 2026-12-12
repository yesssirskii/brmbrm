using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BrmBrm.Common;
using BrmBrm.Interfaces;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// Sends pushes straight to Apple (APNs) over HTTP/2, signed with a token (.p8 key). Sandbox tokens
/// (Xcode builds) go to the sandbox host, TestFlight / App Store tokens to production.
/// </summary>
public class ApnsPushSender(HttpClient http, IOptions<ApnsOptions> options, TimeProvider clock, ILogger<ApnsPushSender> logger) : IPushSender
{
    public const string ProductionHost = "https://api.push.apple.com";
    public const string SandboxHost = "https://api.sandbox.push.apple.com";

    // Apple wants the same token reused for 20-60 minutes; refreshing more often gets requests refused.
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(50);
    private static readonly Lock TokenLock = new();
    private static (string KeyId, string Jwt, DateTimeOffset IssuedAt)? _token;

    private readonly ApnsOptions _options = options.Value;

    public async Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<PushDevice> devices, PushMessage message, CancellationToken ct)
    {
        var payload = BuildPayload(message);
        var invalid = new List<string>();

        foreach (var device in devices)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{Host(device.Environment)}/3/device/{device.Token}")
                {
                    Version = HttpVersion.Version20,
                    VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                    Content = new ByteArrayContent(payload),
                };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                request.Headers.Authorization = new AuthenticationHeaderValue("bearer", ProviderToken());
                request.Headers.Add("apns-topic", _options.BundleId);
                request.Headers.Add("apns-push-type", "alert");
                request.Headers.Add("apns-priority", "10");

                using var response = await http.SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                    continue;

                var reason = await ReadReasonAsync(response, ct);
                if (IsInvalidToken(response.StatusCode, reason))
                    invalid.Add(device.Token);
                else
                    logger.LogWarning("APNs refused a push ({Status} {Reason})", (int)response.StatusCode, reason);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Couldn't reach APNs");
            }
        }
        return invalid;
    }

    public static byte[] BuildPayload(PushMessage message)
    {
        var aps = new Dictionary<string, object>
        {
            ["alert"] = new Dictionary<string, string> { ["title"] = message.Title, ["body"] = message.Body },
            ["sound"] = "default",
        };
        if (message.Badge is { } badge) aps["badge"] = badge;
        if (!string.IsNullOrEmpty(message.ThreadId)) aps["thread-id"] = message.ThreadId;

        var root = new Dictionary<string, object> { ["aps"] = aps };
        foreach (var (key, value) in message.Data)
            root[key] = value;
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    /// <summary>410 Unregistered: the app was deleted. BadDeviceToken: a sandbox token sent to production or the reverse.</summary>
    public static bool IsInvalidToken(HttpStatusCode status, string? reason) =>
        status == HttpStatusCode.Gone || reason is "BadDeviceToken" or "Unregistered" or "DeviceTokenNotForTopic";

    private static string Host(string environment) =>
        string.Equals(environment, "sandbox", StringComparison.OrdinalIgnoreCase) ? SandboxHost : ProductionHost;

    private string ProviderToken()
    {
        var now = clock.GetUtcNow();
        lock (TokenLock)
        {
            if (_token is { } t && t.KeyId == _options.KeyId && now - t.IssuedAt < TokenLifetime)
                return t.Jwt;
            var jwt = Es256Jwt.Create(_options.TeamId!, _options.KeyId!, _options.PrivateKey!, now);
            _token = (_options.KeyId!, jwt, now);
            return jwt;
        }
    }

    private static async Task<string?> ReadReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body)) return null;
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("reason", out var reason) ? reason.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
