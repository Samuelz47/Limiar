using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Contracts;
using Limiar.Server.Ads;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Tests.Ads;

/// <summary>App com o banco real, o relógio do teste e as chaves do <see cref="FakeAdMob"/> no lugar das do Google.</summary>
internal sealed class AdsApp(string connectionString, TimeProvider time, FakeAdMob google, string[]? adUnits = null,
    NpgsqlDataSource? storeDataSource = null, string environment = "Staging", ILoggerProvider? logs = null) : WebApplicationFactory<Program>
{
    /// <summary>A carteira que o Matchmaker usa, com as falhas que o teste quiser (P-417).</summary>
    public FaultyCashOutWallet Wallet { get; private set; } = null!;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        if (logs is not null) builder.ConfigureLogging(l => l.AddProvider(logs));
        builder.UseSetting("Jwt:Key", AuthApp.JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
        builder.UseSetting("ConnectionStrings:Limiar", connectionString);
        builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
        for (var i = 0; i < (adUnits?.Length ?? 0); i++) builder.UseSetting($"Ads:AdMob:AdUnitIds:{i}", adUnits![i]);
        builder.ConfigureTestServices(s =>
        {
            s.AddSingleton<IStartupFilter>(new RemoteIpFromHeader());
            s.RemoveAll<TimeProvider>();
            s.AddSingleton(time);
            s.RemoveAll<IAdMobKeySource>();
            s.AddSingleton(google.Source());
            s.RemoveAll<IWalletService>();
            s.AddSingleton<IWalletService>(sp => Wallet = new FaultyCashOutWallet(sp.GetRequiredService<PgWalletService>()));
            if (storeDataSource is not null)
            {
                s.RemoveAll<PgAdsStore>();
                s.AddSingleton(new PgAdsStore(storeDataSource));
            }
        });
    }

    /// <summary>IP remoto por pedido (<see cref="AuthApp.IpHeader"/>): o cadastro guest limita 3 contas por IP em 24 h.</summary>
    private sealed class RemoteIpFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, nextMiddleware) =>
            {
                if (ctx.Request.Headers.TryGetValue(AuthApp.IpHeader, out var ip)) ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                return nextMiddleware(ctx);
            });
            next(app);
        };
    }
}

/// <summary>
/// M4-T7 pela API (03 §3.7, 02 §3.3–3.4 e §7, 04 A4/A6; LED-02, LED-03): sessão, SSV com assinatura válida, inválida,
/// replay e nonce expirado, <c>409 SEATED</c>, <c>409 DAILY_LIMIT</c>, <c>429 COOLDOWN</c>, assinatura antes do banco.
/// </summary>
public sealed class AdsEndpointsTests(AuthDatabase db) : IClassFixture<AuthDatabase>, IDisposable
{
    private const string Ssv = "/api/ads/admob/ssv?";
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeAdMob _google = new();
    private readonly ManualTimeProvider _clock = new(T0);

    public void Dispose() => _google.Dispose();

    private AdsApp App(string[]? adUnits = null, NpgsqlDataSource? storeDataSource = null) =>
        new(db.ConnectionString, _clock, _google, adUnits, storeDataSource);

    private static int _ip;

    private static async Task<(HttpClient Http, Guid User)> LoginAsync(AdsApp app)
    {
        var http = app.CreateClient();
        var n = Interlocked.Increment(ref _ip);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/guest")
        {
            Content = JsonContent.Create(new { deviceId = "dev-" + Guid.NewGuid().ToString("N"), platform = "android", appVersion = "1.0.0" }),
        };
        req.Headers.Add(AuthApp.IpHeader, $"203.0.{n / 250}.{(n % 250) + 1}");
        var res = await http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return (http, Guid.Parse(body.GetProperty("userId").GetString()!));
    }

    private static async Task<JsonElement> OpenSessionAsync(HttpClient http)
    {
        var res = await http.PostAsync("/api/ads/session", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private string SignedSsv(Guid user, string nonce, string? transactionId = null, string adUnit = FakeAdMob.AdUnitNumber) =>
        Ssv + _google.Query(FakeAdMob.Content(user.ToString(), nonce, transactionId ?? Guid.NewGuid().ToString("N"), adUnit));

    private Task<long> Balance(Guid u) => db.LongAsync($"SELECT balance FROM wallets WHERE user_id = '{u}'");

    private Task<long> AdCredits(Guid u) => db.LongAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND reason = 'ad_reward'");

    private static async Task<string?> Code(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString();

    /// <summary>SEC-M4L-06: o <c>user_id</c> do SSV vira uuid antes do crédito; outro formato credita a mesma conta, uma vez.</summary>
    [Fact]
    public async Task SEC_M4L_06_the_ad_credit_reaches_the_account_whatever_the_format_of_the_user_id()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;
        var ssv = Ssv + _google.Query(FakeAdMob.Content(user.ToString("D").ToUpperInvariant(), nonce, Guid.NewGuid().ToString("N"), FakeAdMob.AdUnitNumber));
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(ssv)).StatusCode);
        Assert.Equal((1L, 2_300L), (await AdCredits(user), await Balance(user)));
    }

    [Fact]
    public async Task Session_requires_a_JWT_and_the_SSV_does_not()
    {
        await using var app = App();
        var anon = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/api/ads/session", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.GetAsync(Ssv + "a=1")).StatusCode); // anônimo, mas recusado pela assinatura
    }

    [Fact]
    public async Task Valid_SSV_credits_300_once_and_status_shows_the_cooldown_then_the_next_slot()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);

        var s = await OpenSessionAsync(http);
        var nonce = s.GetProperty("nonce").GetString()!;
        Assert.Equal(1, s.GetProperty("slot").GetInt32());
        Assert.Equal(T0.AddMinutes(30).ToUnixTimeMilliseconds(), s.GetProperty("expiresAt").GetInt64());

        _clock.Advance(TimeSpan.FromSeconds(40)); // o vídeo
        var ssv = await http.GetAsync(SignedSsv(user, nonce));
        Assert.Equal(HttpStatusCode.OK, ssv.StatusCode);
        Assert.Equal(2_300, await Balance(user)); // 2.000 do cadastro + 300 (o reward_amount=1 do AdMob é ignorado)

        var status = await http.GetFromJsonAsync<JsonElement>("/api/rewards/status");
        var ads = status.GetProperty("ads");
        Assert.Equal((1, 3, 300), (ads.GetProperty("usedToday").GetInt32(), ads.GetProperty("max").GetInt32(), ads.GetProperty("amount").GetInt32()));
        Assert.Equal(T0.AddSeconds(70).ToUnixTimeMilliseconds(), ads.GetProperty("nextAvailableAt").GetInt64());
        Assert.Equal(2_300, status.GetProperty("balance").GetInt64());

        var early = await http.PostAsync("/api/ads/session", null);
        Assert.Equal((HttpStatusCode.TooManyRequests, "COOLDOWN"), (early.StatusCode, await Code(early)));
        Assert.Equal(TimeSpan.FromSeconds(30), early.Headers.RetryAfter?.Delta);

        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(JsonValueKind.Null, (await http.GetFromJsonAsync<JsonElement>("/api/rewards/status")).GetProperty("ads").GetProperty("nextAvailableAt").ValueKind);
        var second = await OpenSessionAsync(http);
        Assert.Equal(2, second.GetProperty("slot").GetInt32());
        Assert.NotEqual(nonce, second.GetProperty("nonce").GetString());
    }

    [Fact]
    public async Task LED_02_the_same_signed_callback_five_times_is_answered_200_and_credited_once()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        var url = SignedSsv(user, (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!);

        var anon = app.CreateClient();
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => anon.GetAsync(url)));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode)); // 200 para o Google não repetir
        Assert.Equal(1, await AdCredits(user));
        Assert.Equal(2_300, await Balance(user));
    }

    [Fact]
    public async Task LED_03_after_three_ads_the_session_is_refused_with_DAILY_LIMIT()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        for (var i = 0; i < 3; i++)
        {
            var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce))).StatusCode);
            _clock.Advance(TimeSpan.FromSeconds(31));
        }
        var fourth = await http.PostAsync("/api/ads/session", null);
        var body = await fourth.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((HttpStatusCode.Conflict, "DAILY_LIMIT"), (fourth.StatusCode, body.GetProperty("error").GetProperty("code").GetString()));
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), body.GetProperty("nextAvailableAt").GetInt64());
        Assert.Equal(3, await AdCredits(user));
        Assert.Equal(2_900, await Balance(user));
    }

    [Fact]
    public async Task Invalid_signature_is_400_and_credits_nothing()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;

        using var forger = new FakeAdMob(_google.KeyId);
        var forged = await http.GetAsync(Ssv + forger.Query(FakeAdMob.Content(user.ToString(), nonce, "forged-1")));
        Assert.Equal((HttpStatusCode.BadRequest, "INVALID_SIGNATURE"), (forged.StatusCode, await Code(forged)));

        var unknownKey = await http.GetAsync(Ssv + _google.Query(FakeAdMob.Content(user.ToString(), nonce, "forged-2"), keyId: 1));
        Assert.Equal(HttpStatusCode.BadRequest, unknownKey.StatusCode);

        var real = SignedSsv(user, nonce, "real-1");
        var tampered = real.Replace("reward_amount=1&", "reward_amount=999999&", StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync(tampered)).StatusCode);

        Assert.Equal(0, await AdCredits(user));
        Assert.Equal(1, await db.LongAsync($"SELECT count(*) FROM ad_sessions WHERE nonce = '{nonce}' AND used_at IS NULL")); // o nonce segue válido
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(real)).StatusCode);
        Assert.Equal(1, await AdCredits(user));
    }

    [Fact]
    public async Task A5_ssv_invalid_signal_is_counted_in_memory_and_the_request_never_writes_a_flag()
    {
        // P-112, D-081 (M4-T13): 4201 e 4202 só contam no SsvSignalCollector; o job de hora em hora grava. Nada no pedido.
        await using var app = App(adUnits: [FakeAdMob.AdUnit]);
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;
        var signals = app.Services.GetRequiredService<Limiar.Server.Security.Jobs.SsvSignalCollector>();
        signals.Drain();
        var flagsBefore = await db.LongAsync("SELECT count(*) FROM security_flags");

        using var forger = new FakeAdMob(_google.KeyId);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync(Ssv + forger.Query(FakeAdMob.Content(user.ToString(), nonce, "forged-9")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, "n_naoexiste000000000009"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce, adUnit: "9999999999"))).StatusCode);

        var w = signals.Drain();
        Assert.Equal(1, w.Rejected["BadSignature"]);
        Assert.Equal(2, w.Refused.Where(kv => kv.Key.UserId == user.ToString()).Sum(kv => kv.Value));
        Assert.Contains(w.Refused.Keys, k => k.Outcome == "AD_UNIT");
        Assert.Equal(flagsBefore, await db.LongAsync("SELECT count(*) FROM security_flags"));
    }

    [Fact]
    public async Task Expired_nonce_is_answered_200_and_credits_nothing()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;

        _clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().GetAsync(SignedSsv(user, nonce))).StatusCode);

        Assert.Equal(0, await AdCredits(user));
        Assert.Equal(2_000, await Balance(user));
        Assert.Equal(0, await db.LongAsync($"SELECT count(*) FROM daily_rewards_log WHERE user_id = '{user}' AND kind = 'ad'")); // não gastou slot
    }

    /// <summary>
    /// P-560: o <c>ad_unit</c> do SSV é só o número. <c>2747237135</c> é o exemplo da tabela de parâmetros da documentação
    /// oficial (https://developers.google.com/admob/android/ssv); o publisher é o de teste, público, do Google.
    /// </summary>
    [Theory]
    [InlineData("ca-app-pub-3940256099942544/2747237135")]
    [InlineData("2747237135")]
    public async Task P_560_the_numeric_ad_unit_of_the_official_example_credits_once_in_both_config_forms(string configured)
    {
        await using var app = App(adUnits: [FakeAdMob.AdUnit, configured]);
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;

        foreach (var refused in new[] { "", "2747237136", "27472371350", "2747237135 ", "/2747237135" })
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce, adUnit: refused))).StatusCode);
        Assert.Equal((0L, 2_000L), (await AdCredits(user), await Balance(user)));

        var url = SignedSsv(user, nonce, "18fa792de1bca816048293fc71035638" + configured.Length, adUnit: "2747237135");
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(url)).StatusCode);
        Assert.Equal((1L, 2_300L), (await AdCredits(user), await Balance(user)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ca-app-pub-…/…")]
    public async Task P_560_a_list_with_only_invalid_items_refuses_instead_of_accepting_everything(string configured)
    {
        await using var app = App(adUnits: [configured]);
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;
        foreach (var adUnit in new[] { "2747237135", configured })
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce, adUnit: adUnit))).StatusCode);
        Assert.Equal((0L, 2_000L), (await AdCredits(user), await Balance(user)));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task SEC_R236_01_production_without_the_list_answers_200_and_credits_nothing(bool configured, int credits)
    {
        using var logs = new AdsLogs();
        await using var app = new AdsApp(db.AppConnectionString, _clock, _google, configured ? [FakeAdMob.AdUnit] : null,
            environment: "Production", logs: logs);
        var (http, user) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce))).StatusCode);

        Assert.Equal((credits, 2_000L + (300 * credits)), (await AdCredits(user), await Balance(user)));
        Assert.Equal(configured ? 0 : 1, logs.Lines.Count(l => l.Id == 4211 && l.Level == LogLevel.Error));
        Assert.DoesNotContain(logs.Lines, l => l.Id == 4208);
    }

    [Fact]
    public async Task SEC_R236_02_callback_text_is_filtered_before_the_log_and_the_signal()
    {
        const string Bad = "[4401]\ncrit: x[4402]";
        using var logs = new AdsLogs();
        await using var app = new AdsApp(db.ConnectionString, _clock, _google, logs: logs);
        var signals = app.Services.GetRequiredService<Limiar.Server.Security.Jobs.SsvSignalCollector>();
        signals.Drain();

        var content = FakeAdMob.Content(Bad, Bad, Bad, Bad);
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().GetAsync(Ssv + _google.Query(content))).StatusCode);
        var valid = FakeAdMob.Content(Bad, Bad, "tx-sec-r236-02", Bad); // passa do transaction_id e para no user_id
        Assert.Equal(HttpStatusCode.OK, (await app.CreateClient().GetAsync(Ssv + _google.Query(valid))).StatusCode);

        var refused = logs.Lines.Where(l => l.Id == 4202).ToList();
        Assert.Equal(2, refused.Count);
        Assert.All(refused, l => Assert.Equal(-1, l.Text.IndexOfAny(['[', ']', '\n', '\r'])));
        Assert.All(refused, l => Assert.Contains("user_id ?4401??crit??x?4402?", l.Text, StringComparison.Ordinal));
        Assert.All(signals.Drain().Refused.Keys, k => Assert.Equal("?4401??crit??x?4402?", k.UserId));
        Assert.Equal(0, await db.LongAsync("SELECT count(*) FROM chip_ledger WHERE ref_id = 'tx-sec-r236-02'"));
    }

    /// <summary>As linhas de log das rotas de anúncio, já formatadas.</summary>
    private sealed class AdsLogs : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<(int Id, LogLevel Level, string Text)> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) =>
            categoryName == typeof(Limiar.Server.Api.AdsEndpoints).FullName ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue((eventId.Id, logLevel, formatter(state, exception)));

        public void Dispose() { }
    }

    [Fact]
    public async Task Callback_for_another_users_nonce_or_an_unknown_ad_unit_credits_nothing()
    {
        await using var app = App(adUnits: [FakeAdMob.AdUnit]);
        var (http, user) = await LoginAsync(app);
        var (_, other) = await LoginAsync(app);
        var nonce = (await OpenSessionAsync(http)).GetProperty("nonce").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(other, nonce))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce, adUnit: "1111111111"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce, transactionId: new string('x', 65)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, "n_naoexiste000000000000"))).StatusCode);
        Assert.Equal((0L, 0L), (await AdCredits(user), await AdCredits(other)));

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(SignedSsv(user, nonce))).StatusCode);
        Assert.Equal((1L, 0L), (await AdCredits(user), await AdCredits(other)));
    }

    [Fact]
    public async Task Seated_user_gets_409_SEATED()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        await SitAsync(app, user);
        await AssertSeatedAsync(http, user);
    }

    // ------------------------------------------------ escrow órfão (P-417, D-152)

    private static Task<JoinResult> JoinAsync(AdsApp app, Guid user) => app.Services.GetRequiredService<Matchmaker>().JoinAsync(
        new JoinRequest(new MatchmakingPlayer(user.ToString(), "Nome", $"dev-{user}", "10.1.1.1"), "rookie", 500));

    private static async Task SitAsync(AdsApp app, Guid user) => Assert.Equal(JoinStatus.Seated, (await JoinAsync(app, user)).Status);

    /// <summary><c>409 SEATED</c>, sem sessão, com o escrow de 500 intacto e nada devolvido.</summary>
    private async Task AssertSeatedAsync(HttpClient http, Guid user)
    {
        var res = await http.PostAsync("/api/ads/session", null);
        Assert.Equal((HttpStatusCode.Conflict, "SEATED"), (res.StatusCode, await Code(res)));
        Assert.Equal(0, await db.LongAsync($"SELECT count(*) FROM ad_sessions WHERE user_id = '{user}'"));
        Assert.Equal(500, await db.LongAsync($"SELECT stack FROM table_escrow WHERE user_id = '{user}'"));
        Assert.Equal(0, await CrashPayments(user));
    }

    private Task<long> CrashPayments(Guid u) => db.LongAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND idempotency_key LIKE 'crash:%'");

    private static async Task UntilAsync(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "não aconteceu em 20 s");
            await Task.Delay(5);
        }
    }

    /// <summary>O escrow ficou numa mesa de outro processo: volta à carteira, uma vez, e o anúncio abre no mesmo pedido, também com pedidos juntos.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task P_417_orphan_escrow_is_returned_and_the_session_opens(int requests)
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        var table = "m" + user.ToString("N")[..12];
        await using (var dead = LimiarDbContext.CreateDataSource(db.ConnectionString)) // o processo que caiu
            Assert.True((await new PgWalletService(new LedgerService(dead)).BuyInAsync(
                new BuyInRequest(table, 0, "rookie", EscrowOwner.User(user.ToString()), 500, $"buyin:{table}:0:x"))).Ok);

        var answers = await Task.WhenAll(Enumerable.Range(0, requests).Select(_ => http.PostAsync("/api/ads/session", null)));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));

        Assert.Equal((2_000L, 1L), (await Balance(user), await CrashPayments(user)));
        Assert.Equal(0, await db.LongAsync($"SELECT count(*) FROM table_escrow WHERE user_id = '{user}'"));
        Assert.Equal(0, await db.LongAsync($"SELECT COALESCE(SUM(delta), 0)::bigint FROM chip_ledger WHERE ref_id = '{table}'"));
    }

    /// <summary>Saiu, mas o cash-out não teve resposta: assento em quarentena, com a mesa sã ou suspensa (04 A7).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P_417_seat_in_quarantine_still_gets_409_SEATED(bool suspended)
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        await SitAsync(app, user);
        var matchmaker = app.Services.GetRequiredService<Matchmaker>();
        app.Wallet.OnCashOut = (request, inner) => request.IdempotencyKey.StartsWith("crash:", StringComparison.Ordinal)
            ? inner(request) // a carteira pagaria: só a guarda do Matchmaker impede
            : suspended && !request.IdempotencyKey.EndsWith(":e", StringComparison.Ordinal)
                ? new(WalletResult.Fail(ErrorCodes.InvalidAmount, 0))
                : throw new TimeoutException("carteira sem resposta (teste)");
        Assert.True((await matchmaker.LeaveAsync(user.ToString())).Ok);
        await UntilAsync(() => matchmaker.QuarantinedSeats == 1);
        Assert.Equal(suspended ? 1 : 0, matchmaker.SuspendedTables);

        await AssertSeatedAsync(http, user);
    }

    /// <summary>O buy-in gravou e a resposta ainda não chegou ao Matchmaker: o jogador não está no registro, mas vai sentar.</summary>
    [Fact]
    public async Task P_417_buy_in_in_flight_still_gets_409_SEATED()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        _ = app.Services.GetRequiredService<Matchmaker>();
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Wallet.OnBuyIn = async (request, inner) =>
        {
            var result = await inner(request);
            committed.TrySetResult();
            await answer.Task;
            return result;
        };
        var join = JoinAsync(app, user);
        await committed.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var ad = AssertSeatedAsync(http, user);
        bool waited;
        try
        {
            await Task.Delay(200);
            waited = !ad.IsCompleted; // espera o laço, que está no buy-in
        }
        finally { answer.SetResult(); } // solto antes de qualquer asserção: o laço preso seguraria o fim do teste

        await ad;
        Assert.True(waited);
        Assert.Equal(JoinStatus.Seated, (await join).Status);
    }

    [Fact]
    public async Task Session_is_limited_to_30_requests_per_minute_per_user()
    {
        await using var app = App();
        var (http, user) = await LoginAsync(app);
        for (var i = 0; i < 30; i++) Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/api/ads/session", null)).StatusCode);
        var limited = await http.PostAsync("/api/ads/session", null);
        Assert.Equal((HttpStatusCode.TooManyRequests, "RATE_LIMITED"), (limited.StatusCode, await Code(limited)));
        Assert.Equal(1, await db.LongAsync($"SELECT count(*) FROM ad_sessions WHERE user_id = '{user}'")); // a aberta foi reaproveitada
    }

    [Fact]
    public async Task The_signature_is_checked_before_any_database_access()
    {
        // O store do SSV aponta para um banco que não existe: se a api tocasse o banco antes da assinatura, a recusa falharia.
        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=2;Database=nada;Username=x;Password=y");
        await using var app = App(storeDataSource: dead);
        var anon = app.CreateClient();
        using var forger = new FakeAdMob(_google.KeyId);

        var forged = await anon.GetAsync(Ssv + forger.Query(FakeAdMob.Content(Guid.NewGuid().ToString(), "n_abcdefghijklmnopqrstuv", "t-1")));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        // Contraprova: com assinatura válida o mesmo pedido chega ao banco (e falha, porque ele não existe).
        var reached = false;
        try { reached = (await anon.GetAsync(SignedSsv(Guid.NewGuid(), "n_abcdefghijklmnopqrstuv"))).StatusCode == HttpStatusCode.InternalServerError; }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or InvalidOperationException) { reached = true; }
        Assert.True(reached);
    }
}
