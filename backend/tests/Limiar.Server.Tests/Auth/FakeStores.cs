using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Limiar.Server.Auth;

namespace Limiar.Server.Tests.Auth;

/// <summary>
/// O Google e a Apple de mentira, no lugar da rede: o servidor usa os verificadores de verdade. No Google, o código
/// <c>jogador:xyz</c> (uso único) vira o jogador <c>xyz</c>. Na Apple, uma cadeia de certificados própria do teste.
/// </summary>
internal sealed class FakeStores : HttpMessageHandler
{
    public const string BundleId = "tech.mastsoft.limiar", WebClientId = "cliente-web-do-teste", WebClientSecret = "segredo-do-servidor-do-teste";
    public const string AppleKeyUrl = "https://static.gc.apple.com/public-key/gc-prod-12.cer";

    private static readonly Lazy<ApplePki> SharedPki = new(() => new ApplePki());
    private readonly ConcurrentDictionary<string, bool> _usedCodes = new();

    public static ApplePki Pki => SharedPki.Value;

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Resposta forçada para toda chamada (loja fora do ar, credencial recusada…).</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }

    /// <summary>Loja lenta: cada chamada espera isto antes de responder.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public byte[] AppleCertificate { get; set; } = Pki.Leaf.RawData;

    public static object GoogleProof(string player) => new { authCode = $"jogador:{player}:{Guid.NewGuid():N}" };

    /// <summary>Id no formato aceito (P-540), derivado do nome.</summary>
    public static string TeamPlayerId(string player) => "T:_" + Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(player)));

    public static Dictionary<string, object> AppleProof(string player, DateTimeOffset? at = null, string bundleId = BundleId, string? id = null, RSA? key = null)
    {
        var salt = RandomNumberGenerator.GetBytes(8);
        var timestamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        id ??= TeamPlayerId(player);
        var signature = (key ?? Pki.LeafKey).SignData(GameCenterVerifier.SignedPayload(id, bundleId, timestamp, salt), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return new()
        {
            ["teamPlayerId"] = id, ["publicKeyUrl"] = AppleKeyUrl, ["signature"] = Convert.ToBase64String(signature),
            ["salt"] = Convert.ToBase64String(salt), ["timestamp"] = timestamp,
        };
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Enqueue($"{request.Method} {request.RequestUri}");
        await Gate.WaitAsync(ct);
        if (Override?.Invoke(request) is { } forced) return forced;
        switch (request.RequestUri!.Host)
        {
            case "oauth2.googleapis.com":
                var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(p => p.Split('=', 2))
                    .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                if (form["client_id"] != WebClientId || form["client_secret"] != WebClientSecret || form["redirect_uri"] != "" || form["grant_type"] != "authorization_code")
                    return Json(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""");
                var code = form["code"].Split(':');
                return code[0] == "jogador" && _usedCodes.TryAdd(form["code"], true)
                    ? Json(HttpStatusCode.OK, $$"""{"access_token":"token-{{code[1]}}","expires_in":3599,"token_type":"Bearer"}""")
                    : Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Bad Request"}""");
            case "games.googleapis.com":
                Assert.Equal("/games/v1/applications/123456789/verify", request.RequestUri.AbsolutePath);
                var player = request.Headers.Authorization!.Parameter!["token-".Length..];
                return player switch
                {
                    "outro-jogo" => Json(HttpStatusCode.Forbidden, "{}"),
                    "sem-jogo" => Json(HttpStatusCode.NotFound, "{}"),
                    "sem-id" => Json(HttpStatusCode.OK, """{"kind":"games#applicationVerifyResponse"}"""),
                    _ => Json(HttpStatusCode.OK, $$"""{"kind":"games#applicationVerifyResponse","player_id":"{{player}}"}"""),
                };
            case "static.gc.apple.com":
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(AppleCertificate) };
                response.Headers.CacheControl = new() { MaxAge = TimeSpan.FromSeconds(300) };
                return response;
            default:
                throw new InvalidOperationException("Host inesperado: " + request.RequestUri.Host);
        }
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>Raiz, intermediária e certificado de folha do teste, no formato dos da Apple.</summary>
internal sealed class ApplePki
{
    private readonly X509Certificate2 _root, _intermediate;

    public ApplePki()
    {
        using var rootKey = RSA.Create(2048);
        _root = Ca("CN=Raiz do teste").CreateSelfSigned(From, To);
        CertificateRequest Ca(string name) => CaRequest(name, rootKey);
        IntermediateKey = RSA.Create(2048);
        _intermediate = CaRequest("CN=Intermediaria do teste", IntermediateKey).Create(_root.SubjectName, X509SignatureGenerator.CreateForRSA(rootKey, RSASignaturePadding.Pkcs1), From, To, [1]);
        LeafKey = RSA.Create(2048);
        Leaf = Issue();
        Trust = new AppleTrust(_root, _intermediate);
    }

    private static DateTimeOffset From => DateTimeOffset.UtcNow.AddDays(-30);
    private static DateTimeOffset To => DateTimeOffset.UtcNow.AddDays(300);

    public RSA IntermediateKey { get; }
    public RSA LeafKey { get; }
    public X509Certificate2 Leaf { get; }
    public AppleTrust Trust { get; }

    /// <summary>Folha emitida pela intermediária do teste.</summary>
    public X509Certificate2 Issue(string subject = "C=US, O=Apple Inc., CN=Apple Inc.", string usage = "1.3.6.1.5.5.7.3.3", DateTimeOffset? until = null)
    {
        var request = new CertificateRequest(subject, LeafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(usage)], false));
        return request.Create(_intermediate.SubjectName, X509SignatureGenerator.CreateForRSA(IntermediateKey, RSASignaturePadding.Pkcs1), From,
            until ?? To.AddDays(-1), RandomNumberGenerator.GetBytes(8));
    }

    private static CertificateRequest CaRequest(string name, RSA key)
    {
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request;
    }
}
