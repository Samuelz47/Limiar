using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Auth;

namespace Limiar.Server.Purchases;

/// <summary>
/// Google Play Developer API (03 §3.9.4). A conta de serviço assina um JWT e o troca por um token de até 1 h, guardado só em memória.
/// O nosso pacote vai na URL, então token de outro app é recusado pelo próprio Google.
/// </summary>
public sealed class GooglePurchaseClient(StoreHttp http, GooglePurchaseOptions options, TimeProvider time, ILogger<GooglePurchaseClient> log) : IStorePurchaseClient, IDisposable
{
    private const string Api = "https://androidpublisher.googleapis.com";
    private const string Scope = "https://www.googleapis.com/auth/androidpublisher";
    private const int MaxPages = 50;
    private const long MaxUnits = 1_000_000_000;
    private static readonly Uri TokenUrl = new("https://oauth2.googleapis.com/token");
    private readonly string _app = $"/androidpublisher/v3/applications/{options.PackageName}";
    private readonly Lazy<(string Email, RSA Key)> _account = new(options.ReadServiceAccount);
    private readonly SemaphoreSlim _login = new(1, 1);
    private (string Token, DateTimeOffset Until)? _access;

    public string Store => StorePurchase.Google;

    public bool IsProof(string proof) => StoreCalls.IsSegment(proof, 1500);
    private static bool IsOrder(string order) => StoreCalls.IsSegment(order, 64);

    public async Task<StoreAnswer> QueryAsync(string proof, bool sandbox, CancellationToken ct)
    {
        if (!IsProof(proof)) return StoreAnswer.Invalid;
        var started = time.GetUtcNow();
        try
        {
            var (status, body) = await GetAsync($"{_app}/purchases/productsv2/tokens/{Uri.EscapeDataString(proof)}", "", ct);
            if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone || (status == HttpStatusCode.BadRequest && IsBadToken(body))) return StoreAnswer.Invalid;
            if (status != HttpStatusCode.OK) return Unexpected(status);
            return await ReadAsync(proof, body, started, ct);
        }
        catch (Exception ex) when (StoreCalls.IsBadAnswer(ex))
        {
            PurchaseLog.StoreUnexpected(log, Store, ex.GetType().Name);
            return StoreAnswer.Unavailable;
        }
    }

    private async Task<StoreAnswer> ReadAsync(string token, JsonElement body, DateTimeOffset started, CancellationToken ct)
    {
        var items = body.TryGetProperty("productLineItem", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [];
        var item = items.FirstOrDefault();
        var offer = item.Object("productOfferDetails");
        var sku = item.Text("productId");
        var state = body.Object("purchaseStateContext").Text("purchaseState");
        if (sku is null || state is null) return Unexpected("campos faltando");
        var order = body.Text("orderId");
        if (order is { Length: 0 }) order = null;
        if (order is not null && !IsOrder(order)) return Unexpected("orderId fora do formato");

        var purchase = new StorePurchase(Store, order, token, sku, StoreMoney.Pending, started)
        {
            Quantity = items.Count == 1 ? (int)Math.Clamp(offer.Number("quantity") ?? 1, 0, int.MaxValue) : items.Count,
            IntentId = Guid.TryParseExact(body.Text("obfuscatedExternalAccountId"), "D", out var intent) ? intent : null,
            IsTest = body.TryGetProperty("testPurchaseContext", out var test) && test.ValueKind == JsonValueKind.Object,
            Country = Clip(body.Text("regionCode")),
            PaidAt = Time(body.Text("purchaseCompletionTime")),
            Consumed = offer.Text("consumptionState") == "CONSUMPTION_STATE_CONSUMED",
        };
        switch (state)
        {
            case "PENDING": return StoreAnswer.Found(purchase);
            case "CANCELLED": return StoreAnswer.Found(purchase with { Money = StoreMoney.Canceled });
            case "PURCHASED" when order is null: return StoreAnswer.Found(purchase with { Money = StoreMoney.Paid, Free = true });
            case "PURCHASED": break;
            default: return Unexpected("purchaseState desconhecido");
        }

        var (status, o) = await GetAsync($"{_app}/orders/{Uri.EscapeDataString(order!)}", "", ct);
        if (status != HttpStatusCode.OK) return Unexpected(status);
        var total = o.Object("total");
        purchase = purchase with { Currency = total.Text("currencyCode") is { Length: 3 } cur ? cur : null, PriceMicros = Micros(total) };
        var orderState = o.Text("state");
        if (orderState is "PROCESSED" or "PARTIALLY_REFUNDED")
        {
            // Sem o valor não se sabe se foi pago: não credita, mas uma anulada segue valendo (SEC-R246-03).
            if (purchase.PriceMicros is not { } paid)
            {
                Unexpected("pedido sem valor");
                return StoreAnswer.Incomplete(purchase with { Money = StoreMoney.Unsettled });
            }
            purchase = purchase with { Free = paid <= 0 };
        }
        return orderState switch
        {
            "PROCESSED" => StoreAnswer.Found(purchase with { Money = StoreMoney.Paid }),
            "PENDING" or "PENDING_REFUND" => StoreAnswer.Found(purchase with { Money = StoreMoney.Unsettled }),
            "CANCELED" or "REFUNDED" => StoreAnswer.Found(purchase with { Money = StoreMoney.Refunded }),
            // O Google não diz a porcentagem nesse campo: 0 = "parcial, sem número".
            "PARTIALLY_REFUNDED" => StoreAnswer.Found(purchase with { Money = StoreMoney.Paid, PartialRefund = 0 }),
            _ => Unexpected("estado do pedido desconhecido"),
        };
    }

    public async Task<bool> ConsumeAsync(string sku, string proof, CancellationToken ct)
    {
        if (!IsProof(proof) || !StoreCalls.IsSegment(sku, 100)) return false;
        var path = $"{_app}/purchases/products/{Uri.EscapeDataString(sku)}/tokens/{Uri.EscapeDataString(proof)}:consume";
        try
        {
            using var response = await SendAsync(HttpMethod.Post, path, "", ct);
            if (response is { IsSuccessStatusCode: true }) return true;
            if (response is not null) PurchaseLog.StoreUnexpected(log, Store, "consumo " + (int)response.StatusCode);
        }
        catch (Exception ex) when (StoreCalls.IsBadAnswer(ex)) { PurchaseLog.StoreUnexpected(log, Store, "consumo: " + ex.GetType().Name); }
        return false;
    }

    /// <summary>
    /// A lista de anuladas é ela mesma uma consulta: estar nela vale como reembolsada, mesmo que <c>orders.get</c> diga outra coisa
    /// (contestação no cartão); quem aplica é o <see cref="PurchaseService"/>.
    /// </summary>
    public async Task<StoreList> ListRefundsAsync(DateTimeOffset since, CancellationToken ct)
    {
        var proofs = new List<string>();
        var next = "";
        for (var page = 0; page < MaxPages; page++)
        {
            var query = next.Length > 0 ? $"?token={Uri.EscapeDataString(next)}" : $"?startTime={since.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}";
            JsonElement body;
            try
            {
                (var status, body) = await GetAsync($"{_app}/purchases/voidedpurchases", query, ct);
                if (status != HttpStatusCode.OK) { Unexpected(status); return new StoreList(false, proofs); }
            }
            catch (Exception ex) when (StoreCalls.IsBadAnswer(ex))
            {
                PurchaseLog.StoreUnexpected(log, Store, ex.GetType().Name);
                return new StoreList(false, proofs);
            }
            if (body.TryGetProperty("voidedPurchases", out var list) && list.ValueKind == JsonValueKind.Array)
                proofs.AddRange(list.EnumerateArray().Select(v => v.Text("purchaseToken")).OfType<string>().Where(IsProof));
            next = body.Object("tokenPagination").Text("nextPageToken") ?? "";
            if (next.Length == 0) return new StoreList(true, proofs);
        }
        return new StoreList(false, proofs);
    }

    public Task<StoreList> ListPaidAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult(new StoreList(true, []));

    /// <summary>No Google o número do recibo já é o da transação.</summary>
    public Task<IReadOnlyList<string>?> FindReceiptAsync(string receipt, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>?>(IsOrder(receipt) ? [receipt] : null);

    // ------------------------------------------------------------------ internos

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path, string query, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, path, query, ct);
        if (response is null) return (HttpStatusCode.ServiceUnavailable, default);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length == 0) return (response.StatusCode, default);
        try
        {
            using var json = JsonDocument.Parse(bytes);
            return (response.StatusCode, json.RootElement.Clone());
        }
        catch (JsonException) when (response.StatusCode != HttpStatusCode.OK) { return (response.StatusCode, default); }
    }

    private async Task<HttpResponseMessage?> SendAsync(HttpMethod method, string path, string query, CancellationToken ct)
    {
        var url = StoreCalls.Url(Api, path, query);
        if (await AccessAsync(ct) is not { } access) return null;
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        if (method == HttpMethod.Post) request.Content = new ByteArrayContent([]);
        var response = await http.SendAsync(request, StoreCalls.MaxResponseBytes, ct);
        if (response?.StatusCode == HttpStatusCode.Unauthorized) _access = null; // token revogado: o próximo pedido entra de novo
        return response;
    }

    private async Task<string?> AccessAsync(CancellationToken ct)
    {
        if (_access is { } a && a.Until > time.GetUtcNow()) return a.Token;
        await _login.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            if (_access is { } b && b.Until > now) return b.Token;
            var (email, key) = _account.Value;
            var iat = now.ToUnixTimeSeconds();
            var assertion = StoreCalls.Jwt(new { alg = "RS256", typ = "JWT" },
                new { iss = email, scope = Scope, aud = TokenUrl.OriginalString, iat, exp = iat + 3600 },
                data => key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                    ["assertion"] = assertion,
                }),
            };
            using var response = await http.SendAsync(request, StoreCalls.MaxResponseBytes, ct);
            if (response is null) return null;
            if (response.StatusCode != HttpStatusCode.OK) { Unexpected("login " + (int)response.StatusCode); return null; }
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (json.RootElement.Text("access_token") is not { Length: > 0 } token) { Unexpected("login sem token"); return null; }
            _access = (token, now.AddSeconds(Math.Clamp(json.RootElement.Number("expires_in") ?? 0, 60, 3600) - 60));
            return token;
        }
        finally { _login.Release(); }
    }

    private StoreAnswer Unexpected(HttpStatusCode status)
    {
        if (status != HttpStatusCode.ServiceUnavailable) PurchaseLog.StoreUnexpected(log, Store, ((int)status).ToString(CultureInfo.InvariantCulture));
        return StoreAnswer.Unavailable;
    }

    private StoreAnswer Unexpected(string reason)
    {
        PurchaseLog.StoreUnexpected(log, Store, reason);
        return StoreAnswer.Unavailable;
    }

    /// <summary>
    /// <c>400</c> é "token inválido" só se o Google disser isso; qualquer outro <c>400</c> é pedido nosso malfeito. O texto do motivo é
    /// premissa até a prova real (P-621).
    /// </summary>
    private static bool IsBadToken(JsonElement body)
    {
        var error = body.Object("error");
        if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array) return false;
        return errors.EnumerateArray().Any(e => e.Text("reason") is "invalid" or "invalidPurchaseToken" or "purchaseTokenDoesNotMatchPackageName");
    }

    /// <summary><c>null</c>: sem valor, ou valor que não cabe numa compra.</summary>
    private static long? Micros(JsonElement money)
    {
        var units = money.Number("units");
        var nanos = money.Number("nanos");
        if ((units is null && nanos is null) || units is > MaxUnits or < -MaxUnits || nanos is >= 1_000_000_000 or <= -1_000_000_000) return null;
        return (units ?? 0) * 1_000_000 + (nanos ?? 0) / 1_000;
    }

    private static string? Clip(string? region) => region is { Length: 2 or 3 } ? region : null;

    private static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;

    public void Dispose()
    {
        if (_account.IsValueCreated) _account.Value.Key.Dispose();
        _login.Dispose();
    }
}
