using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using BrmBrm.Common;
using BrmBrm.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace BrmBrm.Services;

/// <summary>
/// Driving routes from the Apple Maps Server API (https://developer.apple.com/documentation/applemapsserverapi).
/// A JWT signed with the Maps key is exchanged for a 30-minute access token, which is cached; routes are cached
/// for a few minutes too, so the quote and the booking that follows only cost one directions call.
/// </summary>
public class AppleMapsRouteService(
    HttpClient http,
    IOptions<AppleMapsOptions> options,
    IMemoryCache cache,
    TimeProvider clock,
    ILogger<AppleMapsRouteService> logger) : IRouteService
{
    private const string TokenCacheKey = "apple-maps-access-token";

    public async Task<DrivingRoute?> GetDrivingRouteAsync(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, CancellationToken ct)
    {
        var origin = Coordinate(fromLatitude, fromLongitude);
        var destination = Coordinate(toLatitude, toLongitude);
        var cacheKey = $"apple-maps-route:{origin}:{destination}";
        if (cache.TryGetValue(cacheKey, out DrivingRoute? cached))
            return cached;

        var token = await GetAccessTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://maps-api.apple.com/v1/directions?origin={origin}&destination={destination}&transportType=Automobile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            cache.Remove(TokenCacheKey);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            logger.LogWarning("Apple Maps directions failed with {Status}: {Body}", (int)response.StatusCode, body);
            throw ApiException.ServiceUnavailable("Couldn't calculate the route right now. Please try again.", "route_unavailable");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        DrivingRoute? route = null;
        if (json.RootElement.TryGetProperty("routes", out var routes) && routes.GetArrayLength() > 0)
        {
            var first = routes[0];
            var meters = first.GetProperty("distanceMeters").GetDouble();
            var seconds = first.TryGetProperty("durationSeconds", out var d) ? d.GetDouble()
                : first.TryGetProperty("expectedTravelTimeSeconds", out var e) ? e.GetDouble()
                : meters / 1000 / 60 * 3600; // fall back to 60 km/h
            route = new DrivingRoute(meters, seconds);
        }

        cache.Set(cacheKey, route, TimeSpan.FromMinutes(10));
        return route;
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(TokenCacheKey, out string? token) && token is not null)
            return token;

        var o = options.Value;
        var jwt = Es256Jwt.Create(o.TeamId!, o.KeyId!, o.PrivateKey!, clock.GetUtcNow(), TimeSpan.FromMinutes(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://maps-api.apple.com/v1/token");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            logger.LogError("Apple Maps token request failed with {Status}: {Body}", (int)response.StatusCode, body);
            throw ApiException.ServiceUnavailable("Couldn't calculate the route right now. Please try again.", "route_unavailable");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        token = json.RootElement.GetProperty("accessToken").GetString()!;
        var expiresIn = json.RootElement.TryGetProperty("expiresInSeconds", out var e) ? e.GetInt32() : 1800;
        cache.Set(TokenCacheKey, token, TimeSpan.FromSeconds(Math.Max(60, expiresIn - 120)));
        return token;
    }

    /// <summary>~11 m precision: close enough for a route, and repeated quotes for the same pins hit the cache.</summary>
    private static string Coordinate(double latitude, double longitude) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Round(latitude, 4)},{Math.Round(longitude, 4)}");
}
