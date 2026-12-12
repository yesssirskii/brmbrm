using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrmBrm.Common;
using BrmBrm.Interfaces;
using BrmBrm.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BrmBrm.Tests;

public class ApnsPushSenderTests
{
    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return respond(request);
        }
    }

    private static ApnsPushSender CreateSender(RecordingHandler handler)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = Options.Create(new ApnsOptions
        {
            TeamId = "TEAM123456",
            KeyId = "KEY1234567",
            BundleId = "net.joyridr-ios",
            PrivateKey = key.ExportPkcs8PrivateKeyPem(),
        });
        return new ApnsPushSender(new HttpClient(handler), options, TimeProvider.System, NullLogger<ApnsPushSender>.Instance);
    }

    private static readonly PushMessage Message = new("Ride confirmed", "See you Saturday",
        new Dictionary<string, string> { ["type"] = "RideConfirmed", ["rideId"] = "abc" }, Badge: 3, ThreadId: "abc");

    [Fact]
    public async Task Sends_each_device_to_its_own_APNs_host_with_the_required_headers()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var invalid = await CreateSender(handler).SendAsync(
            [new PushDevice("aaaa", "sandbox"), new PushDevice("bbbb", "production")], Message, CancellationToken.None);

        Assert.Empty(invalid);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://api.sandbox.push.apple.com/3/device/aaaa", handler.Requests[0].Request.RequestUri!.ToString());
        Assert.Equal("https://api.push.apple.com/3/device/bbbb", handler.Requests[1].Request.RequestUri!.ToString());

        var request = handler.Requests[0].Request;
        Assert.Equal(HttpVersion.Version20, request.Version);
        Assert.Equal("bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(3, request.Headers.Authorization.Parameter!.Split('.').Length);
        Assert.Equal("net.joyridr-ios", request.Headers.GetValues("apns-topic").Single());
        Assert.Equal("alert", request.Headers.GetValues("apns-push-type").Single());
        Assert.Equal("10", request.Headers.GetValues("apns-priority").Single());
    }

    [Fact]
    public async Task Payload_has_alert_badge_thread_and_the_routing_data()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await CreateSender(handler).SendAsync([new PushDevice("aaaa", "production")], Message, CancellationToken.None);

        using var json = JsonDocument.Parse(handler.Requests.Single().Body);
        var aps = json.RootElement.GetProperty("aps");
        Assert.Equal("Ride confirmed", aps.GetProperty("alert").GetProperty("title").GetString());
        Assert.Equal("See you Saturday", aps.GetProperty("alert").GetProperty("body").GetString());
        Assert.Equal(3, aps.GetProperty("badge").GetInt32());
        Assert.Equal("abc", aps.GetProperty("thread-id").GetString());
        Assert.Equal("default", aps.GetProperty("sound").GetString());
        Assert.Equal("abc", json.RootElement.GetProperty("rideId").GetString());
        Assert.Equal("RideConfirmed", json.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Reports_tokens_Apple_no_longer_accepts()
    {
        var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath.EndsWith("gone")
            ? new HttpResponseMessage(HttpStatusCode.Gone) { Content = new StringContent("""{"reason":"Unregistered"}""", Encoding.UTF8) }
            : request.RequestUri.AbsolutePath.EndsWith("wrongenv")
                ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"reason":"BadDeviceToken"}""", Encoding.UTF8) }
                : new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("""{"reason":"TooManyRequests"}""", Encoding.UTF8) });

        var invalid = await CreateSender(handler).SendAsync(
            [new PushDevice("gone", "production"), new PushDevice("wrongenv", "production"), new PushDevice("busy", "production")],
            Message, CancellationToken.None);

        Assert.Equal(["gone", "wrongenv"], invalid.Order());
    }

    [Fact]
    public void Badge_and_thread_are_left_out_when_not_given()
    {
        var payload = ApnsPushSender.BuildPayload(new PushMessage("Hi", "There", new Dictionary<string, string>()));
        using var json = JsonDocument.Parse(payload);
        var aps = json.RootElement.GetProperty("aps");
        Assert.False(aps.TryGetProperty("badge", out _));
        Assert.False(aps.TryGetProperty("thread-id", out _));
    }
}
