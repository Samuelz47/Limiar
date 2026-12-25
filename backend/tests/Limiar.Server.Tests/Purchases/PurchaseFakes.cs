using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Purchases;
using Limiar.Server.Tests.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Tests.Purchases;

/// <summary>Cadeia da Apple de mentira, com as mesmas extensões da de verdade.</summary>
internal sealed class ApplePki
{
    public static readonly ApplePki Good = new();
    private readonly ECDsa _leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public X509Certificate2 Root { get; }
    public byte[][] Chain { get; }

    public ApplePki(string leafOid = "1.2.840.113635.100.6.11.1", string middleOid = "1.2.840.113635.100.6.2.1", bool middleIsCa = true,
        DateTimeOffset? leafFrom = null, DateTimeOffset? leafTo = null)
    {
        var from = DateTimeOffset.UtcNow.AddYears(-5);
        var to = DateTimeOffset.UtcNow.AddYears(5);
        var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var root = new CertificateRequest("CN=Raiz de teste", rootKey, HashAlgorithmName.SHA384);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        Root = root.CreateSelfSigned(from, to);
        var middleKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var middle = new CertificateRequest("CN=Intermediaria de teste", middleKey, HashAlgorithmName.SHA384);
        middle.CertificateExtensions.Add(new X509BasicConstraintsExtension(middleIsCa, false, 0, true));
        middle.CertificateExtensions.Add(new X509Extension(middleOid, [5, 0], false));
        var middleCert = middle.Create(Root, from, to, [1, 2, 3]);
        var leaf = new CertificateRequest("CN=Folha de teste", _leafKey, HashAlgorithmName.SHA256);
        leaf.CertificateExtensions.Add(new X509Extension(leafOid, [5, 0], false));
        var leafCert = leaf.Create(middleCert.SubjectName, X509SignatureGenerator.CreateForECDsa(middleKey), leafFrom ?? from, leafTo ?? to, [4, 5, 6]);
        Chain = [leafCert.RawData, middleCert.RawData, Root.RawData];
    }

    public string Sign(JsonNode payload, byte[][]? chain = null, string alg = "ES256")
    {
        var header = JsonSerializer.Serialize(new { alg, x5c = (chain ?? Chain).Select(Convert.ToBase64String) });
        var body = Base64UrlEncoder.Encode(header) + "." + Base64UrlEncoder.Encode(payload.ToJsonString());
        return body + "." + Base64UrlEncoder.Encode(_leafKey.SignData(Encoding.ASCII.GetBytes(body), HashAlgorithmName.SHA256));
    }
}

/// <summary>Uma compra dentro da loja falsa.</summary>
internal sealed class FakeSale
{
    public string Store = StorePurchase.Google;
    public string Proof = "";
    public string? Number;
    public string Sku = "chips_5k";
    public string? Intent;
    public int Quantity = 1;
    public string State = "PURCHASED";      // Google: purchaseState
    public string Order = "PROCESSED";      // Google: estado do pedido
    public bool Test;
    public int Consumed;
    public bool Refunded;                   // Apple
    public int? Percent;
    public long Price = 4900;
    public string Bundle = PurchaseStores.App;
    public DateTimeOffset PaidAt = DateTimeOffset.UtcNow;
    public Action<JsonObject>? Body;        // Apple: muda a transação antes de assinar
}

/// <summary>
/// Google Play e App Store no nível do HTTP: o código de produção monta os pedidos, assina e confere as assinaturas de verdade. Nada aqui
/// prova o comportamento das lojas reais (P-621).
/// </summary>
internal sealed class PurchaseStores : HttpMessageHandler
{
    public const string App = "tech.example.limiar", AppAppleId = "1234567890", PushAccount = "push@exemplo.iam.gserviceaccount.com", PushAudience = "https://exemplo.test/push";
    private static readonly RSA ServiceKey = RSA.Create(2048), PushKey = RSA.Create(2048);
    private static readonly ECDsa AppleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private long _next = 1;

    public ConcurrentDictionary<string, FakeSale> Sales { get; } = new();
    public ConcurrentBag<string> Voided { get; } = [];
    public ConcurrentQueue<string> History { get; } = new();
    public ConcurrentQueue<string> Calls { get; } = new();
    public Func<HttpRequestMessage, HttpResponseMessage?>? Intercept { get; set; }
    public bool ConsumeFails { get; set; }
    public string LeakCanary { get; } = "canario" + Guid.NewGuid().ToString("N");

    public static Dictionary<string, string> Settings() => new()
    {
        ["Purchases:Google:PackageName"] = App,
        ["Purchases:Google:ServiceAccountJson"] = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { client_email = "api@exemplo.iam.gserviceaccount.com", private_key = ServiceKey.ExportPkcs8PrivateKeyPem() })),
        ["Purchases:Google:PushServiceAccount"] = PushAccount,
        ["Purchases:Google:PushAudience"] = PushAudience,
        ["Purchases:Apple:BundleId"] = App,
        ["Purchases:Apple:AppAppleId"] = AppAppleId,
        ["Purchases:Apple:IssuerId"] = "00000000-0000-0000-0000-000000000000",
        ["Purchases:Apple:KeyId"] = "TESTE12345",
        ["Purchases:Apple:PrivateKey"] = Convert.ToBase64String(Encoding.ASCII.GetBytes(AppleKey.ExportPkcs8PrivateKeyPem())),
        ["Purchases:Sweep:Enabled"] = "false",
    };

    public FakeSale Sell(string store, string? intent, string sku = "chips_5k", Action<FakeSale>? edit = null)
    {
        var n = Interlocked.Increment(ref _next);
        var sale = new FakeSale { Store = store, Intent = intent, Sku = sku };
        (sale.Proof, sale.Number) = store == StorePurchase.Google
            ? ($"{LeakCanary}.AO-J1_{Guid.NewGuid():N}", $"GPA.{Random.Shared.Next(1000, 9999)}-{Guid.NewGuid():N}")
            : ($"2{Random.Shared.NextInt64(100_000_000, 999_999_999)}{n:D6}", null);
        sale.Number ??= sale.Proof;
        edit?.Invoke(sale);
        Sales[sale.Proof] = sale;
        return sale;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Calls.Enqueue($"{request.Method} {uri.Host}{uri.AbsolutePath}");
        if (Intercept?.Invoke(request) is { } forced) return forced;
        if (request.Content is not null) await request.Content.LoadIntoBufferAsync(cancellationToken);
        return uri.Host switch
        {
            "oauth2.googleapis.com" => Json(new { access_token = "acesso", expires_in = 3600 }),
            "www.googleapis.com" => Json(new { keys = new[] { PushJwk() } }),
            "androidpublisher.googleapis.com" => Google(request, uri),
            "api.storekit.apple.com" => await AppleAsync(request, uri, false, cancellationToken),
            "api.storekit-sandbox.apple.com" => await AppleAsync(request, uri, true, cancellationToken),
            _ => throw new InvalidOperationException("host inesperado: " + uri.Host),
        };
    }

    private HttpResponseMessage Google(HttpRequestMessage request, Uri uri)
    {
        if (request.Headers.Authorization?.Parameter != "acesso") return Json(new { }, HttpStatusCode.Unauthorized);
        var path = uri.AbsolutePath;
        var root = $"/androidpublisher/v3/applications/{App}/";
        Assert.StartsWith(root, path);
        path = path[root.Length..];
        if (path == "purchases/voidedpurchases")
            return Json(new { voidedPurchases = Voided.Select(t => new { purchaseToken = t, orderId = Sales[t].Number }) });
        if (path.StartsWith("orders/", StringComparison.Ordinal))
            return Sales.Values.FirstOrDefault(s => s.Number == path["orders/".Length..]) is { } o
                ? Json(new { orderId = o.Number, state = o.Order, total = new { currencyCode = "BRL", units = (o.Price / 1000).ToString(), nanos = (int)(o.Price % 1000) * 1_000_000 } }) : Json(new { }, HttpStatusCode.NotFound);
        if (path.EndsWith(":consume", StringComparison.Ordinal))
        {
            if (ConsumeFails) return Json(new { }, HttpStatusCode.ServiceUnavailable);
            var consumed = Sales[path.Split('/')[^1][..^":consume".Length]];
            Assert.Equal(consumed.Sku, path.Split('/')[2]);
            Interlocked.Increment(ref consumed.Consumed);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        Assert.StartsWith("purchases/productsv2/tokens/", path);
        if (!Sales.TryGetValue(path["purchases/productsv2/tokens/".Length..], out var s) || s.Store != StorePurchase.Google) return Json(new { }, HttpStatusCode.NotFound);
        return Json(new
        {
            productLineItem = new[] { new { productId = s.Sku, productOfferDetails = new { quantity = s.Quantity, consumptionState = s.Consumed > 0 ? "CONSUMPTION_STATE_CONSUMED" : "CONSUMPTION_STATE_YET_TO_BE_CONSUMED" } } },
            purchaseStateContext = new { purchaseState = s.State },
            testPurchaseContext = s.Test ? new { fopType = "TEST" } : null,
            orderId = s.State == "PENDING" ? null : s.Number,
            obfuscatedExternalAccountId = s.Intent,
            regionCode = "BR",
            purchaseCompletionTime = s.State == "PENDING" ? null : s.PaidAt.UtcDateTime.ToString("O"),
        });
    }

    private async Task<HttpResponseMessage> AppleAsync(HttpRequestMessage request, Uri uri, bool sandbox, CancellationToken ct)
    {
        var jwt = request.Headers.Authorization!.Parameter!.Split('.');
        if (!AppleKey.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), Base64UrlEncoder.DecodeBytes(jwt[2]), HashAlgorithmName.SHA256)) return Json(new { }, HttpStatusCode.Unauthorized);
        if (uri.AbsolutePath == "/inApps/v1/notifications/history")
        {
            var type = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.GetProperty("notificationType").GetString();
            return Json(new { hasMore = false, notificationHistory = History.Where(h => h.StartsWith(type + " ", StringComparison.Ordinal)).Select(h => new { signedPayload = h[(type!.Length + 1)..] }) });
        }
        if (uri.AbsolutePath.StartsWith("/inApps/v1/lookup/", StringComparison.Ordinal))
        {
            var found = Sales.Values.Where(s => "PEDIDO" + s.Proof == uri.AbsolutePath["/inApps/v1/lookup/".Length..]).Select(Transaction).ToList();
            return Json(new { status = found.Count > 0 ? 0 : 1, signedTransactions = found });
        }
        var id = uri.AbsolutePath["/inApps/v1/transactions/".Length..];
        return Sales.TryGetValue(id, out var sale) && sale.Store == StorePurchase.Apple && sale.Test == sandbox
            ? Json(new { signedTransactionInfo = Transaction(sale) }) : Json(new { errorCode = 4040010 }, HttpStatusCode.NotFound);
    }

    public static JsonObject TransactionBody(FakeSale s)
    {
        var body = new JsonObject
        {
            ["transactionId"] = s.Number, ["bundleId"] = s.Bundle, ["productId"] = s.Sku, ["quantity"] = s.Quantity, ["type"] = "Consumable", ["inAppOwnershipType"] = "PURCHASED",
            ["environment"] = s.Test ? "Sandbox" : "Production", ["price"] = s.Price, ["currency"] = "BRL", ["storefront"] = "BRA",
            ["purchaseDate"] = s.PaidAt.ToUnixTimeMilliseconds(), ["signedDate"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        if (s.Intent is not null) body["appAccountToken"] = s.Intent;
        if (s.Refunded || s.Percent is not null) body["revocationDate"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (s.Percent is not null) (body["revocationType"], body["revocationPercentage"]) = ("REFUND_PRORATED", s.Percent);
        s.Body?.Invoke(body);
        return body;
    }

    public static string Transaction(FakeSale s) => ApplePki.Good.Sign(TransactionBody(s));

    public static JsonObject NotificationBody(string type, FakeSale? s, string? bundle = null, string? appId = null) => new()
    {
        ["notificationType"] = type, ["signedDate"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["version"] = "2.0",
        ["data"] = new JsonObject
        {
            ["bundleId"] = bundle ?? App, ["appAppleId"] = long.Parse(appId ?? AppAppleId), ["environment"] = s?.Test == true ? "Sandbox" : "Production",
            ["signedTransactionInfo"] = s is null ? null : Transaction(s),
        },
    };

    public static string Notification(string type, FakeSale? s) => ApplePki.Good.Sign(NotificationBody(type, s));

    // ------------------------------------------------------------------ push do Google

    private static object PushJwk()
    {
        var p = PushKey.ExportParameters(false);
        return new { kty = "RSA", kid = "push-1", alg = "RS256", use = "sig", n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) };
    }

    public static string PushToken(string? audience = null, string? email = null, long? expires = null, string kid = "push-1", bool verified = true, RSA? key = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var body = Base64UrlEncoder.Encode(JsonSerializer.Serialize(new { alg = "RS256", kid, typ = "JWT" })) + "." + Base64UrlEncoder.Encode(JsonSerializer.Serialize(new
        {
            aud = audience ?? PushAudience, email = email ?? PushAccount, email_verified = verified, iss = "https://accounts.google.com", iat = now, exp = expires ?? now + 3000,
        }));
        return body + "." + Base64UrlEncoder.Encode((key ?? PushKey).SignData(Encoding.ASCII.GetBytes(body), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public static object PushBody(FakeSale s, bool voided = false, int type = 1, string? package = null)
    {
        object n = voided ? new { packageName = package ?? App, voidedPurchaseNotification = new { purchaseToken = s.Proof, orderId = s.Number, productType = 2, refundType = 1 } }
            : new { packageName = package ?? App, oneTimeProductNotification = new { notificationType = type, purchaseToken = s.Proof, sku = s.Sku } };
        return new { message = new { data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(n)), messageId = "1" }, subscription = "s" };
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}

/// <summary>O <c>Program</c> inteiro com as duas lojas falsas, como <c>limiar_app</c>. A varredura só roda quando o teste chama.</summary>
internal sealed class PurchaseApp(string connectionString, IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    public PurchaseStores Stores { get; } = new();
    public ConcurrentQueue<string> Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Staging");
        builder.UseSetting("Jwt:Key", AuthApp.JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
        builder.UseSetting("ConnectionStrings:Limiar", connectionString);
        builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
        builder.UseSetting("Auth:MaxGuestsPerIp", "100000");
        builder.UseSetting("Auth:RequestsPerMinutePerIp", "100000");
        foreach (var (key, value) in settings ?? PurchaseStores.Settings()) builder.UseSetting(key, value);
        builder.ConfigureLogging(l => l.AddProvider(new Capture(Logs)).SetMinimumLevel(LogLevel.Trace));
        builder.ConfigureTestServices(s =>
        {
            s.AddSingleton(new StoreHttp(Stores));
            s.AddSingleton(new AppleJws(ApplePki.Good.Root));
        });
    }

    public int Count(int eventId, long? id = null) => Logs.Count(l => l.Contains($" {eventId} ", StringComparison.Ordinal) && (id is null || System.Text.RegularExpressions.Regex.IsMatch(l, $@"(?i)compra {id}\b")));

    private sealed class Capture(ConcurrentQueue<string> logs) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Enqueue($"{logLevel} {eventId.Id} {formatter(state, exception)} {exception}");
    }
}
