using System.Net;
using System.Text.Json;
using Limiar.Server.Auth;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Purchases;

/// <summary>
/// Quem mandou o push do Pub/Sub (03 §3.9.7): JWT do Google em RS256, com o nosso <c>aud</c> e a nossa conta de push. Chaves em cache
/// por 6 h; <c>kid</c> desconhecido recarrega no máximo 1× por minuto; busca que falha mantém as antigas.
/// </summary>
public sealed class GooglePushVerifier(StoreHttp http, GooglePurchaseOptions options, TimeProvider time, ILogger<GooglePushVerifier> log) : IDisposable
{
    private static readonly Uri CertsUrl = new("https://www.googleapis.com/oauth2/v3/certs");
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(6), RetryAfter = TimeSpan.FromMinutes(1);
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly SemaphoreSlim _load = new(1, 1);
    private IReadOnlyDictionary<string, SecurityKey> _keys = new Dictionary<string, SecurityKey>();
    private DateTimeOffset _loadedAt = DateTimeOffset.MinValue, _triedAt = DateTimeOffset.MinValue;

    /// <summary><see cref="StoreVerdict.Unavailable"/>: nenhuma chave ainda; a loja repete.</summary>
    public async Task<StoreVerdict> VerifyAsync(string? authorization, CancellationToken ct)
    {
        if (authorization is not { Length: > 7 and < 8192 } || !authorization.StartsWith("Bearer ", StringComparison.Ordinal)) return StoreVerdict.Invalid;
        var token = authorization["Bearer ".Length..];
        string kid;
        try
        {
            var read = _handler.ReadJsonWebToken(token);
            if (read.Alg != SecurityAlgorithms.RsaSha256 || read.Kid is not { Length: > 0 }) return StoreVerdict.Invalid;
            kid = read.Kid;
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException) { return StoreVerdict.Invalid; }

        if (!_keys.ContainsKey(kid) || time.GetUtcNow() - _loadedAt > CacheFor) await LoadAsync(ct);
        if (_keys.Count == 0) return StoreVerdict.Unavailable;
        if (!_keys.TryGetValue(kid, out var key)) return StoreVerdict.Invalid;

        var now = time.GetUtcNow().UtcDateTime;
        var result = await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuers = ["https://accounts.google.com", "accounts.google.com"],
            ValidAudience = options.PushAudience,
            IssuerSigningKey = key,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            LifetimeValidator = (_, expires, _, _) => expires is { } e && e > now.AddSeconds(-30) && e < now.AddHours(2),
        });
        return result.IsValid && result.Claims.TryGetValue("email", out var email) && email as string == options.PushServiceAccount
            && result.Claims.TryGetValue("email_verified", out var verified) && verified is true or "true"
            ? StoreVerdict.Found : StoreVerdict.Invalid;
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        await _load.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            if (now - _triedAt < RetryAfter) return;
            _triedAt = now;
            using var request = new HttpRequestMessage(HttpMethod.Get, CertsUrl);
            using var response = await http.SendAsync(request, StoreCalls.MaxResponseBytes, ct);
            if (response?.StatusCode != HttpStatusCode.OK) { PurchaseLog.StoreUnexpected(log, "google", "chaves do push"); return; }
            var set = new JsonWebKeySet(await response.Content.ReadAsStringAsync(ct));
            var keys = set.Keys.Where(k => k is { Kty: "RSA", Kid.Length: > 0 }).ToDictionary(k => k.Kid, SecurityKey (k) => k);
            if (keys.Count > 0) (_keys, _loadedAt) = (keys, now);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException) { PurchaseLog.StoreUnexpected(log, "google", "chaves do push ilegíveis"); }
        finally { _load.Release(); }
    }

    public void Dispose() => _load.Dispose();
}
