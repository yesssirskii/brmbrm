using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace BrmBrm.Controllers;

[DisableRateLimiting]
[Route("health")]
public class HealthController(BrmBrm.Data.AppDbContext db) : ApiControllerBase
{
    /// <summary>Liveness check.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        bool connected;
        try
        {
            connected = await db.Database.CanConnectAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            connected = false;
        }
        return connected
            ? Ok(new { status = "ok" })
            : StatusCode(StatusCodes.Status503ServiceUnavailable, new { status = "database_unreachable" });
    }
}
