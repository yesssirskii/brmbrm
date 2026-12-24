using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BrmBrm.Common;

/// <summary>
/// Signs the short JWTs Apple's servers want (Maps Server API, APNs): ES256 with a .p8 key from the
/// Apple Developer account, the key id in the header and the team id as issuer.
/// </summary>
public static class Es256Jwt
{
    public static string Create(string teamId, string keyId, string privateKeyPem, DateTimeOffset now, TimeSpan? lifetime = null)
    {
        var header = new Dictionary<string, object> { ["alg"] = "ES256", ["kid"] = keyId, ["typ"] = "JWT" };
        var payload = new Dictionary<string, object> { ["iss"] = teamId, ["iat"] = now.ToUnixTimeSeconds() };
        if (lifetime is { } l)
            payload["exp"] = now.Add(l).ToUnixTimeSeconds();

        var unsigned = $"{Base64Url(JsonSerializer.SerializeToUtf8Bytes(header))}.{Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload))}";
        using var key = ECDsa.Create();
        key.ImportFromPem(NormalizePem(privateKeyPem));
        // JWS wants the raw r||s signature, which is .NET's default (IEEE P1363) format.
        var signature = key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256);
        return $"{unsigned}.{Base64Url(signature)}";
    }

    /// <summary>
    /// Railway and user-secrets sometimes keep a multi-line .p8 as one line with literal "\n"s, or
    /// without the PEM header at all. Accept all of those.
    /// </summary>
    public static string NormalizePem(string pem)
    {
        var text = pem.Replace("\\n", "\n").Trim();
        if (!text.Contains("-----BEGIN"))
            text = $"-----BEGIN PRIVATE KEY-----\n{text}\n-----END PRIVATE KEY-----";
        return text;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
