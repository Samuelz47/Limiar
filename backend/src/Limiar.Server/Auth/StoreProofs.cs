using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Limiar.Server.Auth;

public enum ProofVerdict
{
    Valid,
    /// <summary>Falsa, vencida, de outro app ou com id inutilizável.</summary>
    Invalid,
    /// <summary>A mesma prova já teve efeito, ou outro pedido a está usando agora.</summary>
    Used,
    /// <summary>A loja não respondeu, ou recusou a <b>nossa</b> credencial.</summary>
    Unavailable,
}

/// <summary>
/// Resultado de uma prova. <c>PlayerId</c> é o id em claro: só serve para o HMAC (03 §3.8, regra 5) e nunca vai a log nem ao
/// banco. <c>Lease</c>: reserva da prova da Apple, que quem chama marca como usada quando houver efeito.
/// </summary>
public sealed record StoreProof(ProofVerdict Verdict, string? PlayerId = null, ProofLease? Lease = null) : IDisposable
{
    public static readonly StoreProof Invalid = new(ProofVerdict.Invalid);
    public static readonly StoreProof Unavailable = new(ProofVerdict.Unavailable);

    public void Dispose() => Lease?.Dispose();
}

/// <summary>Confirma com a loja quem é o jogador (03 §3.8.1 e §3.8.2).</summary>
public interface IStoreProofVerifier
{
    string Provider { get; }

    /// <summary>Confere só o formato: <c>null</c> = pedido inválido (<c>400</c>); senão, a verificação pronta para rodar.</summary>
    Func<CancellationToken, Task<StoreProof>>? Prepare(JsonElement proof);
}

/// <summary>
/// O <see cref="HttpClient"/> das lojas: sem redirecionamento, sem cookie, e sem o log do <c>IHttpClientFactory</c>. Prazo de 5 s por
/// chamada.
/// </summary>
public sealed class StoreHttp(HttpMessageHandler? handler = null)
{
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan }; // o prazo é o de SendAsync, que cobre também o corpo

    /// <summary>
    /// Resposta com o corpo já lido, até <paramref name="maxBytes"/>. <c>null</c>: rede, prazo, <c>5xx</c> ou <c>429</c>. Corpo grande
    /// demais: <see cref="InvalidDataException"/>.
    /// </summary>
    public async Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, int maxBytes, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CallTimeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is >= 500 or 429)
            {
                response.Dispose();
                return null;
            }
            await response.Content.LoadIntoBufferAsync(maxBytes, timeout.Token);
            return response;
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            response?.Dispose();
            throw new InvalidDataException("Resposta da loja maior que o limite.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            response?.Dispose();
            return null;
        }
    }
}

/// <summary>JSON estrito (04 A1, regra 4): campo extra, faltando, nulo ou de tipo errado é recusado.</summary>
internal static class StrictJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        AllowDuplicateProperties = false,
    };

    public static T? Read<T>(JsonElement element) where T : class
    {
        try { return element.Deserialize<T>(Options); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Provas da Apple em uso ou já usadas (03 §3.8.2, passo 7), por 10 min: cobre a janela de validade do <c>timestamp</c>. Só o
/// SHA-256 da assinatura, só em memória.
/// </summary>
public sealed class ProofLedger(TimeProvider time)
{
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    /// <summary>Reserva a prova; <c>null</c> se ela já foi usada ou está em uso.</summary>
    public ProofLease? TryReserve(ReadOnlySpan<byte> signature)
    {
        var now = time.GetUtcNow();
        foreach (var (old, until) in _seen)
            if (until <= now) _seen.TryRemove(new KeyValuePair<string, DateTimeOffset>(old, until));
        var key = Convert.ToHexString(SHA256.HashData(signature));
        return _seen.TryAdd(key, now + Keep) ? new ProofLease(() => _seen.TryRemove(key, out _)) : null;
    }
}

/// <summary>Reserva de uma prova. Sem <see cref="MarkUsed"/>, soltar a reserva deixa a prova valer de novo (SEC-R222-07).</summary>
public sealed class ProofLease(Action release) : IDisposable
{
    private int _closed;

    public void MarkUsed() => Interlocked.Exchange(ref _closed, 1);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) release();
    }
}
