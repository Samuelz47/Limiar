using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Auth;

namespace Limiar.Server.Purchases;

/// <summary>Um aviso autêntico da App Store. <c>TransactionId</c> nulo: aviso sem transação (<c>TEST</c>).</summary>
public sealed record AppleNotification(string Type, string? TransactionId, bool Sandbox);

/// <summary>
/// App Store Server API (03 §3.9.5). O app só manda o número: a transação é a que a própria Apple devolve, com a assinatura conferida.
/// </summary>
public sealed class ApplePurchaseClient(StoreHttp http, ApplePurchaseOptions options, AppleJws jws, TimeProvider time, ILogger<ApplePurchaseClient> log) : IStorePurchaseClient, IDisposable
{
    private const string Production = "https://api.storekit.apple.com";
    private const string Sandbox = "https://api.storekit-sandbox.apple.com";
    private const long TransactionNotFound = 4040010, InvalidTransactionId = 4000006;
    private const int MaxPages = 200; // 20 avisos por página
    private readonly Lazy<ECDsa> _key = new(options.ReadKey);

    public string Store => StorePurchase.Apple;

    /// <summary>Só dígitos, sem zero à esquerda: duas formas do mesmo número não podem virar duas compras (SEC-R244-02).</summary>
    public bool IsProof(string proof) => proof.Length is >= 1 and <= 64 && proof[0] is >= '1' and <= '9' && proof.All(char.IsAsciiDigit);

    public async Task<StoreAnswer> QueryAsync(string proof, bool sandbox, CancellationToken ct)
    {
        if (!IsProof(proof)) return StoreAnswer.Invalid;
        try
        {
            var answer = await QueryAsync(Production, proof, ct);
            return answer.Verdict == StoreVerdict.Invalid && sandbox ? await QueryAsync(Sandbox, proof, ct) : answer;
        }
        catch (Exception ex) when (StoreCalls.IsBadAnswer(ex)) { return Unexpected(ex.GetType().Name); }
    }

    private async Task<StoreAnswer> QueryAsync(string origin, string proof, CancellationToken ct)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, origin, "/inApps/v1/transactions/" + Uri.EscapeDataString(proof), "", null, ct);
        if (status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest && body.Number("errorCode") is TransactionNotFound or InvalidTransactionId) return StoreAnswer.Invalid;
        if (status != HttpStatusCode.OK) return Unexpected(status);
        // Assinatura que não fecha numa resposta que veio da Apple por TLS: não é recibo falso, é troca de cadeia ou erro nosso.
        if (jws.Read(body.Text("signedTransactionInfo"), time.GetUtcNow(), out var signedAt) is not { } t) return Unexpected("assinatura da transação");
        if (t.Text("bundleId") != options.BundleId || t.Text("environment") != (origin == Sandbox ? "Sandbox" : "Production") || t.Text("transactionId") != proof)
            return StoreAnswer.Invalid;
        if (t.Text("productId") is not { } sku) return Unexpected("campos faltando");
        var purchase = Read(t, sku, proof, signedAt, origin == Sandbox);
        // Sem o valor não se sabe se foi pago: não credita nem recusa, como no Google. A devolvida vale mesmo sem ele.
        if (purchase is not { Money: StoreMoney.Paid, PriceMicros: null }) return StoreAnswer.Found(purchase);
        Unexpected("transação sem valor");
        return StoreAnswer.Incomplete(purchase with { Money = StoreMoney.Unsettled });
    }

    private StorePurchase Read(JsonElement t, string sku, string proof, DateTimeOffset signedAt, bool sandbox)
    {
        var percent = t.Number("revocationPercentage");
        var revoked = t.Number("revocationDate") is not null;
        var partial = revoked && t.Text("revocationType") == "REFUND_PRORATED" && percent is < 100_000;
        return new StorePurchase(Store, proof, null, sku, revoked && !partial ? StoreMoney.Refunded : StoreMoney.Paid, signedAt)
        {
            Quantity = (int)Math.Clamp(t.Number("quantity") ?? 1, 0, int.MaxValue),
            IntentId = Guid.TryParse(t.Text("appAccountToken"), out var intent) ? intent : null,
            IsTest = sandbox,
            Free = t.Text("type") != "Consumable" || t.Text("inAppOwnershipType") != "PURCHASED" || t.Number("price") is <= 0 || t.Number("offerType") is not null,
            PriceMicros = t.Number("price") is { } milli and >= 0 and < long.MaxValue / 1000 ? milli * 1000 : null,
            Currency = t.Text("currency") is { Length: 3 } cur ? cur : null,
            Country = t.Text("storefront") is { Length: 2 or 3 } country ? country : null,
            PaidAt = t.Number("purchaseDate") is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null,
            PartialRefund = partial ? (int)Math.Clamp(percent!.Value, 0, 100_000) : null,
        };
    }

    /// <summary>Na Apple quem finaliza é o app, quando a resposta diz <c>finish: true</c>.</summary>
    public Task<bool> ConsumeAsync(string sku, string proof, CancellationToken ct) => Task.FromResult(true);

    public async Task<StoreList> ListRefundsAsync(DateTimeOffset since, CancellationToken ct)
    {
        var refunds = await HistoryAsync("REFUND", since, ct);
        var reversed = await HistoryAsync("REFUND_REVERSED", since, ct);
        return new StoreList(refunds.Complete && reversed.Complete, [.. refunds.Proofs.Concat(reversed.Proofs).Distinct()]);
    }

    public Task<StoreList> ListPaidAsync(DateTimeOffset since, CancellationToken ct) => HistoryAsync("ONE_TIME_CHARGE", since, ct);

    private async Task<StoreList> HistoryAsync(string type, DateTimeOffset since, CancellationToken ct)
    {
        var proofs = new List<string>();
        var now = time.GetUtcNow();
        var request = new { startDate = since.ToUnixTimeMilliseconds(), endDate = now.ToUnixTimeMilliseconds(), notificationType = type };
        var next = "";
        try
        {
            for (var page = 0; page < MaxPages; page++)
            {
                var (status, body) = await SendAsync(HttpMethod.Post, Production, "/inApps/v1/notifications/history",
                    next.Length > 0 ? "?paginationToken=" + Uri.EscapeDataString(next) : "", request, ct);
                if (status != HttpStatusCode.OK) { Unexpected(status); return new StoreList(false, proofs); }
                if (body.TryGetProperty("notificationHistory", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var item in list.EnumerateArray())
                        if (ReadNotification(item.Text("signedPayload")) is { TransactionId: { } id }) proofs.Add(id);
                if (!(body.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True)) return new StoreList(true, proofs);
                if (body.Text("paginationToken") is not { Length: > 0 } token) break;
                next = token;
            }
        }
        catch (Exception ex) when (StoreCalls.IsBadAnswer(ex)) { Unexpected(ex.GetType().Name); }
        return new StoreList(false, proofs);
    }

    /// <summary>
    /// Confere e lê um <c>signedPayload</c>. O app vem de <c>data.*</c>: a JWS de transação que todo aparelho tem fecha na mesma cadeia,
    /// mas traz <c>bundleId</c> na raiz, e não é aviso (SEC-R244-10).
    /// </summary>
    public AppleNotification? ReadNotification(string? signedPayload)
    {
        if (jws.Read(signedPayload, time.GetUtcNow(), out _) is not { } p || p.Text("notificationType") is not { } type) return null;
        var data = p.Object("data");
        var sandbox = data.Text("environment") == "Sandbox";
        if (data.Text("bundleId") != options.BundleId || (!sandbox && data.Text("environment") != "Production")) return null;
        if (!sandbox && data.Number("appAppleId")?.ToString(System.Globalization.CultureInfo.InvariantCulture) != options.AppAppleId) return null;
        var id = jws.Read(data.Text("signedTransactionInfo"), time.GetUtcNow(), out _)?.Text("transactionId");
        return new AppleNotification(type, id is not null && IsProof(id) ? id : null, sandbox);
    }

    /// <summary>O recibo do jogador traz o número do <b>pedido</b>; a Apple o troca pelas transações (<c>Look Up Order ID</c>).</summary>
    public async Task<IReadOnlyList<string>?> FindReceiptAsync(string receipt, CancellationToken ct)
    {
        if (!StoreCalls.IsSegment(receipt, 64)) return null;
        try
        {
            var (status, body) = await SendAsync(HttpMethod.Get, Production, "/inApps/v1/lookup/" + Uri.EscapeDataString(receipt), "", null, ct);
            if (status != HttpStatusCode.OK) { Unexpected(status); return null; }
            if (body.Number("status") != 0 || !body.TryGetProperty("signedTransactions", out var list) || list.ValueKind != JsonValueKind.Array) return [];
            return [.. list.EnumerateArray().Select(s => jws.Read(s.ValueKind == JsonValueKind.String ? s.GetString() : null, time.GetUtcNow(), out _))
                .Where(t => t?.Text("bundleId") == options.BundleId).Select(t => t!.Value.Text("transactionId")).OfType<string>().Where(IsProof)];
        }
        catch (Exception ex) when (StoreCalls.IsBadAnswer(ex)) { Unexpected(ex.GetType().Name); return null; }
    }

    // ------------------------------------------------------------------ internos

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string origin, string path, string query, object? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, StoreCalls.Url(origin, path, query));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        if (content is not null) request.Content = JsonContent.Create(content);
        using var response = await http.SendAsync(request, StoreCalls.MaxResponseBytes, ct);
        if (response is null) return (HttpStatusCode.ServiceUnavailable, default);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        try
        {
            using var json = JsonDocument.Parse(bytes);
            return (response.StatusCode, json.RootElement.Clone());
        }
        catch (JsonException) when (response.StatusCode != HttpStatusCode.OK) { return (response.StatusCode, default); }
    }

    private string Token()
    {
        var iat = time.GetUtcNow().ToUnixTimeSeconds();
        return StoreCalls.Jwt(new { alg = "ES256", kid = options.KeyId, typ = "JWT" },
            new { iss = options.IssuerId, iat, exp = iat + 300, aud = "appstoreconnect-v1", bid = options.BundleId },
            data => _key.Value.SignData(data, HashAlgorithmName.SHA256));
    }

    private StoreAnswer Unexpected(HttpStatusCode status)
    {
        if (status != HttpStatusCode.ServiceUnavailable) PurchaseLog.StoreUnexpected(log, Store, ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return StoreAnswer.Unavailable;
    }

    private StoreAnswer Unexpected(string reason)
    {
        PurchaseLog.StoreUnexpected(log, Store, reason);
        return StoreAnswer.Unavailable;
    }

    public void Dispose()
    {
        if (_key.IsValueCreated) _key.Value.Dispose();
    }
}
