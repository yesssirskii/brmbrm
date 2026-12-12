namespace BrmBrm.Models;

/// <summary>APNs device token registered by the iOS app, used for push notifications.</summary>
public class DeviceToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public string Token { get; set; } = null!;
    public string Platform { get; set; } = "ios";

    /// <summary>"sandbox" for builds run from Xcode, "production" for TestFlight and the App Store. Picks the APNs host.</summary>
    public string Environment { get; set; } = DeviceEnvironments.Production;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

public static class DeviceEnvironments
{
    public const string Sandbox = "sandbox";
    public const string Production = "production";

    public static bool IsValid(string? value) => value is Sandbox or Production;
}
