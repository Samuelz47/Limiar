using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Projections;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Auth;

/// <summary>ACC-01 a ACC-05 e ACC-14 (03 §3.8.11) nos verificadores, sem banco. A Apple usa uma cadeia do teste, menos no último.</summary>
public sealed class StoreProofTests
{
    private readonly FakeStores _stores = new();
    private readonly ListLogger<GooglePlayGamesVerifier> _googleLog = new();
    private readonly ListLogger<GameCenterVerifier> _appleLog = new();
    private readonly ManualTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private GooglePlayGamesVerifier Google => new(new StoreHttp(_stores),
        new GoogleGamesOptions { GamesApplicationId = "123456789", WebClientId = FakeStores.WebClientId, WebClientSecret = FakeStores.WebClientSecret }, _googleLog);

    private GameCenterVerifier Apple(ProofLedger? ledger = null, AppleTrust? trust = null) => new(new StoreHttp(_stores),
        new AppleGamesOptions { BundleId = FakeStores.BundleId }, trust ?? FakeStores.Pki.Trust, ledger ?? new ProofLedger(_clock), _clock, _appleLog);

    private static async Task<StoreProof> Check(IStoreProofVerifier verifier, object proof) =>
        await (verifier.Prepare(JsonSerializer.SerializeToElement(proof)) ?? throw new InvalidOperationException("formato recusado"))(CancellationToken.None);

    // ------------------------------------------------------------------ ACC-01 · Google

    [Fact]
    public async Task ACC_01_google_accepts_a_good_code_once()
    {
        var proof = FakeStores.GoogleProof("ana");
        var ok = await Check(Google, proof);
        Assert.Equal((ProofVerdict.Valid, "ana"), (ok.Verdict, ok.PlayerId));
        Assert.Equal(ProofVerdict.Invalid, (await Check(Google, proof)).Verdict); // uso único no Google
    }

    [Theory]
    [InlineData("falso")]              // falso, vencido ou de outro client id: invalid_grant
    [InlineData("jogador:outro-jogo")] // token de outro jogo: 403
    [InlineData("jogador:sem-jogo")]   // 404
    [InlineData("jogador:sem-id")]
    public async Task ACC_01_google_refuses(string code)
    {
        var r = await Check(Google, new { authCode = code });
        Assert.Equal((ProofVerdict.Invalid, (string?)null), (r.Verdict, r.PlayerId));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}")]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""")] // a nossa credencial
    [InlineData(HttpStatusCode.Found, "{}")] // redirecionamento não é seguido
    [InlineData(HttpStatusCode.OK, "<html>")]
    public async Task ACC_05_google_trouble_is_unavailable_never_a_bad_proof(HttpStatusCode status, string body)
    {
        _stores.Override = _ => FakeStores.Json(status, body);
        Assert.Equal(ProofVerdict.Unavailable, (await Check(Google, FakeStores.GoogleProof("ana"))).Verdict);
        Assert.Single(_stores.Requests);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"authCode":""}""")]
    [InlineData("""{"authCode":null}""")]
    [InlineData("""{"authCode":"com espaço"}""")]
    [InlineData("""{"authCode":"abc\n"}""")]
    [InlineData("""{"authCode":"abc","playerId":"ana"}""")] // id solto nunca é aceito
    [InlineData("""{"authCode":5}""")]
    [InlineData("\"abc\"")]
    [InlineData("null")]
    public void Google_malformed_proof_is_refused_before_the_network(string json)
    {
        Assert.Null(Google.Prepare(JsonDocument.Parse(json).RootElement));
        Assert.Null(Google.Prepare(JsonSerializer.SerializeToElement(new { authCode = new string('a', 513) })));
        Assert.Empty(_stores.Requests);
    }

    // ------------------------------------------------------------------ ACC-02, ACC-03 · Apple

    [Fact]
    public async Task ACC_02_apple_accepts_a_good_signature_and_caches_the_key()
    {
        var apple = Apple();
        var r = await Check(apple, FakeStores.AppleProof("ana"));
        Assert.Equal((ProofVerdict.Valid, FakeStores.TeamPlayerId("ana")), (r.Verdict, r.PlayerId));
        Assert.Equal(ProofVerdict.Valid, (await Check(apple, FakeStores.AppleProof("bia"))).Verdict);
        Assert.Single(_stores.Requests);
        _clock.Advance(TimeSpan.FromSeconds(301)); // o Cache-Control da Apple é de 300 s
        Assert.Equal(ProofVerdict.Valid, (await Check(apple, FakeStores.AppleProof("caio", _clock.GetUtcNow()))).Verdict);
        Assert.Equal(2, _stores.Requests.Count);
    }

    [Fact]
    public async Task ACC_02_apple_refuses_a_changed_signature_another_app_and_a_changed_field()
    {
        var other = FakeStores.AppleProof("ana", bundleId: "com.outro.app");
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), other)).Verdict);

        var changed = FakeStores.AppleProof("ana");
        changed["teamPlayerId"] = FakeStores.TeamPlayerId("bia");
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), changed)).Verdict);

        var moved = FakeStores.AppleProof("ana");
        moved["timestamp"] = (long)moved["timestamp"] + 1;
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), moved)).Verdict);

        using var stranger = RSA.Create(2048);
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), FakeStores.AppleProof("ana", key: stranger))).Verdict);
    }

    [Theory]
    [InlineData(-299, true)]
    [InlineData(-301, false)]
    [InlineData(59, true)]
    [InlineData(61, false)]
    public async Task ACC_02_apple_proof_expires(int seconds, bool ok) =>
        Assert.Equal(ok ? ProofVerdict.Valid : ProofVerdict.Invalid,
            (await Check(Apple(), FakeStores.AppleProof("ana", _clock.GetUtcNow().AddSeconds(seconds)))).Verdict);

    [Theory]
    [InlineData("UnknownID")]
    [InlineData("T:_UnknownID")]
    [InlineData("T:_0123456789abcdef0123456789abcde")]   // 31 dígitos: parte do bundle poderia completar
    [InlineData("T:_0123456789abcdef0123456789abcdeft")] // 32 e o começo do bundle
    [InlineData("G:0123456789")]
    public async Task ACC_02_apple_refuses_a_generic_or_odd_id_before_the_network(string id)
    {
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), FakeStores.AppleProof("ana", id: id))).Verdict);
        Assert.Empty(_stores.Requests);
        Assert.DoesNotContain(_appleLog.Entries, e => e.Message.Contains(id, StringComparison.Ordinal));
    }

    public static TheoryData<string> BadCertificates => ["cadeia", "vencido", "organização", "uso", "lixo", "grande"];

    [Theory]
    [MemberData(nameof(BadCertificates))]
    public async Task ACC_02_apple_refuses_a_bad_certificate(string kind)
    {
        _stores.AppleCertificate = kind switch
        {
            "cadeia" => new ApplePki().Leaf.RawData, // outra autoridade, com os mesmos nomes
            "vencido" => FakeStores.Pki.Issue(until: DateTimeOffset.UtcNow.AddDays(-1)).RawData,
            "organização" => FakeStores.Pki.Issue("C=US, O=Apple Inc, CN=Apple Inc.").RawData,
            "uso" => FakeStores.Pki.Issue(usage: "1.3.6.1.5.5.7.3.1").RawData,
            "lixo" => [1, 2, 3],
            _ => new byte[GameCenterVerifier.MaxCertificateBytes + 1],
        };
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), FakeStores.AppleProof("ana"))).Verdict);
        Assert.Contains(_appleLog.Entries, e => e.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData("http://static.gc.apple.com/public-key/gc-prod-12.cer")]
    [InlineData("https://static.gc.apple.com.evil.com/public-key/gc-prod-12.cer")]
    [InlineData("https://evil.com/public-key/gc-prod-12.cer")]
    [InlineData("https://user@static.gc.apple.com/public-key/gc-prod-12.cer")]
    [InlineData("https://static.gc.apple.com@evil.com/public-key/gc-prod-12.cer")]
    [InlineData("https://static.gc.apple.com:8443/public-key/gc-prod-12.cer")]
    [InlineData("https://static.gc.apple.com/public-key/gc-prod-12.cer?x=1")]
    [InlineData("https://static.gc.apple.com/public-key/gc-prod-12.cer#x")]
    [InlineData("https://static.gc.apple.com/public-key/../x.cer")]
    [InlineData("https://static.gc.apple.com/public-key/a/b.cer")]
    [InlineData("https://static.gc.apple.com/public-key/gc-prod-12.cer\n")]
    [InlineData("file:///etc/passwd")]
    public async Task ACC_03_apple_key_address_is_checked_before_any_request(string url)
    {
        var proof = FakeStores.AppleProof("ana");
        proof["publicKeyUrl"] = url;
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), proof)).Verdict);
        Assert.Empty(_stores.Requests);
    }

    [Fact]
    public async Task ACC_03_apple_redirect_is_not_followed()
    {
        _stores.Override = _ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.com/x.cer") } };
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(), FakeStores.AppleProof("ana"))).Verdict);
        Assert.Single(_stores.Requests);
        // O cliente de produção também não segue.
        Assert.Contains("AllowAutoRedirect = false", await File.ReadAllTextAsync(Source("StoreProofs.cs")));
    }

    [Fact]
    public async Task ACC_05_apple_down_is_unavailable()
    {
        _stores.Override = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Equal(ProofVerdict.Unavailable, (await Check(Apple(), FakeStores.AppleProof("ana"))).Verdict);
        _stores.Override = _ => throw new HttpRequestException("rede");
        Assert.Equal(ProofVerdict.Unavailable, (await Check(Apple(), FakeStores.AppleProof("ana"))).Verdict);
    }

    [Theory]
    [InlineData("teamPlayerId", "curto")]
    [InlineData("teamPlayerId", "com espaço aqui")]
    [InlineData("signature", "AAAA")]
    [InlineData("signature", "não é base64")]
    [InlineData("salt", "")]
    [InlineData("timestamp", "1798113600000")] // número em texto
    [InlineData("timestamp", -1L)]
    [InlineData("bundleId", "com.outro.app")] // campo a mais: o bundle nunca vem do app
    public void Apple_malformed_proof_is_refused_before_the_network(string field, object value)
    {
        var proof = FakeStores.AppleProof("ana");
        proof[field] = value;
        Assert.Null(Apple().Prepare(JsonSerializer.SerializeToElement(proof)));
        Assert.Empty(_stores.Requests);
    }

    // ------------------------------------------------------------------ ACC-04, ACC-14 · repetição

    [Fact]
    public async Task ACC_04_and_ACC_14_a_proof_is_reserved_released_without_effect_and_used_once()
    {
        var apple = Apple(new ProofLedger(_clock));
        var proof = FakeStores.AppleProof("ana");
        using (var first = await Check(apple, proof))
        {
            Assert.Equal(ProofVerdict.Valid, first.Verdict);
            Assert.Equal(ProofVerdict.Used, (await Check(apple, proof)).Verdict); // em uso agora
        } // sem efeito: solta
        using (var second = await Check(apple, proof))
        {
            Assert.Equal(ProofVerdict.Valid, second.Verdict);
            second.Lease!.MarkUsed();
        }
        Assert.Equal(ProofVerdict.Used, (await Check(apple, proof)).Verdict);
        proof["signature"] = " " + proof["signature"]; // a mesma assinatura com outro texto
        Assert.NotEqual(ProofVerdict.Valid, (await Check(apple, proof)).Verdict);
    }

    [Fact]
    public async Task ACC_04_the_same_proof_in_parallel_has_a_single_winner()
    {
        var apple = Apple();
        var proof = FakeStores.AppleProof("ana");
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => Check(apple, proof))));
        Assert.Single(all, r => r.Verdict == ProofVerdict.Valid);
        Assert.Equal(19, all.Count(r => r.Verdict == ProofVerdict.Used));
    }

    // ------------------------------------------------------------------ ticket e configuração

    [Fact]
    public void Switch_ticket_is_single_use_bound_to_the_account_and_expires()
    {
        var tickets = new SwitchTickets(_clock);
        var (from, to, store) = (Guid.NewGuid(), Guid.NewGuid(), new StoreIdentity("google", "abc"));
        var (text, _) = tickets.Issue(from, to, store);
        Assert.StartsWith("k_", text);
        Assert.Null(tickets.Take(text, to));           // de outra conta
        Assert.Null(tickets.Take(text + "x", from));
        Assert.Equal(to, tickets.Take(text, from)!.To);
        Assert.Null(tickets.Take(text, from));         // já usado

        var (old, _) = tickets.Issue(from, to, store);
        var (current, _) = tickets.Issue(from, to, store);
        Assert.Null(tickets.Take(old, from));          // um por conta
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(tickets.Take(current, from));      // vencido
    }

    [Theory]
    [InlineData("", "", "", true)]
    [InlineData("123", "id", "segredo", true)]
    [InlineData("123", "id", "", false)]
    [InlineData("", "id", "segredo", false)]
    [InlineData("123/../x", "id", "segredo", false)]
    public void Google_configured_by_halves_stops_the_startup(string app, string client, string secret, bool ok)
    {
        var options = new GoogleGamesOptions { GamesApplicationId = app, WebClientId = client, WebClientSecret = secret };
        if (ok) options.Validate();
        else Assert.Throws<InvalidOperationException>(options.Validate);
    }

    /// <summary>
    /// A raiz e a intermediária que vão no código são as da DigiCert (impressões conferidas), e a cadeia de verdade recusa um
    /// certificado que não é da Apple. O <c>gc-prod-12.cer</c> publicado foi conferido à mão contra ela (não vai no repositório).
    /// </summary>
    [Fact]
    public async Task The_real_trust_anchors_are_digicert_and_refuse_a_stranger()
    {
        Assert.Equal(ProofVerdict.Invalid, (await Check(Apple(trust: AppleTrust.DigiCert()), FakeStores.AppleProof("ana"))).Verdict);
        var pems = (await File.ReadAllTextAsync(Source("AppleTrust.cs"))).Split("-----BEGIN CERTIFICATE-----").Skip(1)
            .Select(p => X509Certificate2.CreateFromPem("-----BEGIN CERTIFICATE-----" + string.Join('\n', p[..p.IndexOf("\"\"\"", StringComparison.Ordinal)].Split('\n').Select(l => l.Trim()))))
            .Select(c => c.GetCertHashString(HashAlgorithmName.SHA256));
        Assert.Equal(["552F7BDCF1A7AF9E6CE672017F4F12ABF77240C78E761AC203D1D9D20AC89988", "46011EDE1C147EB2BC731A539B7C047B7EE93E48B9D3C3BA710CE132BBDFAC6B"], pems);
    }

    private static string Source(string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Path.Combine(d.FullName, "src", "Limiar.Server", "Auth", file) is var path && File.Exists(path)) return path;
        throw new FileNotFoundException(file);
    }
}
