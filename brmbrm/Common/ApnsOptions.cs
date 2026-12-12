namespace BrmBrm.Common;

/// <summary>
/// Apple Push Notification service credentials, bound from the "Apns" config section. Create a key with
/// "Apple Push Notifications service (APNs)" enabled in the Apple Developer account. When
/// <see cref="PrivateKey"/> is empty, pushes are only written to the log.
/// </summary>
public class ApnsOptions
{
    public const string SectionName = "Apns";

    public string? TeamId { get; set; }
    public string? KeyId { get; set; }

    /// <summary>The app's bundle id, sent as the apns-topic.</summary>
    public string BundleId { get; set; } = "net.joyridr-ios";

    /// <summary>Contents of the .p8 file (PEM). Never commit it: user-secrets locally, Apns__PrivateKey on Railway.</summary>
    public string? PrivateKey { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(TeamId) && !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(PrivateKey);
}
