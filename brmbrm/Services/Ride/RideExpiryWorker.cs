namespace BrmBrm.Services;

/// <summary>Runs <see cref="RideService.ExpireStaleAsync"/> and <see cref="PayoutService.ProcessDueTransfersAsync"/> once a minute.</summary>
public class RideExpiryWorker(IServiceScopeFactory scopeFactory, ILogger<RideExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var expired = await scope.ServiceProvider.GetRequiredService<RideService>().ExpireStaleAsync(stoppingToken);
                if (expired > 0)
                    logger.LogInformation("Expired or closed {Count} stale ride(s)", expired);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Ride expiry run failed");
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var paid = await scope.ServiceProvider.GetRequiredService<PayoutService>().ProcessDueTransfersAsync(stoppingToken);
                if (paid > 0)
                    logger.LogInformation("Sent {Count} driver payout(s)", paid);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Driver payout run failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
