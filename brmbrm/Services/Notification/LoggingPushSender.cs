using BrmBrm.Interfaces;

namespace BrmBrm.Services;

/// <summary>Logs pushes instead of sending them. Used when no APNs key is configured (e.g. Local).</summary>
public class LoggingPushSender(ILogger<LoggingPushSender> logger) : IPushSender
{
    public Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<PushDevice> devices, PushMessage message, CancellationToken ct)
    {
        logger.LogInformation("Push to {DeviceCount} device(s): {Title} - {Body} (badge {Badge}) {@Data}",
            devices.Count, message.Title, message.Body, message.Badge, message.Data);
        return Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
