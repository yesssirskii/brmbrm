namespace BrmBrm.Common;

/// <summary>
/// Apple Maps Server API credentials, bound from the "AppleMaps" config section. Create a Maps ID and a
/// key with MapKit enabled in the Apple Developer account. When <see cref="PrivateKey"/> is empty, a rough
/// straight-line estimate is used instead (fine for Local, not for real prices).
/// </summary>
public class AppleMapsOptions
{
    public const string SectionName = "AppleMaps";

    public string? TeamId { get; set; }
    public string? KeyId { get; set; }

    /// <summary>Contents of the .p8 file (PEM). Never commit it: user-secrets locally, AppleMaps__PrivateKey on Railway.</summary>
    public string? PrivateKey { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(TeamId) && !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(PrivateKey);
}
