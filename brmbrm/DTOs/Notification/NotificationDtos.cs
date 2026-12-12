using System.ComponentModel.DataAnnotations;
using BrmBrm.Models;
using BrmBrm.Models.Enums;

namespace BrmBrm.DTOs;

public record NotificationDto(Guid Id, NotificationType Type, string Title, string Body, Guid? RideId, Guid? CarId, DateTimeOffset CreatedAt, bool IsRead)
{
    public static NotificationDto From(Notification n) => new(n.Id, n.Type, n.Title, n.Body, n.RideId, n.CarId, n.CreatedAt, n.ReadAt is not null);
}

/// <summary>Environment: "sandbox" for Xcode builds, "production" (the default) for TestFlight and the App Store.</summary>
public record RegisterDeviceRequest(
    [Required, MaxLength(256), RegularExpression("^[0-9a-fA-F]{32,200}$", ErrorMessage = "Token must be the hex APNs device token.")] string Token,
    [RegularExpression("^(sandbox|production)$", ErrorMessage = "Environment must be sandbox or production.")] string? Environment = null);

public record UnreadCountDto(int Count);
