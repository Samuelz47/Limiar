using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Limiar.Contracts;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Pré-checagem do release (04 A6, D-224): o que os itens "logs sem token nem valor do cliente" (P-14, SEC-H46-02), "/admin só pela
/// rede interna" (P-652) e o "estorno pendente" em memória (P-141) têm de provar no repositório.
/// </summary>
[Collection("pg")]
public sealed class PreReleaseLogAndAdminTests(PgContainerFixture pg)
{
    /// <summary>Marcador hostil: quebra de linha e caracteres que o <c>HubLog.ClientValue</c> não deixa passar.</summary>
    private const string Marker = "MARCADOR do cliente\r\ncrit: falso[4401]";

    /// <summary>
    /// P-14 / SEC-H46-02: com o <c>Program</c>, o ambiente Production e os filtros de log de produção, nenhum texto mandado pelo cliente em
    /// comando do hub chega ao log, nem na mensagem nem na exceção inteira que o 4107/4108 grava. Com o banco no ar e fora do ar: sem banco,
    /// os métodos do hub lançam de verdade.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P_14_client_text_never_reaches_the_production_log(bool databaseUp)
    {
        await using var db = await pg.CreateAsync();
        await using var app = new ProductionApp(databaseUp ? db.ConnectionString : ProductionApp.NoDatabase);
        var user = databaseUp ? await db.NewUserAsync(5_000) : Guid.NewGuid().ToString();
        var token = "";

        object?[] payloads =
        [
            new { commandId = Guid.NewGuid(), tier = Marker, buyIn = 1000 },
            new { commandId = Guid.NewGuid(), tier = "rookie", buyIn = 1000, extra = Marker },
            new { commandId = Marker, tier = Marker, buyIn = Marker },
            new { commandId = Guid.NewGuid(), tableId = Marker, handId = Guid.NewGuid(), turnId = 1, action = "Raise", amount = 10, decision = "Hit", slot = 1 },
            new { commandId = Guid.NewGuid(), tableId = Marker, handId = Marker, turnId = 1, action = Marker, decision = Marker, slot = Marker },
            Marker, null,
            new { commandId = Guid.NewGuid(), tier = "rookie", buyIn = 1000 },
            new { commandId = Guid.NewGuid(), tableId = Marker },
            new { commandId = Guid.NewGuid(), tableId = Marker, amount = 100 },
            new { tableId = Marker },
        ];
        foreach (var method in new[] { "JoinMatchmaking", "CancelMatchmaking", "LeaveTable", "Rebuy", "ChooseReveal", "PlaceBet", "HitOrStay", "Resync", "SyncClock", Marker })
        {
            // Uma conexão por método: mensagens demais fora do contrato fecham a conexão (NonCommandMessageGuard).
            (var hub, token) = await app.ConnectAsync(user);
            foreach (var payload in payloads)
            {
                try { await hub.InvokeAsync<object>(method, payload); }
                catch (HubException) { }
                await Task.Delay(110); // abaixo do rate limit: a recusa por limite esconderia o caminho
            }
            Assert.Equal(HubConnectionState.Connected, hub.State);
        }

        Assert.DoesNotContain(app.Lines, l => l.Contains("MARCADOR", StringComparison.Ordinal));
        Assert.DoesNotContain(app.Lines, l => l.Contains(token, StringComparison.Ordinal) || l.Contains("access_token", StringComparison.Ordinal));
        Assert.Contains(app.Lines, l => l.Contains("sha256:", StringComparison.Ordinal)); // controle: o 4101 saiu, com o tableId saneado
        if (!databaseUp) Assert.Contains(app.Lines, l => l.Contains(" 4107 ", StringComparison.Ordinal)); // controle: houve exceção de verdade
    }

    /// <summary>O mesmo no REST: segredos e texto do cliente, com o banco no ar e fora do ar (500 com a exceção no log do Kestrel).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A6_rest_secrets_and_client_text_never_reach_the_production_log(bool databaseUp)
    {
        await using var db = await pg.CreateAsync();
        await using var app = new ProductionApp(databaseUp ? db.ConnectionString : ProductionApp.NoDatabase);
        using var http = app.CreateClient();
        const string Secret = "MARCADOR-segredo-0123456789-0123456789-abcdefgh";
        var token = app.Token(Guid.NewGuid().ToString());
        (string Path, object Body)[] posts =
        [
            ("/api/auth/guest", new { deviceId = Secret, platform = "android", appVersion = "1.0.0" }),
            ("/api/auth/guest", new { deviceId = Secret, platform = Marker, appVersion = Marker }),
            ("/api/auth/refresh", new { refreshToken = Secret }),
            ("/api/auth/store/google", new { proof = Secret, serverAuthCode = Secret, refreshToken = Secret }),
            ("/api/me/delete", new { refreshToken = Secret }),
            ("/api/purchases/intents", new { store = "google", sku = Secret, ageCleared = true }),
            ("/api/purchases/confirm", new { store = "google", purchaseToken = Secret }),
            ("/api/ads/session", new { slot = 1, extra = Secret }),
            ("/api/shop/purchase", new { sku = Secret }),
        ];
        foreach (var (path, body) in posts)
            foreach (var bearer in new[] { token, Secret })
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                try { (await http.SendAsync(req)).Dispose(); }
                catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { } // o TestServer relança a exceção do pedido
            }
        try { (await http.GetAsync("/api/ads/admob/ssv?user_id=" + Secret + "&custom_data=" + Secret + "&signature=" + Secret + "&key_id=1")).Dispose(); }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { }

        Assert.DoesNotContain(app.Lines, l => l.Contains("MARCADOR", StringComparison.Ordinal));
        Assert.DoesNotContain(app.Lines, l => l.Contains(token, StringComparison.Ordinal));
    }

    /// <summary>
    /// P-690 (SEC-PRE-03): um container vizinho na rede da borda (o do site, 10.89.10.11) não alcança o <c>/admin</c>, nem dizendo no
    /// <c>X-Forwarded-For</c> que é local: só o proxy conhecido é ouvido. O próprio proxy, sem o cabeçalho, também fica de fora.
    /// </summary>
    [Theory]
    [InlineData("10.89.10.11", null)]
    [InlineData("10.89.10.11", "127.0.0.1")]
    [InlineData("10.89.10.11", "::1")]
    [InlineData("10.89.10.2", null)]
    public async Task P_690_a_neighbour_container_on_the_edge_network_does_not_reach_admin(string ip, string? forwarded)
    {
        await using var host = new AppHost(
            settings: new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies:0"] = "10.89.10.2" }, remoteIp: IPAddress.Parse(ip));
        using var http = host.CreateClient();
        if (forwarded is not null) http.DefaultRequestHeaders.Add("X-Forwarded-For", forwarded);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin/integrity")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/admin/drain", null)).StatusCode);
        Assert.False(host.Matchmaker.IsDraining);
    }

    /// <summary>
    /// P-141: o processo morre com o estorno pendente só em memória. O crash recovery devolve o débito junto do escrow, a repetição do mesmo
    /// comando nunca responde "aplicada", não debita de novo, e nenhuma ficha aparece nem some.
    /// </summary>
    [Fact]
    public async Task P_141_the_pending_revert_lost_in_a_crash_never_becomes_applied_nor_moves_chips()
    {
        await using var db = await pg.CreateAsync();
        var a = Guid.NewGuid().ToString();
        string key;
        long granted;
        FlakyRebuyWallet? flaky = null;
        await using (var h = new MatchmakerHarness(pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w)))
        {
            h.HumansPlay = false;
            await h.SeatAsync(a, buyIn: 400);
            granted = await db.GrantedAsync();
            key = Cmd.RebuyKey(a, "k");
            flaky!.Sabotage(key, commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);
            Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
            await h.SettleAsync();
            Assert.Equal(1, h.Matchmaker.RetainedSeats);
        }

        await db.Ledger.RecoverEscrowAsync();
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(granted, await db.ChipsInSystemAsync());

        await using var after = new MatchmakerHarness(pg: db);
        after.HumansPlay = false;
        Assert.Equal(ErrorCodes.NotSeated, (await after.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
        Assert.Equal(JoinStatus.Seated, (await after.JoinAsync(new MatchmakingPlayer(a, "Jogador", null, null), buyIn: 400)).Status);
        Assert.Equal(ErrorCodes.InvalidAmount, (await after.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
        await after.SettleAsync();
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key = '{key}'"));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary><c>Program</c> em Production com os filtros do <c>appsettings.json</c>; guarda a linha inteira, com a exceção.</summary>
    private sealed class ProductionApp(string connectionString) : WebApplicationFactory<Program>
    {
        public const string NoDatabase = "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=2";
        private const string JwtKey = "pre-release-test-key-pre-release-test-key-01";
        private readonly FullLineProvider _logs = new();
        private readonly List<HubConnection> _hubs = [];

        public IReadOnlyList<string> Lines => [.. _logs.Lines];

        protected override void ConfigureWebHost(IWebHostBuilder b)
        {
            b.UseEnvironment("Production");
            b.UseSetting("Jwt:Key", JwtKey);
            b.UseSetting("PlayerDirectory:Secret", "pre-release-player-directory-secret-0001");
            b.UseSetting("ConnectionStrings:Limiar", connectionString);
            b.UseSetting("Persistence:RecoverEscrowOnStartup", "false");
            b.UseSetting("Persistence:EnforceProductionProfile", "false"); // banco fictício ou superusuário do contêiner (P-97)
            b.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
            b.ConfigureLogging(l => l.AddProvider(_logs));
        }

        public string Token(string userId) =>
            new DevTokenIssuer(Options.Create(new JwtOptions { Key = JwtKey }), TimeProvider.System).Issue(userId, "Jogador").AccessToken;

        public async Task<(HubConnection Hub, string Token)> ConnectAsync(string userId)
        {
            var token = Token(userId);
            var hub = new HubConnectionBuilder().WithUrl(new Uri(Server.BaseAddress, $"{TableHub.Path}?access_token={token}&pv=1"), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = async (ctx, ct) => await Server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct);
            }).Build();
            _hubs.Add(hub);
            await hub.StartAsync();
            return (hub, token);
        }

        public override async ValueTask DisposeAsync()
        {
            foreach (var h in _hubs) await h.DisposeAsync();
            await base.DisposeAsync();
        }
    }

    private sealed class FullLineProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Lines);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
                lines.Enqueue($"{level} {category} {id.Id} {format(state, ex)} {ex}");
        }
    }
}
