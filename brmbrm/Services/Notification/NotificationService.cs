using BrmBrm.Data;
using BrmBrm.DTOs;
using BrmBrm.Interfaces;
using BrmBrm.Models;
using BrmBrm.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace BrmBrm.Services;

/// <summary>
/// Sending: call <see cref="Add"/> while making changes (the notification is saved in the same
/// transaction), then <see cref="SendPushesAsync"/> after SaveChanges succeeds.
/// Also serves the in-app inbox and APNs device registration.
/// </summary>
public class NotificationService(AppDbContext db, IPushSender pushSender, TimeProvider clock, ILogger<NotificationService> logger)
{
    private readonly List<Notification> _pending = [];

    /// <summary>Texts come from <see cref="NotificationTexts"/>, in the language of the person who gets them.</summary>
    public void Add(User to, NotificationType type, NotificationText text, Guid? rideId = null, Guid? carId = null)
    {
        var notification = new Notification { UserId = to.Id, Type = type, Title = text.Title, Body = text.Body, RideId = rideId, CarId = carId };
        db.Notifications.Add(notification);
        _pending.Add(notification);
    }

    public async Task SendPushesAsync(CancellationToken ct)
    {
        var toSend = _pending.ToList();
        _pending.Clear();

        foreach (var notification in toSend)
        {
            var data = new Dictionary<string, string>
            {
                ["notificationId"] = notification.Id.ToString(),
                ["type"] = notification.Type.ToString(),
            };
            if (notification.RideId is not null) data["rideId"] = notification.RideId.Value.ToString();
            if (notification.CarId is not null) data["carId"] = notification.CarId.Value.ToString();

            await PushAsync(notification.UserId, notification.Title, notification.Body, data, ct,
                threadId: notification.RideId?.ToString());
        }
    }

    /// <summary>
    /// Sends a push to all of the user's devices without creating an inbox notification
    /// (used for chat messages). The app icon badge is set to the unread inbox count.
    /// Never throws: a failed push must not fail the request.
    /// </summary>
    /// <summary>Forgets pushes for changes that weren't saved after all.</summary>
    public void DiscardPending() => _pending.Clear();

    public async Task PushAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct,
        string? threadId = null)
    {
        try
        {
            var devices = await db.DeviceTokens.Where(d => d.UserId == userId)
                .Select(d => new PushDevice(d.Token, d.Environment)).ToListAsync(ct);
            if (devices.Count == 0)
                return;

            var unread = await db.Notifications.CountAsync(n => n.UserId == userId && n.ReadAt == null, ct);
            var invalid = await pushSender.SendAsync(devices, new PushMessage(title, body, data, unread, threadId), ct);
            if (invalid.Count > 0)
            {
                await db.DeviceTokens.Where(d => invalid.Contains(d.Token)).ExecuteDeleteAsync(ct);
                logger.LogInformation("Removed {Count} device token(s) APNs no longer accepts", invalid.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to send push to user {UserId}", userId);
        }
    }

    // ---- inbox ----

    public async Task<PagedResult<NotificationDto>> ListAsync(Guid userId, bool unreadOnly, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.Notifications.Where(n => n.UserId == userId);
        if (unreadOnly)
            query = query.Where(n => n.ReadAt == null);

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(n => n.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return new PagedResult<NotificationDto>(items.Select(NotificationDto.From).ToList(), page, pageSize, total);
    }

    public async Task<UnreadCountDto> GetUnreadCountAsync(Guid userId, CancellationToken ct) =>
        new(await db.Notifications.CountAsync(n => n.UserId == userId && n.ReadAt == null, ct));

    public async Task MarkReadAsync(Guid userId, Guid notificationId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Notifications.Where(n => n.Id == notificationId && n.UserId == userId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
    }

    public async Task MarkAllReadAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Notifications.Where(n => n.UserId == userId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
    }

    /// <summary>Deletes every notification in the user's inbox.</summary>
    public async Task ClearAllAsync(Guid userId, CancellationToken ct) =>
        await db.Notifications.Where(n => n.UserId == userId).ExecuteDeleteAsync(ct);

    // ---- devices ----

    public async Task RegisterDeviceAsync(Guid userId, string token, string environment, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        token = token.ToLowerInvariant();
        // A device token belongs to whoever logged in on that phone most recently.
        var device = await db.DeviceTokens.FirstOrDefaultAsync(d => d.Token == token, ct);
        if (device is null)
            db.DeviceTokens.Add(new DeviceToken { UserId = userId, Token = token, Environment = environment, LastSeenAt = now });
        else
        {
            device.UserId = userId;
            device.Environment = environment;
            device.LastSeenAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task UnregisterDeviceAsync(Guid userId, string token, CancellationToken ct) =>
        await db.DeviceTokens.Where(d => d.Token == token.ToLowerInvariant() && d.UserId == userId).ExecuteDeleteAsync(ct);
}
