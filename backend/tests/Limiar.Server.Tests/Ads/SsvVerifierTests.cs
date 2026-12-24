using System.Security.Cryptography;
using System.Text;
using Limiar.Server.Ads;
using Limiar.Server.Tests.Hubs;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Tests.Ads;

/// <summary>
/// Um "Google" local para os testes: chave ECDSA P-256 gerada no teste, callback no formato do AdMob (campos em ordem
/// alfabética, <c>signature</c> base64url DER e <c>key_id</c> no fim). Nenhum teste usa rede.
/// </summary>
internal sealed class FakeAdMob : IDisposable
{
    /// <summary>O bloco Rewarded de teste do Google como o painel o mostra (a forma da configuração).</summary>
    public const string AdUnit = "ca-app-pub-3940256099942544/5224354917";

    /// <summary>O mesmo bloco como o Google o manda no SSV: só o número (P-560).</summary>
    public const string AdUnitNumber = "5224354917";

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public FakeAdMob(long keyId = 3335741209) => KeyId = keyId;

    public long KeyId { get; }

    public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

    public int Fetches { get; private set; }

    /// <summary>Fonte de chaves que conta as buscas (e pode falhar).</summary>
    public IAdMobKeySource Source(Func<int, bool>? fail = null) => new Src(this, fail);

    public static string Content(string userId, string nonce, string transactionId, string adUnit = AdUnitNumber, long timestamp = 1796320800000) =>
        $"ad_network=5450213213286189855&ad_unit={Uri.EscapeDataString(adUnit)}&custom_data={Uri.EscapeDataString(nonce)}" +
        $"&reward_amount=1&reward_item=Reward&timestamp={timestamp}&transaction_id={Uri.EscapeDataString(transactionId)}" +
        $"&user_id={Uri.EscapeDataString(userId)}";

    public string Sign(string content) =>
        Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(content), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A query completa como o Google manda (sem o <c>?</c>).</summary>
    public string Query(string content, long? keyId = null) => $"{content}&signature={Sign(content)}&key_id={keyId ?? KeyId}";

    public void Dispose() => _key.Dispose();

    private sealed class Src(FakeAdMob owner, Func<int, bool>? fail) : IAdMobKeySource
    {
        public Task<IReadOnlyDictionary<long, byte[]>> FetchAsync(CancellationToken ct)
        {
            owner.Fetches++;
            if (fail?.Invoke(owner.Fetches) == true) throw new HttpRequestException("sem rede (teste)");
            return Task.FromResult<IReadOnlyDictionary<long, byte[]>>(new Dictionary<long, byte[]> { [owner.KeyId] = owner.PublicKey });
        }
    }
}

/// <summary>Assinatura do SSV (02 §3.4 passo 1, 04 A6 "Verificação SSV testada…"): válida, inválida, adulterada, malformada.</summary>
public sealed class SsvVerifierTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeAdMob _google = new();
    private readonly ManualTimeProvider _clock = new(T0);

    private SsvVerifier Verifier(IAdMobKeySource? source = null) =>
        new(new AdMobKeyCache(source ?? _google.Source(), _clock, NullLogger<AdMobKeyCache>.Instance));

    private static string Content() => FakeAdMob.Content(Guid.NewGuid().ToString(), "n_abcdefghijklmnopqrstuv", "18fa792de1bca816048293fc71035638");

    public void Dispose() => _google.Dispose();

    [Fact]
    public async Task Valid_signature_yields_the_decoded_fields()
    {
        var user = Guid.NewGuid().ToString();
        var content = FakeAdMob.Content(user, "n_abcdefghijklmnopqrstuv", "18fa792de1bca816048293fc71035638");

        var v = await Verifier().VerifyAsync("?" + _google.Query(content), default);

        Assert.Equal(SsvVerdict.Valid, v.Verdict);
        Assert.Equal(new SsvCallback("5450213213286189855", FakeAdMob.AdUnitNumber, "n_abcdefghijklmnopqrstuv", "1", "Reward",
            1796320800000, "18fa792de1bca816048293fc71035638", user, _google.KeyId), v.Callback);
    }

    [Fact]
    public async Task Signature_from_another_key_is_refused()
    {
        using var forger = new FakeAdMob(_google.KeyId); // mesmo key_id, chave privada diferente
        var v = await Verifier().VerifyAsync("?" + forger.Query(Content()), default);
        Assert.Equal((SsvVerdict.BadSignature, (SsvCallback?)null), (v.Verdict, v.Callback));
    }

    [Theory]
    [InlineData("user_id=", "user_id=00000000-0000-0000-0000-000000000001&x=")] // troca o usuário
    [InlineData("custom_data=n_", "custom_data=n_X")]                           // troca o nonce
    [InlineData("reward_amount=1", "reward_amount=1000")]
    public async Task Tampering_with_any_signed_field_breaks_the_signature(string from, string to)
    {
        var content = Content();
        var query = _google.Query(content);
        var tampered = query.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(query, tampered);
        Assert.Equal(SsvVerdict.BadSignature, (await Verifier().VerifyAsync(tampered, default)).Verdict);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("?")]
    [InlineData("?transaction_id=1&user_id=u&custom_data=n_a&timestamp=1")]          // sem assinatura
    [InlineData("?signature=AAAAAAAAAAAA&key_id=1")]                                 // sem conteúdo
    [InlineData("?a=1&signature=AAAAAAAAAAAA&key_id=1&extra=1")]                     // parâmetro depois do key_id
    [InlineData("?a=1&signature=AAAAAAAAAAAA&key_id=-1")]
    [InlineData("?a=1&signature=AAAAAAAAAAAA&key_id=abc")]
    [InlineData("?a=1&signature=!!!&key_id=1")]
    [InlineData("?a=1&key_id=1&signature=AAAAAAAAAAAA")]                             // ordem trocada
    public async Task Malformed_queries_are_refused_before_any_key_lookup(string? query)
    {
        var v = await Verifier().VerifyAsync(query, default);
        Assert.Equal(SsvVerdict.Malformed, v.Verdict);
        Assert.Equal(0, _google.Fetches);
    }

    [Fact]
    public async Task Query_over_the_size_cap_is_refused_before_crypto()
    {
        var content = Content() + "&pad=" + new string('a', SsvVerifier.MaxQueryLength);
        Assert.Equal(SsvVerdict.Malformed, (await Verifier().VerifyAsync(_google.Query(content), default)).Verdict);
        Assert.Equal(0, _google.Fetches);
    }

    [Theory]
    [InlineData("transaction_id")]
    [InlineData("user_id")]
    [InlineData("custom_data")]
    [InlineData("timestamp")]
    public async Task Validly_signed_callback_missing_a_required_field_is_malformed(string field)
    {
        var parts = Content().Split('&').Where(p => !p.StartsWith(field + "=", StringComparison.Ordinal));
        var content = string.Join('&', parts);
        Assert.Equal(SsvVerdict.Malformed, (await Verifier().VerifyAsync(_google.Query(content), default)).Verdict);
    }

    [Fact]
    public async Task Validly_signed_callback_with_a_repeated_field_is_malformed()
    {
        var content = Content() + "&user_id=" + Guid.NewGuid();
        Assert.Equal(SsvVerdict.Malformed, (await Verifier().VerifyAsync(_google.Query(content), default)).Verdict);
    }

    [Fact]
    public async Task Unknown_key_id_reloads_at_most_once_per_minute()
    {
        var verifier = Verifier();
        Assert.Equal(SsvVerdict.Valid, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict);
        Assert.Equal(1, _google.Fetches);

        for (var i = 0; i < 20; i++) // key_id forjado logo depois da busca: nenhuma busca nova
            Assert.Equal(SsvVerdict.UnknownKey, (await verifier.VerifyAsync(_google.Query(Content(), keyId: 42 + i), default)).Verdict);
        Assert.Equal(1, _google.Fetches);

        _clock.Advance(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 20; i++) // um minuto depois, em rajada: uma busca só
            Assert.Equal(SsvVerdict.UnknownKey, (await verifier.VerifyAsync(_google.Query(Content(), keyId: 7 + i), default)).Verdict);
        Assert.Equal(2, _google.Fetches);
        Assert.Equal(SsvVerdict.Valid, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict); // cache: sem busca
        Assert.Equal(2, _google.Fetches);
    }

    [Fact]
    public async Task Concurrent_callbacks_wait_for_the_first_key_fetch_instead_of_failing()
    {
        // Regressão: na 1ª busca, as chamadas simultâneas viam o cache vazio e respondiam 503 (o LED-02 pela API achou).
        var gate = new TaskCompletionSource();
        var verifier = Verifier(new SlowSource(_google.Source(), gate.Task));
        var calls = Enumerable.Range(0, 10).Select(_ => verifier.VerifyAsync(_google.Query(Content()), default)).ToArray();
        gate.SetResult();
        var verdicts = await Task.WhenAll(calls);
        Assert.All(verdicts, v => Assert.Equal(SsvVerdict.Valid, v.Verdict));
        Assert.Equal(1, _google.Fetches);
    }

    private sealed class SlowSource(IAdMobKeySource inner, Task gate) : IAdMobKeySource
    {
        public async Task<IReadOnlyDictionary<long, byte[]>> FetchAsync(CancellationToken ct)
        {
            await gate;
            return await inner.FetchAsync(ct);
        }
    }

    [Fact]
    public async Task Keys_are_cached_for_24h_and_a_failed_refresh_keeps_the_old_ones()
    {
        var verifier = Verifier(_google.Source(fail: n => n >= 2)); // a 1ª busca funciona, as seguintes falham
        Assert.Equal(SsvVerdict.Valid, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict);
        _clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(SsvVerdict.Valid, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict);
        Assert.Equal(1, _google.Fetches);

        _clock.Advance(TimeSpan.FromHours(2)); // venceu: tenta buscar, falha, usa as antigas
        Assert.Equal(SsvVerdict.Valid, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict);
        Assert.Equal(2, _google.Fetches);
        Assert.Equal(SsvVerdict.Valid, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict); // sem martelar
        Assert.Equal(2, _google.Fetches);
    }

    [Fact]
    public async Task No_keys_at_all_is_reported_as_unavailable_so_google_retries()
    {
        var verifier = Verifier(_google.Source(fail: _ => true));
        Assert.Equal(SsvVerdict.KeysUnavailable, (await verifier.VerifyAsync(_google.Query(Content()), default)).Verdict);
    }

    [Fact]
    public void The_google_key_file_is_parsed_and_non_P256_entries_are_ignored()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var json = $$"""
            {"keys":[
              {"keyId":{{_google.KeyId}},"pem":"-----BEGIN PUBLIC KEY-----\n…","base64":"{{Convert.ToBase64String(_google.PublicKey)}}"},
              {"keyId":7,"base64":"{{Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo())}}"},
              {"keyId":8,"base64":"não é base64"},
              {"base64":"{{Convert.ToBase64String(_google.PublicKey)}}"}
            ]}
            """;
        var keys = GoogleAdMobKeySource.Parse(json);
        Assert.Equal([_google.KeyId], keys.Keys);
        Assert.Equal(_google.PublicKey, keys[_google.KeyId]);
        Assert.Empty(GoogleAdMobKeySource.Parse("""{"outra":1}"""));
    }
}
