using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Limiar.Server.Ads;

/// <summary>Os campos do callback SSV do AdMob, depois da assinatura verificada. Texto já decodificado da URL.</summary>
public sealed record SsvCallback(
    string AdNetwork, string AdUnit, string CustomData, string RewardAmount, string RewardItem,
    long TimestampMs, string TransactionId, string UserId, long KeyId);

public enum SsvVerdict
{
    /// <summary>Assinatura do Google válida e os campos obrigatórios presentes.</summary>
    Valid,
    /// <summary>Query fora do formato (sem <c>signature</c>/<c>key_id</c> no fim, campo repetido ou faltando, longa demais).</summary>
    Malformed,
    /// <summary><c>key_id</c> que o Google não publica (mesmo depois de recarregar as chaves).</summary>
    UnknownKey,
    BadSignature,
    /// <summary>Sem chave nenhuma (a busca falhou e não há cache): o Google deve repetir depois.</summary>
    KeysUnavailable,
}

public sealed record SsvVerification(SsvVerdict Verdict, SsvCallback? Callback = null);

/// <summary>Fonte das chaves públicas do AdMob: <c>keyId</c> → SubjectPublicKeyInfo DER (ECDSA P-256).</summary>
public interface IAdMobKeySource
{
    Task<IReadOnlyDictionary<long, byte[]>> FetchAsync(CancellationToken ct);
}

/// <summary>
/// Chaves de <c>https://www.gstatic.com/admob/reward/verifier-keys.json</c> (<c>{"keys":[{"keyId":…,"base64":"…"}]}</c>).
/// Só HTTP e parse; o cache é do <see cref="AdMobKeyCache"/>. Resposta limitada a 64 KB e 10 s.
/// </summary>
public sealed class GoogleAdMobKeySource(HttpClient http, Uri url) : IAdMobKeySource
{
    public const string DefaultUrl = "https://www.gstatic.com/admob/reward/verifier-keys.json";

    public static HttpClient CreateClient() => new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 64 * 1024,
    };

    public async Task<IReadOnlyDictionary<long, byte[]>> FetchAsync(CancellationToken ct)
    {
        var json = await http.GetStringAsync(url, ct);
        return Parse(json);
    }

    /// <summary>Lê o JSON das chaves; ignora entrada sem <c>keyId</c>/<c>base64</c> ou que não seja uma chave EC P-256.</summary>
    public static IReadOnlyDictionary<long, byte[]> Parse(string json)
    {
        var keys = new Dictionary<long, byte[]>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("keys", out var list) || list.ValueKind != JsonValueKind.Array) return keys;
        foreach (var k in list.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Object
                || !k.TryGetProperty("keyId", out var id) || !id.TryGetInt64(out var keyId)
                || !k.TryGetProperty("base64", out var b64) || b64.ValueKind != JsonValueKind.String) continue;
            byte[] spki;
            try { spki = Convert.FromBase64String(b64.GetString()!); }
            catch (FormatException) { continue; }
            if (IsP256(spki)) keys[keyId] = spki;
        }
        return keys;
    }

    internal static bool IsP256(byte[] spki)
    {
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(spki, out _);
            return ec.KeySize == 256;
        }
        catch (CryptographicException) { return false; }
    }
}

/// <summary>
/// Cache das chaves do AdMob (02 §3.4: 24 h). <c>key_id</c> desconhecido recarrega no máximo 1× por minuto (quem forja
/// <c>key_id</c> aleatório não faz a api martelar o Google). Busca que falha mantém o cache antigo, se houver.
/// Só bytes no cache: cada verificação cria o próprio <see cref="ECDsa"/> (a instância não é segura entre threads).
/// </summary>
public sealed class AdMobKeyCache(IAdMobKeySource source, TimeProvider time, ILogger<AdMobKeyCache> logger)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);
    public static readonly TimeSpan MinRefreshInterval = TimeSpan.FromMinutes(1);

    private sealed record Snapshot(IReadOnlyDictionary<long, byte[]> Keys, DateTimeOffset LoadedAt);

    private readonly SemaphoreSlim _refresh = new(1, 1);
    private volatile Snapshot _snapshot = new(new Dictionary<long, byte[]>(), DateTimeOffset.MinValue);
    private long _triedAtTicks = DateTimeOffset.MinValue.UtcTicks;

    private DateTimeOffset TriedAt => new(Interlocked.Read(ref _triedAtTicks), TimeSpan.Zero);

    /// <summary>A chave do <paramref name="keyId"/>, ou <c>null</c> se o Google não a publica; <c>Empty</c> = sem chave nenhuma.</summary>
    public async Task<(byte[]? Key, bool Empty)> GetAsync(long keyId, CancellationToken ct)
    {
        var snap = _snapshot;
        if (time.GetUtcNow() - snap.LoadedAt < MaxAge && snap.Keys.TryGetValue(keyId, out var hit)) return (hit, false);
        snap = await RefreshAsync(keyId, ct); // vencido (24 h) ou key_id novo: espera a busca em andamento, se houver
        return (snap.Keys.TryGetValue(keyId, out var key) ? key : null, snap.Keys.Count == 0);
    }

    private async Task<Snapshot> RefreshAsync(long keyId, CancellationToken ct)
    {
        await _refresh.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var snap = _snapshot;
            if (now - snap.LoadedAt < MaxAge && snap.Keys.ContainsKey(keyId)) return snap; // outra chamada acabou de carregar
            if (now - TriedAt < MinRefreshInterval) return snap; // buscou (ou falhou) há menos de 1 min: no máximo 1×/min
            Interlocked.Exchange(ref _triedAtTicks, now.UtcTicks);
            try
            {
                var keys = await source.FetchAsync(ct);
                if (keys.Count == 0) { AdsLog.KeysEmpty(logger); return snap; }
                _snapshot = snap = new Snapshot(keys, now);
                AdsLog.KeysLoaded(logger, keys.Count);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                AdsLog.KeysFetchFailed(logger, e.GetType().Name, snap.Keys.Count);
            }
            return snap;
        }
        finally { _refresh.Release(); }
    }
}

/// <summary>
/// Verificação do callback SSV do AdMob (02 §3.4 passo 1, 04 A4): ECDSA P-256/SHA-256 com as chaves públicas do Google.
/// Não toca o banco: o endpoint só consulta o PostgreSQL depois de <see cref="SsvVerdict.Valid"/>.
/// <para>
/// O conteúdo assinado é a query <b>crua</b>, do primeiro caractere depois do <c>?</c> até antes de <c>&amp;signature=</c>;
/// <c>signature</c> (base64url, DER) e <c>key_id</c> são sempre os dois últimos parâmetros.
/// </para>
/// </summary>
public sealed class SsvVerifier(AdMobKeyCache keys)
{
    /// <summary>Teto da query (o callback real tem poucas centenas de caracteres): limita o custo antes da criptografia.</summary>
    public const int MaxQueryLength = 4096;

    private const string SignatureMarker = "&signature=";

    public async Task<SsvVerification> VerifyAsync(string? rawQuery, CancellationToken ct)
    {
        if (!TrySplit(rawQuery, out var content, out var signature, out var keyId)) return new(SsvVerdict.Malformed);

        var (key, empty) = await keys.GetAsync(keyId, ct);
        if (key is null) return new(empty ? SsvVerdict.KeysUnavailable : SsvVerdict.UnknownKey);
        if (!Verify(key, content, signature)) return new(SsvVerdict.BadSignature);

        return TryParseFields(content, keyId, out var callback) ? new(SsvVerdict.Valid, callback) : new(SsvVerdict.Malformed);
    }

    internal static bool Verify(byte[] spki, string content, byte[] signature)
    {
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(spki, out _);
            return ec.VerifyData(Encoding.UTF8.GetBytes(content), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>Separa o conteúdo assinado, a assinatura e o <c>key_id</c> (que precisam ser os dois últimos parâmetros).</summary>
    internal static bool TrySplit(string? rawQuery, out string content, out byte[] signature, out long keyId)
    {
        content = "";
        signature = [];
        keyId = 0;
        if (string.IsNullOrEmpty(rawQuery) || rawQuery.Length > MaxQueryLength) return false;
        var query = rawQuery[0] == '?' ? rawQuery[1..] : rawQuery;

        var at = query.IndexOf(SignatureMarker, StringComparison.Ordinal);
        if (at <= 0) return false;
        content = query[..at];
        var tail = query[(at + 1)..].Split('&');
        if (tail.Length != 2 || !tail[0].StartsWith("signature=", StringComparison.Ordinal)
            || !tail[1].StartsWith("key_id=", StringComparison.Ordinal)) return false;

        if (!long.TryParse(tail[1].AsSpan("key_id=".Length), NumberStyles.None, CultureInfo.InvariantCulture, out keyId)) return false;
        var sig = Uri.UnescapeDataString(tail[0]["signature=".Length..]);
        return TryBase64Url(sig, out signature) && signature.Length is >= 8 and <= 128;
    }

    private static bool TryBase64Url(string s, out byte[] bytes)
    {
        bytes = [];
        if (s.Length == 0 || s.Length > 256) return false;
        var b64 = s.TrimEnd('=').Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + ((4 - (b64.Length % 4)) % 4), '=');
        try { bytes = Convert.FromBase64String(b64); return true; }
        catch (FormatException) { return false; }
    }

    private static bool TryParseFields(string content, long keyId, out SsvCallback? callback)
    {
        callback = null;
        var q = QueryHelpers.ParseQuery("?" + content);
        if (q.Values.Any(v => v.Count != 1)) return false; // parâmetro repetido: ambíguo, recusado

        string Get(string name) => q.TryGetValue(name, out var v) ? v.ToString() : "";
        var transactionId = Get("transaction_id");
        var userId = Get("user_id");
        var customData = Get("custom_data");
        if (transactionId.Length == 0 || userId.Length == 0 || customData.Length == 0) return false;
        if (!long.TryParse(Get("timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out var ts)) return false;

        callback = new SsvCallback(Get("ad_network"), Get("ad_unit"), customData, Get("reward_amount"), Get("reward_item"),
            ts, transactionId, userId, keyId);
        return true;
    }
}
