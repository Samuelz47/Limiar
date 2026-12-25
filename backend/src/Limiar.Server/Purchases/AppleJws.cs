using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Purchases;

/// <summary>
/// Assinatura das JWS da App Store (03 §3.9.5, "Cadeia da Apple"): as conferências da biblioteca oficial da Apple. Confiança só na
/// Apple Root CA - G3 abaixo (pública, <c>www.apple.com/certificateauthority</c>), sem baixar certificado nem consultar revogação.
/// </summary>
public sealed class AppleJws(X509Certificate2 root)
{
    private const string LeafOid = "1.2.840.113635.100.6.11.1";
    private const string IntermediateOid = "1.2.840.113635.100.6.2.1";
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    public static AppleJws AppleRootG3() => new(X509Certificate2.CreateFromPem(RootG3));

    /// <summary>O conteúdo, se a assinatura fecha; senão <c>null</c>. <paramref name="signedAt"/> é o <c>signedDate</c>.</summary>
    public JsonElement? Read(string? jws, DateTimeOffset now, out DateTimeOffset signedAt)
    {
        signedAt = default;
        if (jws?.Split('.') is not [var h, var p, var s]) return null;
        try
        {
            using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(h));
            using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(p));
            if (header.RootElement.Text("alg") != "ES256" || payload.RootElement.Number("signedDate") is not { } ms) return null;
            signedAt = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            if (signedAt > now + ClockSkew) return null;
            if (!header.RootElement.TryGetProperty("x5c", out var x5c) || x5c.ValueKind != JsonValueKind.Array || x5c.GetArrayLength() != 3) return null;
            using var key = LeafKey([.. x5c.EnumerateArray().Select(c => Convert.FromBase64String(c.GetString()!))], signedAt);
            return key is not null && key.VerifyData(Encoding.ASCII.GetBytes(h + "." + p), Base64UrlEncoder.DecodeBytes(s), HashAlgorithmName.SHA256)
                ? payload.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException or InvalidOperationException) { return null; }
    }

    private ECDsa? LeafKey(byte[][] raw, DateTimeOffset at)
    {
        using var leaf = X509CertificateLoader.LoadCertificate(raw[0]);
        using var intermediate = X509CertificateLoader.LoadCertificate(raw[1]);
        if (!raw[2].AsSpan().SequenceEqual(root.RawDataMemory.Span)) return null;
        if (!Has(leaf, LeafOid) || !Has(intermediate, IntermediateOid)) return null;
        if (intermediate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault() is not { CertificateAuthority: true }) return null;

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.ExtraStore.Add(intermediate);
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTimeIgnored = false;
        chain.ChainPolicy.VerificationTime = at.UtcDateTime; // o histórico traz avisos antigos
        if (!chain.Build(leaf) || chain.ChainElements.Count != 3
            || !chain.ChainElements[1].Certificate.RawDataMemory.Span.SequenceEqual(intermediate.RawDataMemory.Span)) return null;
        return leaf.GetECDsaPublicKey() is { KeySize: 256 } key ? key : null;
    }

    private static bool Has(X509Certificate2 cert, string oid) => cert.Extensions.Any(e => e.Oid?.Value == oid);

    // Apple Root CA - G3, válida até 2039-04-30.
    // SHA-256: 63343ABFB89A6A03EBB57E9B3F5FA7BE7C4F5C756F3017B3A8C488C3653E9179
    private const string RootG3 = """
        -----BEGIN CERTIFICATE-----
        MIICQzCCAcmgAwIBAgIILcX8iNLFS5UwCgYIKoZIzj0EAwMwZzEbMBkGA1UEAwwS
        QXBwbGUgUm9vdCBDQSAtIEczMSYwJAYDVQQLDB1BcHBsZSBDZXJ0aWZpY2F0aW9u
        IEF1dGhvcml0eTETMBEGA1UECgwKQXBwbGUgSW5jLjELMAkGA1UEBhMCVVMwHhcN
        MTQwNDMwMTgxOTA2WhcNMzkwNDMwMTgxOTA2WjBnMRswGQYDVQQDDBJBcHBsZSBS
        b290IENBIC0gRzMxJjAkBgNVBAsMHUFwcGxlIENlcnRpZmljYXRpb24gQXV0aG9y
        aXR5MRMwEQYDVQQKDApBcHBsZSBJbmMuMQswCQYDVQQGEwJVUzB2MBAGByqGSM49
        AgEGBSuBBAAiA2IABJjpLz1AcqTtkyJygRMc3RCV8cWjTnHcFBbZDuWmBSp3ZHtf
        TjjTuxxEtX/1H7YyYl3J6YRbTzBPEVoA/VhYDKX1DyxNB0cTddqXl5dvMVztK517
        IDvYuVTZXpmkOlEKMaNCMEAwHQYDVR0OBBYEFLuw3qFYM4iapIqZ3r6966/ayySr
        MA8GA1UdEwEB/wQFMAMBAf8wDgYDVR0PAQH/BAQDAgEGMAoGCCqGSM49BAMDA2gA
        MGUCMQCD6cHEFl4aXTQY2e3v9GwOAEZLuN+yRhHFD/3meoyhpmvOwgPUnPWTxnS4
        at+qIxUCMG1mihDK1A3UT82NQz60imOlM27jbdoXt2QfyFMm+YhidDkLF1vLUagM
        6BgD56KyKA==
        -----END CERTIFICATE-----
        """;
}
