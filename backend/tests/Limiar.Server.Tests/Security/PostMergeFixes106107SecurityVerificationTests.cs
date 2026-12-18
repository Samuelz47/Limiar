using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Verificação do Security, pós-merge de #107 (<c>fix/buyin-replay-apos-falha</c>, D-068) e #106
/// (<c>fix/rate-limit-rest-e-online</c>, D-070); P-133, <c>docs/reviews/m4-fixes-106-107-security-review.md</c>.
/// Os <c>SEC_M4L2_01/02/03</c> invertidos já provam os casos centrais. Estes cobrem o que eles não cobrem: o estorno do
/// buy-in incerto também sem resposta (quarentena), o replay incerto de uma chave de outra conta, os usos que sobraram do
/// strip do <c>Replayed</c> na recompra, e a partição do rate limit por usuário (depois da autenticação, balde comum).
/// </summary>
public sealed class PostMergeFixes106107SecurityVerificationTests
{
    /// <summary>
    /// #107, o pior caso do incerto: o buy-in gravou e a resposta se perdeu, e o estorno <c>revert:</c> também fica sem
    /// resposta nas tentativas do laço. O jogador não senta; o assento fica em quarentena (ninguém senta nele enquanto o
    /// escrow existe); fora do laço, o estorno paga com a mesma chave. Σ fichas igual em todos os momentos.
    /// </summary>
    [Fact]
    public async Task SEC_FX_uncertain_buy_in_whose_revert_also_fails_is_quarantined_and_paid_back_out_of_the_loop()
    {
        var buyIn = new Fault(k => k.EndsWith(":L", StringComparison.Ordinal), [1], afterCommit: true);
        var revert = new Fault(k => k.StartsWith("revert:buyin:", StringComparison.Ordinal), [.. Enumerable.Range(1, Matchmaker.WalletAttempts)]);
        await using var h = new MatchmakerHarness(wrapWallet: w => new FaultWallet(w) { BuyIn = buyIn, CashOut = revert });
        h.HumansPlay = false;
        var a = h.User("a");
        var table = (await h.JoinAsync(h.User("b"), 600)).Seat!.TableId;

        var lost = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "L"));
        await h.SettleAsync();

        Assert.Equal(JoinStatus.Rejected, lost.Status);
        Assert.Equal(ErrorCodes.ServerDraining, lost.ErrorCode);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(Matchmaker.WalletAttempts, revert.Calls);
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        Assert.False(h.Registry.TryGetSeat("a", out _));
        var escrow = await h.Escrow.FindByUserAsync("a"); // o débito desta vez ainda está no escrow
        Assert.NotNull(escrow);
        Assert.Equal(600, escrow.Stack);
        Assert.Null(h.StateOf(table).Seats[escrow.Seat]); // a mesa nunca sentou "a"
        Assert.Equal(h.Granted, h.ChipsInSystem);

        // O assento em quarentena não é oferecido: "c" senta na mesma mesa, noutro assento.
        var c = await h.JoinAsync(h.User("c"), 600);
        Assert.Equal(JoinStatus.Seated, c.Status);
        Assert.Equal(table, c.Seat!.TableId);
        Assert.NotEqual(escrow.Seat, c.Seat.Seat);

        // Fora do laço: a 1ª repetição paga com a mesma chave revert:.
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 60_000);
        Assert.Equal(Matchmaker.WalletAttempts + 1, revert.Calls);
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);

        var again = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "L2"));
        await h.SettleAsync();
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        h.AssertSeatInvariants();
    }

    /// <summary>
    /// #107: o replay que volta depois de uma tentativa que lançou é incerto mesmo quando não é <c>Ok</c> (a chave é de
    /// outra conta: o ledger devolve <c>INVALID_AMOUNT</c> marcado como replay). O Matchmaker estorna por garantia; sem
    /// escrow, o estorno volta <c>NOT_SEATED</c> e nada muda (SEC-FX-01: só conta no <c>UncertainBuyIns</c>).
    /// </summary>
    [Fact]
    public async Task SEC_FX_uncertain_replay_of_another_accounts_key_moves_nothing()
    {
        var buyIn = new Fault(k => k.EndsWith(":K", StringComparison.Ordinal), [2]);
        await using var h = new MatchmakerHarness(wrapWallet: w => new FaultWallet(w) { BuyIn = buyIn });
        h.HumansPlay = false;
        var a = h.User("a");
        var d = h.User("d");
        var table = (await h.JoinAsync(h.User("b"), 600)).Seat!.TableId;

        var first = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600, "K"));
        await h.SettleAsync();
        var seat = first.Seat!.Seat;
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();

        // "d" cai no mesmo assento com a mesma chave; a 1ª tentativa lança, a 2ª volta como replay da operação de "a".
        var other = await h.Matchmaker.JoinAsync(new JoinRequest(d, "rookie", 600, "K"));
        await h.SettleAsync();

        Assert.Equal(3, buyIn.Calls);
        Assert.Equal(1, buyIn.Thrown);
        Assert.Equal(JoinStatus.Rejected, other.Status);
        Assert.Equal(1, h.Matchmaker.UncertainBuyIns);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Null(h.StateOf(table).Seats[seat]);
        Assert.Null(await h.Escrow.GetAsync(table, seat));
        Assert.False(h.Registry.TryGetSeat("d", out _));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("d"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        h.AssertSeatInvariants();
    }

    /// <summary>
    /// #107, uso que sobrou do strip: recompra com a chave de uma recompra antiga e uma falha transitória pronta para
    /// acontecer. O <c>FindTopUpAsync</c> acha o desfecho gravado <b>antes</b> de qualquer tentativa: a carteira nem é
    /// chamada de novo, a mesa não recebe outra recompra e nenhuma ficha é criada.
    /// </summary>
    [Fact]
    public async Task SEC_FX_rebuy_with_an_old_key_never_reaches_the_retry_loop()
    {
        var topUp = new Fault(k => k == Cmd.RebuyKey("a", "R"), [2, 3]);
        await using var h = new MatchmakerHarness(wrapWallet: w => new FaultWallet(w) { TopUp = topUp });
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);

        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("R"))).Ok);
        await h.SettleAsync();
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("R"))).Ok); // desfecho gravado
        await h.SettleAsync();

        Assert.Equal(1, topUp.Calls);
        Assert.Equal(0, topUp.Thrown);
        Assert.Equal(1, Rebought(h, seat));
        Assert.Equal(500, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 500, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// #107, o caso para o qual o strip existe: recompra com chave nova, o débito grava e a resposta se perde. A 2ª
    /// tentativa volta como replay da própria tentativa; o strip a trata como sucesso e a mesa aplica a recompra uma vez.
    /// Débito único, stack e escrow iguais.
    /// </summary>
    [Fact]
    public async Task SEC_FX_lost_rebuy_commit_is_applied_exactly_once()
    {
        var topUp = new Fault(k => k == Cmd.RebuyKey("a", "S"), [1], afterCommit: true);
        await using var h = new MatchmakerHarness(wrapWallet: w => new FaultWallet(w) { TopUp = topUp });
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);

        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("S"))).Ok);
        await h.SettleAsync();

        Assert.Equal(2, topUp.Calls);
        Assert.Equal(1, topUp.Thrown);
        Assert.Equal(1, Rebought(h, seat));
        Assert.Equal(500, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 500, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    private static int Rebought(MatchmakerHarness h, SeatAssignment seat) =>
        h.Sink.Updates.Where(u => u.TableId == seat.TableId).SelectMany(u => u.Events).OfType<PlayerRebought>().Count(r => r.Seat == seat.Seat);

    /// <summary>Falha injetada nas chamadas cuja chave casa com <c>match</c>, nos números de chamada dados (1 = a 1ª que casa).</summary>
    internal sealed class Fault(Func<string, bool> match, int[] failOnCalls, bool afterCommit = false)
    {
        private int _calls;
        private int _thrown;

        public int Calls => Volatile.Read(ref _calls);
        public int Thrown => Volatile.Read(ref _thrown);

        public async ValueTask<WalletResult> RunAsync(string key, Func<ValueTask<WalletResult>> op)
        {
            if (!match(key)) return await op();
            var n = Interlocked.Increment(ref _calls);
            if (Array.IndexOf(failOnCalls, n) < 0) return await op();
            Interlocked.Increment(ref _thrown);
            if (!afterCommit) throw new TimeoutException("simulado: falha antes do commit");
            await op();
            throw new TimeoutException("simulado: commit gravado, resposta perdida");
        }
    }

    internal sealed class FaultWallet(IWalletService inner) : IWalletService
    {
        public Fault? BuyIn { get; init; }
        public Fault? TopUp { get; init; }
        public Fault? CashOut { get; init; }

        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) =>
            BuyIn is { } f ? f.RunAsync(request.IdempotencyKey, () => inner.BuyInAsync(request, ct)) : inner.BuyInAsync(request, ct);

        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) =>
            TopUp is { } f ? f.RunAsync(request.IdempotencyKey, () => inner.TopUpAsync(request, ct)) : inner.TopUpAsync(request, ct);

        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            CashOut is { } f ? f.RunAsync(request.IdempotencyKey, () => inner.CashOutAsync(request, ct)) : inner.CashOutAsync(request, ct);

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }
}

/// <summary>
/// #106 (<c>04</c> A4, P-117): a política <c>user-api</c> é por <c>sub</c>, roda depois da autenticação e é um balde só
/// para loja, cosméticos e recompensas. O <c>SEC_M4L2_03</c> invertido prova o 429 com um usuário só; este prova que o
/// balde de um usuário não afeta outro, que o 429 sai com o corpo <c>RATE_LIMITED</c> de <c>03</c> §3.7, e que pedido sem
/// JWT leva 401 e não consome balde nenhum (não há balde comum de anônimos para esgotar).
/// </summary>
public sealed class PostMergeFixes106RateLimitVerificationTests(AuthDatabase db) : IClassFixture<AuthDatabase>
{
    [Fact]
    public async Task SEC_FX_user_api_limit_is_per_user_shared_across_routes_and_after_authentication()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var a = await LoginAsync(app);
        var b = await LoginAsync(app);
        var anonymous = app.CreateClient();

        // Sem JWT: 401 sempre, nunca 429 (o limitador vem depois da autorização).
        for (var i = 0; i < 35; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/shop/catalog")).StatusCode);

        // "a" gasta os 30 do minuto em três rotas diferentes (o balde é um só por usuário).
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/shop/catalog")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/rewards/status")).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests,
                (await a.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "inexistente" })).StatusCode);
        }
        var limited = await a.PostAsync("/api/rewards/daily-login/claim", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        var error = (await limited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error");
        Assert.Equal("RATE_LIMITED", error.GetProperty("code").GetString());

        // O balde de "a" não é o de "b".
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/api/shop/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/api/rewards/status")).StatusCode);
    }

    private static async Task<HttpClient> LoginAsync(RewardsApp app)
    {
        var http = app.CreateClient();
        var res = await http.PostAsJsonAsync("/api/auth/guest",
            new { deviceId = "dev-" + Guid.NewGuid().ToString("N"), platform = "android", appVersion = "1.0.0" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return http;
    }
}
