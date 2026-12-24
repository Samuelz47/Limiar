using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Limiar.Server.Auth;

/// <summary>
/// Prova do Game Center (03 §3.8.2): a assinatura da Apple sobre <c>teamPlayerId ‖ bundle id ‖ timestamp ‖ salt</c>. O bundle id é o da
/// configuração, nunca o do app. Os passos seguem a numeração da spec.
/// </summary>
public sealed partial class GameCenterVerifier(
    StoreHttp http, AppleGamesOptions options, AppleTrust trust, ProofLedger proofs, TimeProvider time, ILogger<GameCenterVerifier> log)
    : IStoreProofVerifier
{
    public const int MaxCertificateBytes = 8 * 1024;
    public const int MaxCachedCertificates = 8;
    private static readonly TimeSpan MaxCache = TimeSpan.FromHours(24);
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxAhead = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, (byte[] PublicKey, DateTimeOffset Until)> _keys = new(StringComparer.Ordinal);

    public string Provider => "apple";

    internal sealed record Proof(string TeamPlayerId, string PublicKeyUrl, string Signature, string Salt, long Timestamp);

    public Func<CancellationToken, Task<StoreProof>>? Prepare(JsonElement proof)
    {
        // 1. Formato.
        if (StrictJson.Read<Proof>(proof) is not { } p || !PlayerIdText().IsMatch(p.TeamPlayerId) || p.Timestamp < 0
            || p.PublicKeyUrl.Length > 256 || Decode(p.Signature, 256, 1024) is not { } signature || Decode(p.Salt, 1, 64) is not { } salt)
            return null;
        return ct => VerifyAsync(p, signature, salt, ct);
    }

    private async Task<StoreProof> VerifyAsync(Proof p, byte[] signature, byte[] salt, CancellationToken ct)
    {
        // 2. Id utilizável: formato fechado. Cobre os ids genéricos (UnknownID) e impede que parte do bundle passe por fim do id.
        if (!UsablePlayerId().IsMatch(p.TeamPlayerId))
        {
            UnusableId(log, p.TeamPlayerId.Length);
            return StoreProof.Invalid;
        }
        // 3. Validade.
        var now = time.GetUtcNow();
        if (p.Timestamp < (now - MaxAge).ToUnixTimeMilliseconds() || p.Timestamp > (now + MaxAhead).ToUnixTimeMilliseconds()) return StoreProof.Invalid;
        // 4. Endereço da chave, antes de qualquer acesso à rede.
        if (!KeyUrl().IsMatch(p.PublicKeyUrl))
        {
            BadKeyUrl(log);
            return StoreProof.Invalid;
        }
        // 5. Chave da Apple.
        var (verdict, publicKey) = await GetKeyAsync(p.PublicKeyUrl, now, ct);
        if (publicKey is null) return new StoreProof(verdict);
        // 6. Assinatura e app certo.
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        if (!rsa.VerifyData(SignedPayload(p.TeamPlayerId, options.BundleId, p.Timestamp, salt), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            return StoreProof.Invalid;
        // 7. Repetição.
        return proofs.TryReserve(signature) is { } lease ? new StoreProof(ProofVerdict.Valid, p.TeamPlayerId, lease) : new StoreProof(ProofVerdict.Used);
    }

    internal static byte[] SignedPayload(string teamPlayerId, string bundleId, long timestamp, byte[] salt)
    {
        var stamp = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(stamp, (ulong)timestamp);
        return [.. Encoding.UTF8.GetBytes(teamPlayerId), .. Encoding.UTF8.GetBytes(bundleId), .. stamp, .. salt];
    }

    private async Task<(ProofVerdict Verdict, byte[]? PublicKey)> GetKeyAsync(string url, DateTimeOffset now, CancellationToken ct)
    {
        if (_keys.TryGetValue(url, out var cached) && cached.Until > now) return (ProofVerdict.Valid, cached.PublicKey);
        byte[] raw;
        TimeSpan? maxAge;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await http.SendAsync(request, MaxCertificateBytes, ct);
            if (response is null) return (ProofVerdict.Unavailable, null);
            if (response.StatusCode != HttpStatusCode.OK) // inclui o redirecionamento, que não é seguido
            {
                BadKeyUrl(log);
                return (ProofVerdict.Invalid, null);
            }
            raw = await response.Content.ReadAsByteArrayAsync(ct);
            maxAge = response.Headers.CacheControl?.MaxAge;
        }
        catch (InvalidDataException)
        {
            BadCertificate(log, "maior que 8 KB");
            return (ProofVerdict.Invalid, null);
        }

        if (trust.Check(raw, now, out var publicKey, out var expires) is { } problem)
        {
            BadCertificate(log, problem);
            return (ProofVerdict.Invalid, null);
        }
        var keep = maxAge is { } age ? (age < MaxCache ? age : MaxCache) : TimeSpan.Zero;
        foreach (var (old, entry) in _keys) if (entry.Until <= now) _keys.TryRemove(old, out _);
        if (keep > TimeSpan.Zero && _keys.Count < MaxCachedCertificates)
            _keys[url] = (publicKey!, now + keep < expires ? now + keep : expires);
        return (ProofVerdict.Valid, publicKey);
    }

    private static byte[]? Decode(string text, int min, int max)
    {
        if (text.Length > max * 2) return null;
        var buffer = new byte[text.Length];
        return Convert.TryFromBase64String(text, buffer, out var n) && n >= min && n <= max ? buffer[..n] : null;
    }

    [GeneratedRegex(@"^[\x21-\x7E]{8,255}\z")]
    private static partial Regex PlayerIdText();

    /// <summary>
    /// <b>Premissa até a prova em iPhone (P-540):</b> <c>T:_</c> e 32 dígitos hexadecimais. Id em outro formato é recusado (log 4721,
    /// só com o tamanho), então um engano aqui deixa o iOS sem vínculo, e nunca entrega a conta errada.
    /// </summary>
    [GeneratedRegex(@"^T:_[0-9a-f]{32}\z")]
    private static partial Regex UsablePlayerId();

    [GeneratedRegex(@"^https://static\.gc\.apple\.com/public-key/[A-Za-z0-9-]{1,64}\.cer\z")]
    private static partial Regex KeyUrl();

    [LoggerMessage(EventId = 4721, EventName = "GameCenterUnusableId", Level = LogLevel.Warning,
        Message = "Game Center: teamPlayerId fora do formato aceito ({Length} caracteres); recusado (P-540)")]
    private static partial void UnusableId(ILogger logger, int length);

    [LoggerMessage(EventId = 4722, EventName = "GameCenterBadKeyUrl", Level = LogLevel.Warning,
        Message = "Game Center: endereço da chave recusado (fora de static.gc.apple.com, inexistente ou redirecionado)")]
    private static partial void BadKeyUrl(ILogger logger);

    [LoggerMessage(EventId = 4723, EventName = "GameCenterBadCertificate", Level = LogLevel.Error,
        Message = "Game Center: o certificado publicado pela Apple foi recusado ({Reason}). Se a Apple trocou de autoridade, atualize AppleTrust")]
    private static partial void BadCertificate(ILogger logger, string reason);
}
