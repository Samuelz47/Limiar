using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Verificação do Security, pós-merge de #93, #96, #97, #98 e #99 (P-111,
/// <c>docs/reviews/m4-lote-t4-t9-t11-t15-t25-security-review.md</c>). Como na revisão do #89, cada teste
/// <b>documenta o comportamento atual</b> de um finding e deve ser <b>invertido</b> pela correção (o ticket diz como).
/// </summary>
public sealed class PostMergeLote2SecurityVerificationTests
{
    // ------------------------------------------------------------------ SEC-M4L2-01 (#97)

    /// <summary>
    /// SEC-M4L2-01: o <c>WalletAsync</c> do Matchmaker (M4-T25) tira a marca de replay de um resultado que veio depois de
    /// uma tentativa que lançou ("é o efeito da própria tentativa"). Isso só vale se a chave era nova antes da 1ª tentativa.
    /// A chave do buy-in humano leva o <c>commandId</c> do cliente (<c>buyin:{mesa}:{assento}:{commandId}</c>), que o
    /// cliente pode repetir. Controle: repetir a chave sem falha é recusado (guarda do SEC-T8-01). Defeito: com uma falha
    /// transitória <b>antes</b> do commit (pool esgotado, timeout de conexão), a 2ª tentativa devolve o replay da operação
    /// antiga, a marca some e o jogador senta com 600 fichas sem débito e sem escrow (regra de ouro 6).
    /// Correção: o teste passa a exigir a recusa (ver o ticket do SEC-M4L2-01).
    /// </summary>
    [Fact]
    public async Task SEC_M4L2_01_buy_in_key_replay_after_a_transient_failure_seats_without_debit()
    {
        var flaky = new FlakyBuyIn(keySuffix: ":K", throwOnCall: 3);
        await using var h = new MatchmakerHarness(wrapWallet: flaky.Wrap) { ExpectLedgerViolations = true };
        var b = h.User("b");
        var a = h.User("a");
        var table = (await h.JoinAsync(b, 600)).Seat!.TableId; // segura a mesa viva (sem bots: o relógio não anda)

        var first = await JoinWithKeyAsync(h, a, "K");
        Assert.Equal(JoinStatus.Seated, first.Status);
        Assert.Equal(table, first.Seat!.TableId);
        var seat = first.Seat.Seat;
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));

        // Controle: a mesma chave, mesma mesa e mesmo assento, sem falha → replay recusado, nada muda.
        var control = await JoinWithKeyAsync(h, a, "K");
        Assert.NotEqual(JoinStatus.Seated, control.Status);
        Assert.Equal(2, flaky.Calls);

        // Ataque: a mesma repetição, com a 1ª tentativa lançando antes de chegar ao ledger.
        var attack = await JoinWithKeyAsync(h, a, "K");
        Assert.Equal(1, flaky.Thrown);
        Assert.Equal(4, flaky.Calls); // a que lançou + a repetição dentro do laço, que voltou como replay

        // DEFEITO (inverter com a correção): sentou sem débito, sem escrow, com 600 fichas na mesa.
        Assert.Equal(JoinStatus.Seated, attack.Status);
        Assert.Equal((table, seat), (attack.Seat!.TableId, attack.Seat.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Null(await h.Escrow.GetAsync(table, seat));
        Assert.Equal(600, h.StateOf(table).Seats[seat]!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem); // o ledger não vê as 600 da mesa: fichas que não existem
    }

    private static async Task<JoinResult> JoinWithKeyAsync(MatchmakerHarness h, MatchmakingPlayer player, string key)
    {
        var r = await h.Matchmaker.JoinAsync(new JoinRequest(player, "rookie", 600, key));
        await h.SettleAsync();
        return r;
    }

    /// <summary>Carteira cujo buy-in com a chave terminada em <c>keySuffix</c> lança na chamada número <c>throwOnCall</c>.</summary>
    internal sealed class FlakyBuyIn(string keySuffix, int throwOnCall)
    {
        private int _calls;
        private int _thrown;

        public string KeySuffix { get; } = keySuffix;
        public int ThrowOnCall { get; } = throwOnCall;
        public int Calls => Volatile.Read(ref _calls);
        public int Thrown => Volatile.Read(ref _thrown);

        public IWalletService Wrap(IWalletService inner) => new Wallet(inner, this);

        private sealed class Wallet(IWalletService inner, FlakyBuyIn owner) : IWalletService
        {
            public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
            {
                if (request.IdempotencyKey.EndsWith(owner.KeySuffix, StringComparison.Ordinal)
                    && Interlocked.Increment(ref owner._calls) == owner.ThrowOnCall)
                {
                    Interlocked.Increment(ref owner._thrown);
                    throw new TimeoutException("simulado: pool do PostgreSQL esgotado, antes de qualquer SQL");
                }
                return inner.BuyInAsync(request, ct);
            }

            public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
            public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
            public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
            public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
            public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
                inner.RevertTopUpAsync(original, refusalCode, ct);
            public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
            public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
            public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        }
    }

    // ------------------------------------------------------------------ SEC-M4L2-02 (#98)

    /// <summary>
    /// SEC-M4L2-02: <c>04</c> A2.1 diz que "é bot" <b>nunca</b> sai do servidor. O <c>playersOnline</c> de
    /// <c>GET /api/rooms</c> conta só humanos sentados. Um jogador sozinho no tier, numa mesa completada com bots, lê
    /// <c>playersOnline = 1</c> e vê 4 assentos ocupados: sabe que os 3 oponentes são bots. Com mais gente, a diferença
    /// da contagem quando um oponente sai diz se ele era humano. Correção: contar assentos ocupados (humanos + bots), e o
    /// teste passa a exigir <c>playersOnline</c> igual aos assentos ocupados do tier.
    /// </summary>
    [Fact]
    public async Task SEC_M4L2_02_rooms_online_count_includes_bots_and_does_not_reveal_them()
    {
        await using var host = new AppHost();
        var a = await host.ConnectAsync("a", autoPlay: false);
        Assert.True((await a.JoinAsync()).Ok);
        await host.SettleAsync();
        await host.RunUntilAsync(() => host.Table.Bots >= 3); // 03 §2.2: bots completam a mesa depois de 10 s

        var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", host.Token("a"));
        var rooms = await http.GetFromJsonAsync<JsonElement>("/api/rooms");
        var online = rooms.EnumerateArray().Single(r => r.GetProperty("tier").GetString() == host.Table.Tier)
            .GetProperty("playersOnline").GetInt32();
        var occupied = host.Table.Seats.Count(s => s is not null);

        // CORRIGIDO (P-116): playersOnline conta assentos ocupados (humanos + bots), sem separar quem é bot.
        Assert.Equal(occupied, online);
        Assert.True(occupied >= 4, $"mesa com {occupied} assentos ocupados");
        Assert.Equal(occupied - 1, host.Table.Bots);
    }
}

/// <summary>
/// SEC-M4L2-03: <c>04</c> A4 pede rate limit de 30/min/usuário em rewards e shop. Só <c>/api/auth/*</c> tem
/// (<c>RequireRateLimiting</c>). Prova pela API real com PostgreSQL: 40 pedidos seguidos do mesmo usuário no catálogo (que
/// escreve no banco a cada chamada: <c>GrantDefaultsAsync</c>) passam todos, e nenhum endpoint da loja, do equipar ou
/// das recompensas carrega política de rate limit. Correção: o teste passa a exigir o 429 a partir do 31º.
/// </summary>
public sealed class PostMergeLote2RateLimitVerificationTests(AuthDatabase db) : IClassFixture<AuthDatabase>
{
    [Fact]
    public async Task SEC_M4L2_03_shop_and_rewards_routes_are_rate_limited_30_per_minute()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var http = app.CreateClient();
        var res = await http.PostAsJsonAsync("/api/auth/guest",
            new { deviceId = "dev-" + Guid.NewGuid().ToString("N"), platform = "android", appVersion = "1.0.0" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 40; i++)
            codes.Add((await http.GetAsync("/api/shop/catalog")).StatusCode);

        // CORRIGIDO (P-117): 30 passam e o 31º em diante recebe 429.
        Assert.Equal(30, codes.Count(c => c == HttpStatusCode.OK));
        Assert.Equal(10, codes.Count(c => c == HttpStatusCode.TooManyRequests));

        var limited = app.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } p && (p.StartsWith("/api/shop", StringComparison.Ordinal)
                || p.StartsWith("/api/cosmetics", StringComparison.Ordinal) || p.StartsWith("/api/rewards", StringComparison.Ordinal)))
            .ToList();
        Assert.Equal(5, limited.Count); // catalog, purchase, equip, rewards/status, rewards/daily-login/claim
        Assert.All(limited, e => Assert.NotNull(e.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()));
    }
}

/// <summary>SEC-M4L2-01 com a carteira PostgreSQL real (mesma prova do teste em memória; o ledger devolve o replay marcado).</summary>
[Collection("pg")]
public sealed class PostMergeLote2PgVerificationTests(Limiar.Server.Tests.Persistence.PgContainerFixture pg)
{
    [Fact]
    public async Task SEC_M4L2_01_pg_buy_in_key_replay_after_a_transient_failure_seats_without_debit()
    {
        await using var db = await pg.CreateAsync();
        var flaky = new PostMergeLote2SecurityVerificationTests.FlakyBuyIn(keySuffix: ":K", throwOnCall: 3);
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: flaky.Wrap) { ExpectLedgerViolations = true };
        var a = h.User(Guid.NewGuid().ToString());
        var b = h.User(Guid.NewGuid().ToString());
        var table = (await h.JoinAsync(b, 600)).Seat!.TableId;

        var first = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "K"));
        await h.SettleAsync();
        var seat = first.Seat!.Seat;
        Assert.Equal(table, first.Seat.TableId);
        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();
        var granted = await db.GrantedAsync();
        Assert.Equal(granted, await db.ChipsInSystemAsync());

        var control = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "K"));
        await h.SettleAsync();
        Assert.NotEqual(JoinStatus.Seated, control.Status);

        var attack = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "K"));
        await h.SettleAsync();
        Assert.Equal(1, flaky.Thrown);

        // DEFEITO (inverter com a correção): sentou sem débito e sem escrow no banco.
        Assert.Equal(JoinStatus.Seated, attack.Status);
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Null(await db.Escrow.GetAsync(table, seat));
        Assert.Equal(600, h.StateOf(table).Seats[seat]!.Stack);
        Assert.Equal(granted, await db.ChipsInSystemAsync()); // as 600 da mesa não estão em lugar nenhum do ledger
    }
}
