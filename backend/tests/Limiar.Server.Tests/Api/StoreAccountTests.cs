using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Auth;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Api;

/// <summary>O <c>Program</c> com as duas lojas configuradas (<see cref="FakeStores"/>) e todo o log guardado.</summary>
internal sealed class StoreApp(string connectionString, bool stores = true, IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    public FakeStores Stores { get; } = new();
    public ConcurrentQueue<string> Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Staging");
        builder.UseSetting("Jwt:Key", AuthApp.JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
        builder.UseSetting("ConnectionStrings:Limiar", connectionString);
        builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
        builder.UseSetting("Auth:MaxGuestsPerIp", "10000"); // o TestServer não tem IP: todos dividem o mesmo balde
        builder.UseSetting("Auth:RequestsPerMinutePerIp", "10000");
        if (stores)
        {
            builder.UseSetting("Auth:Google:GamesApplicationId", "123456789");
            builder.UseSetting("Auth:Google:WebClientId", FakeStores.WebClientId);
            builder.UseSetting("Auth:Google:WebClientSecret", FakeStores.WebClientSecret);
            builder.UseSetting("Auth:Apple:BundleId", FakeStores.BundleId);
        }
        foreach (var (key, value) in settings ?? new Dictionary<string, string>()) builder.UseSetting(key, value);
        builder.ConfigureLogging(l => l.AddProvider(new Capture(Logs)).SetMinimumLevel(LogLevel.Trace));
        builder.ConfigureTestServices(s =>
        {
            s.AddSingleton(new StoreHttp(Stores));
            s.AddSingleton(FakeStores.Pki.Trust);
        });
    }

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

/// <summary>Um aparelho com uma conta aberta.</summary>
internal sealed record Phone(HttpClient Http, string DeviceId, string UserId, string Access, string Refresh, bool Created = false);

internal static class Accounts
{
    public static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(this HttpClient http, string path, object? body, string? bearer = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(this HttpClient http, string path, string bearer)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public static string Code(this (HttpStatusCode Status, JsonElement Body) r) =>
        r.Body.ValueKind == JsonValueKind.Object && r.Body.TryGetProperty("error", out var e) ? $"{(int)r.Status} {e.GetProperty("code").GetString()}" : ((int)r.Status).ToString();

    public static string NewDevice() => "aparelho-" + Guid.NewGuid().ToString("N");

    public static async Task<Phone> GuestAsync(this WebApplicationFactory<Program> app, string? device = null)
    {
        device ??= NewDevice();
        var http = app.CreateClient();
        var r = await http.PostAsync("/api/auth/guest", new { deviceId = device, platform = "android", appVersion = "1.0.0" });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        return PhoneOf(http, device, r.Body);
    }

    public static Phone PhoneOf(HttpClient http, string device, JsonElement body) =>
        new(http, device, body.GetProperty("userId").GetString()!, body.GetProperty("accessToken").GetString()!, body.GetProperty("refreshToken").GetString()!,
            body.TryGetProperty("created", out var c) && c.GetBoolean());

    public static Task<(HttpStatusCode Status, JsonElement Body)> StoreAsync(this HttpClient http, object proof, string device, string provider = "google", string? platform = null) =>
        http.PostAsync($"/api/auth/store/{provider}", new { deviceId = device, platform = platform ?? (provider == "google" ? "android" : "ios"), appVersion = "1.0.0", proof });

    public static async Task<Phone> StoreAsync(this WebApplicationFactory<Program> app, string player, string? device = null)
    {
        device ??= NewDevice();
        var http = app.CreateClient();
        var r = await http.StoreAsync(FakeStores.GoogleProof(player), device);
        Assert.Equal("200", r.Code());
        return PhoneOf(http, device, r.Body);
    }

    public static Task<(HttpStatusCode Status, JsonElement Body)> LinkAsync(this Phone p, object proof, string provider = "google") =>
        p.Http.PostAsync($"/api/auth/link/{provider}", new { refreshToken = p.Refresh, proof }, p.Access);

    public static Task<(HttpStatusCode Status, JsonElement Body)> RefreshAsync(this Phone p) => p.Http.PostAsync("/api/auth/refresh", new { refreshToken = p.Refresh });

    public static Task<(HttpStatusCode Status, JsonElement Body)> DeleteAsync(this Phone p) =>
        p.Http.PostAsync("/api/me/delete", new { refreshToken = p.Refresh, confirm = "EXCLUIR" }, p.Access);
}

/// <summary>ACC-04 a ACC-14 (03 §3.8.11): vincular, entrar pela loja e trocar de conta, pela api, com o papel <c>limiar_app</c>.</summary>
public sealed class StoreAccountTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>, IAsyncLifetime
{
    private readonly StoreApp _app = new(fx.AppConnectionString);
    private readonly PgDatabase _db = new(fx.AppConnectionString);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static string NewPlayer() => "g" + Guid.NewGuid().ToString("N");
    private Task<long> LedgerRowsAsync(string user) => _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{user}'");
    private Task<long> BalanceAsync(string user) => _db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'");
    private Task<long> LinksAsync(string user) => _db.ScalarAsync($"SELECT count(*) FROM auth_identities WHERE user_id = '{user}' AND provider <> 'guest'");

    // ------------------------------------------------------------------ rotas

    [Fact]
    public async Task Routes_refuse_other_stores_other_platforms_and_unconfigured_stores()
    {
        var p = await _app.GuestAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await p.Http.StoreAsync(FakeStores.GoogleProof("x"), p.DeviceId, "outro")).Status);
        Assert.Equal("400 INVALID_REQUEST", (await p.Http.StoreAsync(FakeStores.GoogleProof("x"), p.DeviceId, platform: "ios")).Code());
        Assert.Equal("400 INVALID_REQUEST", (await p.Http.StoreAsync(FakeStores.AppleProof("x"), p.DeviceId, "apple", "android")).Code());
        Assert.Equal("400 INVALID_REQUEST", (await p.Http.StoreAsync(new { authCode = "x", playerId = "y" }, p.DeviceId)).Code());
        Assert.Equal("400 INVALID_REQUEST", (await p.Http.StoreAsync(new { authCode = new string('x', 5000) }, p.DeviceId)).Code());
        Assert.Equal("400 INVALID_REQUEST", (await p.LinkAsync("texto")).Code());
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Http.PostAsync("/api/auth/link/google", new { })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Http.PostAsync("/api/auth/switch", new { })).Status);
        Assert.Empty(_app.Stores.Requests);

        await _app.DisposeAsync(); // uma instância por banco
        await using var bare = new StoreApp(fx.AppConnectionString, stores: false);
        var q = await bare.GuestAsync();
        Assert.Equal("501 NOT_IMPLEMENTED", (await q.Http.StoreAsync(FakeStores.GoogleProof("x"), q.DeviceId)).Code());
        Assert.Equal("501 NOT_IMPLEMENTED", (await q.LinkAsync(FakeStores.AppleProof("x"), "apple")).Code());
    }

    // ------------------------------------------------------------------ provas (DoD)

    [Fact]
    public async Task DoD_a_false_expired_or_foreign_proof_is_refused_and_writes_nothing()
    {
        var p = await _app.GuestAsync();
        var before = await _db.ScalarAsync("SELECT (SELECT count(*) FROM users) + (SELECT count(*) FROM auth_identities) + (SELECT count(*) FROM signup_marks) + (SELECT count(*) FROM refresh_tokens)");
        object[] google = [new { authCode = "falso" }, new { authCode = "jogador:outro-jogo" }, new { authCode = "jogador:sem-id" }];
        object[] apple = [FakeStores.AppleProof("a", DateTimeOffset.UtcNow.AddMinutes(-6)), FakeStores.AppleProof("a", bundleId: "com.outro.app"), FakeStores.AppleProof("a", id: "UnknownID")];
        foreach (var (provider, proofs) in new[] { ("google", google), ("apple", apple) })
        foreach (var proof in proofs)
        {
            Assert.Equal("401 INVALID_PROOF", (await p.Http.StoreAsync(proof, Accounts.NewDevice(), provider)).Code());
            Assert.Equal("401 INVALID_PROOF", (await p.LinkAsync(proof, provider)).Code());
        }
        Assert.Equal(before, await _db.ScalarAsync("SELECT (SELECT count(*) FROM users) + (SELECT count(*) FROM auth_identities) + (SELECT count(*) FROM signup_marks) + (SELECT count(*) FROM refresh_tokens)"));
    }

    [Fact]
    public async Task ACC_04_and_ACC_14_an_apple_proof_has_one_effect_and_survives_a_refusal()
    {
        var player = NewPlayer();
        var proof = FakeStores.AppleProof(player);
        var http = _app.CreateClient();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => http.StoreAsync(proof, Accounts.NewDevice(), "apple")));
        Assert.Single(results, r => r.Status == HttpStatusCode.OK);
        Assert.All(results.Where(r => r.Status != HttpStatusCode.OK), r => Assert.Equal("401 PROOF_USED", r.Code()));
        Assert.Equal("401 PROOF_USED", (await http.StoreAsync(proof, Accounts.NewDevice(), "apple")).Code());

        // Recusa (a conta já tem outro perfil) não gasta a prova.
        var p = await _app.GuestAsync();
        Assert.Equal("200", (await p.LinkAsync(FakeStores.AppleProof(NewPlayer()), "apple")).Code());
        var free = FakeStores.AppleProof(NewPlayer());
        Assert.Equal("409 ALREADY_LINKED", (await p.LinkAsync(free, "apple")).Code());
        Assert.Equal("200", (await (await _app.GuestAsync()).LinkAsync(free, "apple")).Code());
    }

    [Fact]
    public async Task ACC_05_store_down_or_slow_is_503_without_effect_and_the_guest_goes_on()
    {
        var p = await _app.GuestAsync();
        _app.Stores.Override = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Equal("503 PROVIDER_UNAVAILABLE", (await p.LinkAsync(FakeStores.GoogleProof("x"))).Code());
        Assert.Equal("503 PROVIDER_UNAVAILABLE", (await p.Http.StoreAsync(FakeStores.AppleProof("x"), p.DeviceId, "apple")).Code());
        Assert.Equal(0, await LinksAsync(p.UserId));

        // Lenta: nenhuma transação aberta enquanto espera, no máximo 16 ao mesmo tempo, e o cadastro convidado segue.
        _app.Stores.Override = null;
        var gate = new TaskCompletionSource();
        _app.Stores.Gate = gate.Task;
        var seen = _app.Stores.Requests.Count;
        var slow = Enumerable.Range(0, StoreAccountService.MaxConcurrentProofs).Select(_ => p.Http.StoreAsync(FakeStores.GoogleProof(NewPlayer()), Accounts.NewDevice())).ToList();
        for (var i = 0; i < 200 && _app.Stores.Requests.Count < seen + slow.Count; i++) await Task.Delay(10);
        Assert.Equal("503 PROVIDER_UNAVAILABLE", (await p.Http.StoreAsync(FakeStores.GoogleProof("y"), p.DeviceId)).Code());
        Assert.Equal(0, await _db.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = 'limiar' AND state LIKE 'idle in transaction%'"));
        await _app.GuestAsync();
        gate.SetResult();
        Assert.All(await Task.WhenAll(slow), r => Assert.Equal("200", r.Code()));
    }

    // ------------------------------------------------------------------ aparelho novo (DoD)

    [Theory]
    [InlineData("google")]
    [InlineData("apple")]
    public async Task ACC_06_DoD_link_and_enter_on_another_phone_keeps_balance_items_and_ledger(string provider)
    {
        var player = NewPlayer();
        object Proof() => provider == "google" ? FakeStores.GoogleProof(player) : FakeStores.AppleProof(player);
        var old = await _app.GuestAsync();
        await _db.SetBalanceAsync(old.UserId, 3_150);
        await _db.ExecAsync($"INSERT INTO user_cosmetics (user_id, cosmetic_id) SELECT '{old.UserId}', id FROM cosmetics WHERE sku = 'back_waves'");
        Assert.Equal("200", (await old.LinkAsync(Proof(), provider)).Code());
        Assert.Equal("200", (await old.LinkAsync(Proof(), provider)).Code()); // já vinculados: sem efeito
        var rows = await LedgerRowsAsync(old.UserId);

        var device = Accounts.NewDevice();
        var r = await old.Http.StoreAsync(Proof(), device, provider);
        Assert.False(r.Body.GetProperty("created").GetBoolean());
        var phone = Accounts.PhoneOf(old.Http, device, r.Body);
        Assert.Equal(old.UserId, phone.UserId);
        Assert.Equal(3_150, (await phone.Http.GetAsync("/api/wallet", phone.Access)).Body.GetProperty("balance").GetInt64());
        var catalog = (await phone.Http.GetAsync("/api/shop/catalog", phone.Access)).Body;
        Assert.Contains(catalog.EnumerateArray(), i => i.GetProperty("sku").GetString() == "back_waves" && i.GetProperty("owned").GetBoolean());
        Assert.Equal(rows, await LedgerRowsAsync(old.UserId));
        var me = (await phone.Http.GetAsync("/api/me", phone.Access)).Body;
        Assert.Equal((provider == "google", provider == "apple"), (me.GetProperty("links").GetProperty("google").GetBoolean(), me.GetProperty("links").GetProperty("apple").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, me.GetProperty("deletion").ValueKind);
        // As duas sessões valem: a do aparelho antigo não caiu.
        Assert.Equal("200", (await old.RefreshAsync()).Code());
        Assert.Equal("200", (await phone.RefreshAsync()).Code());
    }

    [Fact]
    public async Task ACC_07_DoD_simultaneous_requests_with_one_profile_make_one_linked_account_and_one_bonus()
    {
        for (var round = 0; round < 4; round++)
        {
            var player = NewPlayer();
            var (a, b) = (await _app.GuestAsync(), await _app.GuestAsync());
            var ledger = await _db.ScalarAsync("SELECT count(*) FROM chip_ledger WHERE reason = 'signup_grant'");
            var links = Task.WhenAll(a.LinkAsync(FakeStores.GoogleProof(player)), b.LinkAsync(FakeStores.GoogleProof(player)));
            var entries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => a.Http.StoreAsync(FakeStores.GoogleProof(player), Accounts.NewDevice())));

            Assert.All(entries, r => Assert.Equal("200", r.Code()));
            var owner = Assert.Single(entries.Select(r => r.Body.GetProperty("userId").GetString()).Distinct());
            Assert.All(await links, r => Assert.Contains(r.Code(), new[] { "200", "409 LINK_CONFLICT" }));
            Assert.Equal(1, await LinksAsync(owner!));
            Assert.InRange(await _db.ScalarAsync("SELECT count(*) FROM chip_ledger WHERE reason = 'signup_grant'") - ledger, 0, 1);
        }
        // Dois perfis para a mesma conta ao mesmo tempo: só um fica.
        var p = await _app.GuestAsync();
        var two = await Task.WhenAll(p.LinkAsync(FakeStores.GoogleProof(NewPlayer())), p.LinkAsync(FakeStores.GoogleProof(NewPlayer())));
        Assert.Equal(["200", "409 ALREADY_LINKED"], two.Select(r => r.Code()).Order());
        Assert.Equal(1, await LinksAsync(p.UserId));
    }

    // ------------------------------------------------------------------ conflito e troca

    [Fact]
    public async Task ACC_08_conflict_shows_both_and_the_switch_never_adds_balances()
    {
        var player = NewPlayer();
        var saved = await _app.StoreAsync(player);
        await _db.SetBalanceAsync(saved.UserId, 5_400);
        var phone = await _app.GuestAsync(); // 2.000 do aparelho
        Task<long> Rows() => _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id IN ('{saved.UserId}', '{phone.UserId}')");
        var rows = await Rows();

        var c = await phone.LinkAsync(FakeStores.GoogleProof(player));
        Assert.Equal("409 LINK_CONFLICT", c.Code());
        Assert.Equal((5_400, 2_000, false), (c.Body.GetProperty("saved").GetProperty("balance").GetInt32(), c.Body.GetProperty("current").GetProperty("balance").GetInt32(),
            c.Body.GetProperty("current").GetProperty("linked").GetBoolean()));
        Assert.DoesNotContain(saved.UserId, c.Body.GetRawText());
        var ticket = c.Body.GetProperty("ticket").GetString()!;
        Task<(HttpStatusCode Status, JsonElement Body)> Switch(Phone p, string t, string? refresh = null) =>
            p.Http.PostAsync("/api/auth/switch", new { ticket = t, refreshToken = refresh ?? p.Refresh }, p.Access);

        // De outra conta, com outro texto, ou só com o JWT: recusado, e o ticket continua valendo.
        var stranger = await _app.GuestAsync();
        Assert.Equal("401 INVALID_TICKET", (await Switch(stranger, ticket)).Code());
        Assert.Equal("401 INVALID_TICKET", (await Switch(phone, "k_" + new string('A', 43))).Code());
        Assert.Equal("401 INVALID_REFRESH", (await Switch(phone, ticket, stranger.Refresh)).Code()); // ACC-13

        // Em mesa (escrow no banco): SEATED, e o ticket vale depois de sair.
        var buyIn = await _app.Services.GetRequiredService<Matchmaker>().JoinAsync(new JoinRequest(new MatchmakingPlayer(phone.UserId, "Ana", "d", "10.0.0.1"), "rookie", 400));
        Assert.Equal(JoinStatus.Seated, buyIn.Status);
        Assert.Equal("409 SEATED", (await Switch(phone, ticket)).Code());
        await _app.Services.GetRequiredService<Matchmaker>().LeaveAsync(phone.UserId);
        for (var i = 0; i < 100 && await _db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE user_id = '{phone.UserId}'") > 0; i++) await Task.Delay(20);
        rows += 2; // o buy-in e o cash-out acima

        var ok = await Switch(phone, ticket);
        Assert.Equal("200", ok.Code());
        Assert.Equal(["userId", "accessToken", "accessExpiresAt", "refreshToken"], ok.Body.EnumerateObject().Select(x => x.Name));
        Assert.Equal(saved.UserId, ok.Body.GetProperty("userId").GetString());
        Assert.Equal("401 INVALID_REFRESH", (await phone.RefreshAsync()).Code()); // a sessão deste aparelho na conta deixada acabou
        Assert.Equal("401 INVALID_REFRESH", (await Switch(phone, ticket)).Code());
        Assert.Equal((5_400, 2_000), (await BalanceAsync(saved.UserId), await BalanceAsync(phone.UserId)));
        Assert.Equal(rows, await Rows());
        Assert.Equal("200", (await saved.RefreshAsync()).Code());      // e a outra sessão da conta salva segue
    }

    [Fact]
    public async Task ACC_08_the_switch_is_refused_when_the_saved_account_changed()
    {
        var player = NewPlayer();
        var saved = await _app.StoreAsync(player);
        var phone = await _app.GuestAsync();
        async Task<string> TicketAsync() => (await phone.LinkAsync(FakeStores.GoogleProof(player))).Body.GetProperty("ticket").GetString()!;
        Task<(HttpStatusCode Status, JsonElement Body)> Switch(string t) => phone.Http.PostAsync("/api/auth/switch", new { ticket = t, refreshToken = phone.Refresh }, phone.Access);

        var ticket = await TicketAsync();
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{saved.UserId}'");
        Assert.Equal("403 ACCOUNT_BANNED", (await Switch(ticket)).Code());
        var c = await phone.LinkAsync(FakeStores.GoogleProof(player));
        Assert.Equal("403 ACCOUNT_BANNED", c.Code());
        Assert.False(c.Body.TryGetProperty("saved", out _)); // sem dados dela
        Assert.Equal("403 ACCOUNT_BANNED", (await phone.Http.StoreAsync(FakeStores.GoogleProof(player), Accounts.NewDevice())).Code());
        await fx.SuperuserAsync($"UPDATE users SET status = 'active' WHERE id = '{saved.UserId}'");

        ticket = await TicketAsync();
        await fx.SuperuserAsync($"DELETE FROM auth_identities WHERE user_id = '{saved.UserId}' AND provider = 'google'");
        Assert.Equal("401 INVALID_TICKET", (await Switch(ticket)).Code());
        Assert.Equal("200", (await phone.RefreshAsync()).Code()); // nada mudou na conta em uso
    }

    [Fact]
    public async Task ACC_09_no_second_bonus_with_a_used_device_or_a_used_profile()
    {
        var player = NewPlayer();
        var first = await _app.StoreAsync(player);
        Assert.True(first.Created);
        Assert.Equal(2_000, await BalanceAsync(first.UserId));
        // Aparelho usado, perfil novo.
        var second = await _app.StoreAsync(NewPlayer(), first.DeviceId);
        Assert.True(second.Created);
        Assert.Equal((0L, 0L), (await BalanceAsync(second.UserId), await LedgerRowsAsync(second.UserId)));
        // Perfil usado (por vínculo), aparelho novo: o vínculo saiu à mão, e a marca do perfil fica.
        var guest = await _app.GuestAsync();
        var linked = NewPlayer();
        Assert.Equal("200", (await guest.LinkAsync(FakeStores.GoogleProof(linked))).Code());
        await fx.SuperuserAsync($"DELETE FROM auth_identities WHERE user_id = '{guest.UserId}' AND provider = 'google'");
        var third = await _app.StoreAsync(linked);
        Assert.True(third.Created);
        Assert.Equal(0, await BalanceAsync(third.UserId));
    }

    // ------------------------------------------------------------------ sessões e aparelhos

    [Fact]
    public async Task ACC_10_accounts_that_share_a_device_never_share_a_table()
    {
        // Duas contas criadas no mesmo aparelho; a 1ª é recuperada em outro.
        var player = NewPlayer();
        var a = await _app.StoreAsync(player);
        var b = await _app.GuestAsync(a.DeviceId);
        var aElsewhere = await _app.StoreAsync(player);
        // Duas contas de aparelhos diferentes, usadas no mesmo.
        var other = NewPlayer();
        await _app.StoreAsync(other);
        var otherHere = await _app.StoreAsync(other, aElsewhere.DeviceId);

        MatchmakingPlayer Player(Phone p)
        {
            var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(p.Access);
            string Claim(string type) => jwt.Claims.Single(c => c.Type == type).Value;
            return new MatchmakingPlayer(p.UserId, "Nome", Claim(HubClaims.DeviceHash), null, Claim(HubClaims.SignupDeviceHash));
        }
        Assert.Equal(a.UserId, aElsewhere.UserId);
        Assert.NotEqual(Player(aElsewhere).DeviceHash, Player(b).DeviceHash);
        Assert.True(Player(aElsewhere).SharesDeviceWith(Player(b)));
        Assert.True(Player(aElsewhere).SharesDeviceWith(Player(otherHere)));
        Assert.False(Player(b).SharesDeviceWith(Player(await _app.GuestAsync())));

        await using var h = new MatchmakerHarness(seed: 9);
        var seats = new List<string>();
        foreach (var p in new[] { aElsewhere, b, otherHere })
        {
            h.User(p.UserId);
            var r = await h.JoinAsync(Player(p));
            Assert.Equal(JoinStatus.Seated, r.Status);
            seats.Add(r.Seat!.TableId);
        }
        Assert.NotEqual(seats[0], seats[1]);
        Assert.NotEqual(seats[0], seats[2]);
    }

    [Fact]
    public async Task ACC_11_the_sixth_device_ends_the_least_used_session_only()
    {
        var player = NewPlayer();
        var phones = new List<Phone>();
        for (var i = 0; i < 5; i++) phones.Add(await _app.StoreAsync(player));
        // O 1º foi usado por último: quem sai é o 2º.
        phones[0] = Accounts.PhoneOf(phones[0].Http, phones[0].DeviceId, (await phones[0].RefreshAsync()).Body);
        var sixth = await _app.StoreAsync(player);

        Assert.Equal("401 INVALID_REFRESH", (await phones[1].RefreshAsync()).Code());
        Assert.Equal("401 INVALID_REFRESH", (await phones[1].RefreshAsync()).Code()); // e insistir não derruba as outras
        foreach (var p in new[] { phones[0], phones[2], phones[3], phones[4], sixth }) Assert.Equal("200", (await p.RefreshAsync()).Code());

        // Entrar de novo no mesmo aparelho encerra a sessão anterior dele, e só ela.
        var again = await _app.StoreAsync(player, sixth.DeviceId);
        Assert.Equal(5, await _db.ScalarAsync($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{again.UserId}' AND revoked_at IS NULL"));
    }

    [Fact]
    public async Task ACC_12_no_store_id_code_token_secret_or_signature_in_the_database_or_the_logs()
    {
        var player = NewPlayer();
        var apple = FakeStores.AppleProof(player);
        var google = FakeStores.GoogleProof(player);
        var code = (string)google.GetType().GetProperty("authCode")!.GetValue(google)!;
        var device = Accounts.NewDevice();
        var http = _app.CreateClient();
        Assert.Equal("200", (await http.StoreAsync(google, device)).Code());
        Assert.Equal("200", (await http.StoreAsync(apple, Accounts.NewDevice(), "apple")).Code());
        Assert.Equal("401 INVALID_PROOF", (await http.StoreAsync(google, device)).Code());
        _app.Stores.Override = _ => FakeStores.Json(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""");
        Assert.Equal("503 PROVIDER_UNAVAILABLE", (await http.StoreAsync(FakeStores.GoogleProof(player), device)).Code());

        string[] secrets = [player, FakeStores.TeamPlayerId(player), code, "token-" + player, FakeStores.WebClientSecret, (string)apple["signature"], (string)apple["salt"], device];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(_app.Logs, l => l.Contains(secret, StringComparison.Ordinal));
            foreach (var table in new[] { "users", "auth_identities", "refresh_tokens", "signup_marks", "chip_ledger" })
                Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM {table} t WHERE position('{secret}' IN t::text) > 0"));
        }
        Assert.Contains(_app.Logs, l => l.Contains("invalid_client", StringComparison.Ordinal)); // o log vê a nossa credencial recusada
    }

    [Fact]
    public async Task ACC_13_the_jwt_alone_links_nothing_and_does_not_even_reach_the_store()
    {
        var (p, other) = (await _app.GuestAsync(), await _app.GuestAsync());
        foreach (var refresh in new[] { other.Refresh, "lixo", new string('A', 43) })
            Assert.Equal("401 INVALID_REFRESH", (await (p with { Refresh = refresh }).LinkAsync(FakeStores.GoogleProof(NewPlayer()))).Code());
        Assert.Empty(_app.Stores.Requests);
        Assert.Equal(0, await LinksAsync(p.UserId));
        // O refresh apresentado não rotaciona.
        Assert.Equal("200", (await p.LinkAsync(FakeStores.GoogleProof(NewPlayer()))).Code());
        Assert.Equal("200", (await p.RefreshAsync()).Code());
    }
}
