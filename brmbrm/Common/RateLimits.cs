using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BrmBrm.Common;

/// <summary>
/// Every request counts towards a general limit, per user when logged in and per IP address otherwise.
/// Some endpoints have a stricter one on top. Stripe's webhooks and /health have none.
/// </summary>
public static class RateLimits
{
    public const string Auth = "auth";
    public const string Uploads = "uploads";
    public const string Messages = "messages";
    public const string Quotes = "quotes";

    public static void Configure(RateLimiterOptions options, IConfiguration config)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, ct) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
            var problem = new ProblemDetails { Status = StatusCodes.Status429TooManyRequests, Title = "Too many requests. Wait a minute and try again." };
            problem.Extensions["code"] = "too_many_requests";
            await context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>()
                .TryWriteAsync(new ProblemDetailsContext { HttpContext = context.HttpContext, ProblemDetails = problem });
        };

        // Generous: many phones can share one mobile network address.
        var general = config.GetValue("RateLimiting:PermitsPerMinute", 300);
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => PerMinute(UserOrIp(http), general));

        // Always per IP: there's no user yet, and guessing passwords is what this is about.
        var auth = config.GetValue("RateLimiting:AuthPermitsPerMinute", 10);
        options.AddPolicy(Auth, http => PerMinute(Ip(http), auth));

        AddPerUser(Uploads, "RateLimiting:UploadsPerMinute", 20);
        AddPerUser(Messages, "RateLimiting:MessagesPerMinute", 30);
        AddPerUser(Quotes, "RateLimiting:QuotesPerMinute", 60); // each one can cost an Apple Maps call

        void AddPerUser(string policy, string key, int fallback)
        {
            var permits = config.GetValue(key, fallback);
            options.AddPolicy(policy, http => PerMinute(UserOrIp(http), permits));
        }
    }

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1) });

    private static string UserOrIp(HttpContext http) => http.User.FindFirst("sub")?.Value ?? Ip(http);

    private static string Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
