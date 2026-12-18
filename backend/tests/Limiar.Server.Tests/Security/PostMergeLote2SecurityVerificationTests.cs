using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Contracts;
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
/// Os <c>SEC_M4L2_01_*</c> já provam a correção (<c>fix/buyin-replay-apos-falha</c>, D-068) e ficam como regressão.
/// </summary>
public sealed class PostMergeLote2SecurityVerificationTests
{
    // ------------------------------------------------------------------ SEC-M4L2-01 (#97) — corrigido (D-068)

    /// <summary>
    /// SEC-M4L2-01: o <c>WalletAsync</c> do Matchmaker (M4-T25) tirava a marca de replay de um resultado que veio depois de
    /// uma tentativa que lançou ("é o efeito da própria tentativa"). Isso só vale se a chave era nova antes da 1ª tentativa,
    /// e a do buy-in humano leva o <c>commandId</c> do cliente (<c>buyin:{mesa}:{assento}:{commandId}</c>). Na revisão, este
    /// teste provava o defeito: com uma falha transitória <b>antes</b> do commit, a repetição de um <c>commandId</c> antigo
    /// sentava com 600 fichas sem débito e sem escrow. Correção (<c>fix/buyin-replay-apos-falha</c>, D-068): no buy-in, o
    /// replay depois de uma tentativa que lançou é <b>incerto</b>; ninguém senta, o estorno <c>revert:</c> não acha escrow
    /// (<c>NOT_SEATED</c>) e o pedido é recusado. Saldo, escrow e Σ fichas ficam iguais.
    /// </summary>
    [Fact]
    public async Task SEC_M4L2_01_buy_in_key_replay_after_a_transient_failure_is_refused_and_does_not_seat()
    {
        var flaky = FlakyBuyIn.ForKeySuffix(":K", throwOnCall: 3);
        await using var h = new MatchmakerHarness(wrapWallet: flaky.Wrap);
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
        Assert.Equal(JoinStatus.Rejected, control.Status);
        Assert.Equal(2, flaky.Calls);
        Assert.Equal(0, h.Matchmaker.UncertainBuyIns);

        // Ataque: a mesma repetição, com a 1ª tentativa lançando antes de chegar ao ledger.
        var attack = await JoinWithKeyAsync(h, a, "K");
        Assert.Equal(1, flaky.Thrown);
        Assert.Equal(4, flaky.Calls); // a que lançou + a repetição dentro do laço, que voltou como replay

        // Corrigido: incerto → recusa; ninguém sentou, nada foi debitado nem creditado.
        Assert.Equal(JoinStatus.Rejected, attack.Status);
        Assert.Equal(ErrorCodes.ServerDraining, attack.ErrorCode);
        Assert.Null(attack.Seat);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Null(await h.Escrow.GetAsync(table, seat));
        Assert.Null(h.StateOf(table).Seats[seat]);
        Assert.False(h.Registry.TryGetSeat("a", out _));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats); // o estorno respondeu NOT_SEATED: o assento ficou livre

        // O assento não ficou preso: "a" senta com uma chave nova, no mesmo assento, com débito.
        var again = await JoinWithKeyAsync(h, a, "K2");
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.Equal((table, seat), (again.Seat!.TableId, again.Seat.Seat));
        Assert.Equal(MatchmakerHarness.Balance - 600, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        h.AssertSeatInvariants();
    }

    /// <summary>
    /// SEC-M4L2-01, o outro lado do incerto: o buy-in <b>gravou</b> e a resposta se perdeu (a 1ª tentativa lança depois do
    /// commit). A repetição volta como replay da própria tentativa. Antes da correção, sentava (strip); agora não senta: o
    /// estorno <c>revert:</c> acha o escrow desta vez e devolve as 600 à carteira, e o pedido é recusado. O jogador pede de
    /// novo (o cliente manda outro <c>commandId</c>).
    /// </summary>
    [Fact]
    public async Task SEC_M4L2_01_lost_buy_in_commit_is_reverted_and_the_player_does_not_sit()
    {
        var flaky = FlakyBuyIn.ForKeySuffix(":L", throwOnCall: 1, afterCommit: true);
        await using var h = new MatchmakerHarness(wrapWallet: flaky.Wrap);
        var b = h.User("b");
        var a = h.User("a");
        var table = (await h.JoinAsync(b, 600)).Seat!.TableId;

        var lost = await JoinWithKeyAsync(h, a, "L");
        Assert.Equal(1, flaky.Thrown);
        Assert.Equal(2, flaky.Calls); // a que gravou e lançou + a repetição, que voltou como replay dela mesma

        Assert.Equal(JoinStatus.Rejected, lost.Status);
        Assert.Equal(ErrorCodes.ServerDraining, lost.ErrorCode);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a")); // débito estornado
        Assert.Equal(1, h.StateOf(table).Seats.Count(s => s is not null)); // só "b"
        Assert.False(h.Registry.TryGetSeat("a", out _));
        Assert.Equal(600, h.Escrow.TotalStack); // só o escrow de "b"
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Contains(h.Log.Entries, e => e.Message.Contains("SEC-M4L2-01"));

        var again = await JoinWithKeyAsync(h, a, "L2");
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.Equal(MatchmakerHarness.Balance - 600, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        h.AssertSeatInvariants();
    }

    /// <summary>
    /// SEC-M4L2-01 no bot (a correção vale para todo buy-in): o buy-in do bot grava e a resposta se perde. O bot não senta;
    /// o estorno devolve o valor à banca. Σ fichas igual, nenhuma violação da <c>INV-02-LEDGER</c>.
    /// </summary>
    [Fact]
    public async Task SEC_M4L2_01_lost_bot_buy_in_commit_is_reverted_and_the_bot_does_not_sit()
    {
        var flaky = new FlakyBuyIn(r => r.IdempotencyKey.StartsWith("botbuyin:", StringComparison.Ordinal), throwOnCall: 1, afterCommit: true);
        await using var h = new MatchmakerHarness(wrapWallet: flaky.Wrap);
        h.HumansPlay = false;
        var a = h.User("a");
        var table = (await h.JoinAsync(a, 600)).Seat!.TableId;

        await h.AdvanceAsync(Matchmaker.BotFillDelayMs + 1);
        await h.SettleAsync();

        Assert.Equal(1, flaky.Thrown);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        // Nenhum assento da mesa sem escrow: o bot do buy-in estornado não sentou.
        var state = h.StateOf(table);
        for (var seat = 0; seat < state.Seats.Length; seat++)
            if (state.Seats[seat] is not null)
                Assert.NotNull(await h.Escrow.GetAsync(table, seat));
        Assert.Equal(h.Escrow.TotalStack, state.Seats.Where(s => s is not null).Sum(s => s!.Stack));
        h.AssertSeatInvariants();
    }

    private static async Task<JoinResult> JoinWithKeyAsync(MatchmakerHarness h, MatchmakingPlayer player, string key)
    {
        var r = await h.Matchmaker.JoinAsync(new JoinRequest(player, "rookie", 600, key));
        await h.SettleAsync();
        return r;
    }

    /// <summary>
    /// Carteira cujo buy-in que casa com <c>match</c> lança na chamada número <c>throwOnCall</c> (contando só as que casam):
    /// antes do commit (pool esgotado, timeout de conexão) ou, com <c>afterCommit</c>, depois dele (resposta perdida).
    /// </summary>
    internal sealed class FlakyBuyIn(Func<BuyInRequest, bool> match, int throwOnCall, bool afterCommit = false)
    {
        private int _calls;
        private int _thrown;

        public static FlakyBuyIn ForKeySuffix(string keySuffix, int throwOnCall, bool afterCommit = false) =>
            new(r => r.IdempotencyKey.EndsWith(keySuffix, StringComparison.Ordinal), throwOnCall, afterCommit);

        public int Calls => Volatile.Read(ref _calls);
        public int Thrown => Volatile.Read(ref _thrown);
        private Func<BuyInRequest, bool> Match { get; } = match;
        private int ThrowOnCall { get; } = throwOnCall;
        private bool AfterCommit { get; } = afterCommit;

        public IWalletService Wrap(IWalletService inner) => new Wallet(inner, this);

        private sealed class Wallet(IWalletService inner, FlakyBuyIn owner) : IWalletService
        {
            public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
            {
                if (!owner.Match(request) || Interlocked.Increment(ref owner._calls) != owner.ThrowOnCall)
                    return await inner.BuyInAsync(request, ct);
                Interlocked.Increment(ref owner._thrown);
                if (!owner.AfterCommit)
                    throw new TimeoutException("simulado: pool do PostgreSQL esgotado, antes de qualquer SQL");
                var committed = await inner.BuyInAsync(request, ct);
                Assert.True(committed.Ok);
                throw new TimeoutException("simulado: commit gravado, resposta perdida");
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

/// <summary>
/// SEC-M4L2-01 com a carteira PostgreSQL real (mesma prova dos testes em memória; o ledger devolve o replay marcado).
/// Corrigido (D-068): a repetição incerta é recusada sem sentar, e o commit com a resposta perdida volta pelo estorno.
/// </summary>
[Collection("pg")]
public sealed class PostMergeLote2PgVerificationTests(Limiar.Server.Tests.Persistence.PgContainerFixture pg)
{
    [Fact]
    public async Task SEC_M4L2_01_pg_buy_in_key_replay_after_a_transient_failure_is_refused_and_does_not_seat()
    {
        await using var db = await pg.CreateAsync();
        var flaky = PostMergeLote2SecurityVerificationTests.FlakyBuyIn.ForKeySuffix(":K", throwOnCall: 3);
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: flaky.Wrap);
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
        Assert.Equal(JoinStatus.Rejected, control.Status);

        var attack = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "K"));
        await h.SettleAsync();
        Assert.Equal(1, flaky.Thrown);

        // Corrigido: recusado, sem débito, sem escrow e sem fichas na mesa.
        Assert.Equal(JoinStatus.Rejected, attack.Status);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Null(await db.Escrow.GetAsync(table, seat));
        Assert.Null(h.StateOf(table).Seats[seat]);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(granted, await db.ChipsInSystemAsync());
        // O estorno não achou escrow (NOT_SEATED): nada gravado com a chave revert:.
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM wallet_operations WHERE idempotency_key = 'revert:buyin:{table}:{seat}:K'"));
    }

    [Fact]
    public async Task SEC_M4L2_01_pg_lost_buy_in_commit_is_reverted_and_the_player_does_not_sit()
    {
        await using var db = await pg.CreateAsync();
        var flaky = PostMergeLote2SecurityVerificationTests.FlakyBuyIn.ForKeySuffix(":L", throwOnCall: 1, afterCommit: true);
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: flaky.Wrap);
        var a = h.User(Guid.NewGuid().ToString());
        var b = h.User(Guid.NewGuid().ToString());
        var table = (await h.JoinAsync(b, 600)).Seat!.TableId;
        var granted = await db.GrantedAsync();

        var lost = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "L"));
        await h.SettleAsync();
        Assert.Equal(1, flaky.Thrown);

        Assert.Equal(JoinStatus.Rejected, lost.Status);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId)); // débito estornado
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{table}'")); // só "b"
        Assert.Equal(1, h.StateOf(table).Seats.Count(s => s is not null));
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(granted, await db.ChipsInSystemAsync());
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM wallet_operations WHERE idempotency_key LIKE 'revert:buyin:%:L'"));

        var again = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "L2"));
        await h.SettleAsync();
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.Equal(MatchmakerHarness.Balance - 600, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }
}
