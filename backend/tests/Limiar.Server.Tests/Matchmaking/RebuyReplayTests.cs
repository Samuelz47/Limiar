using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// Regressão do SEC-T8-01 e do SEC-T8-02 (revisão Security M2-T8, <c>docs/reviews/m2-t8-security-review.md</c>, Apêndice A),
/// LED-01/INV-02. A idempotência da recompra vale para a operação inteira: repetir a chave devolve o desfecho gravado sem
/// débito novo e sem mandar a recompra à mesa; a chave fica presa a (usuário, mesa, assento, valor). Toda mesa é conferida
/// contra ledger e escrow a cada fim de mão (<c>INV-02-LEDGER</c>); o harness falha qualquer teste que deixe violação.
/// </summary>
public sealed class RebuyReplayTests
{
    /// <summary>Recompras que a mesa aplicou no assento (os bots da mesa também recompram, 02 §6).</summary>
    private static int Rebought(MatchmakerHarness h, SeatAssignment seat) =>
        h.Sink.Updates.Where(u => u.TableId == seat.TableId).SelectMany(u => u.Events).OfType<PlayerRebought>().Count(r => r.Seat == seat.Seat);

    private static int LedgerFor(MatchmakerHarness h, string userId) => h.Wallet.Ledger.Count(l => l.Account == "user:" + userId);

    /// <summary>Apêndice A, teste a: antes, a 2ª recompra com "cmd-1" era aplicada sem débito (stack 600, escrow 500).</summary>
    [Fact]
    public async Task SEC_T8_01_a_repeated_rebuy_key_returns_the_recorded_outcome_without_a_second_rebuy()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);

        var r1 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"));
        await h.SettleAsync();
        var r2 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"));
        await h.SettleAsync();

        Assert.True(r1.Ok);
        Assert.True(r2.Ok); // mesmo desfecho da 1ª vez
        Assert.Equal(1, Rebought(h, seat));
        Assert.Equal(500, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 500, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(2, LedgerFor(h, "a")); // buy-in + 1 recompra
        Assert.Equal(0, h.Table(seat.TableId).Actor.ConservationViolations);

        // Saída: o cash-out bate com o escrow (antes falhava e deixava o escrow órfão, SEC-T8-03) e o usuário pode voltar.
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Equal(500, Assert.Single(h.Listener.Unseated).CashOut);
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(h.User("a", null, null), 400)).Status);
    }

    /// <summary>Apêndice A, teste b: antes, depois de uma mão a saída creditava +100 fichas do nada (100100 ≠ 100000).</summary>
    [Fact]
    public async Task SEC_T8_01_b_a_repeated_rebuy_key_followed_by_a_hand_mints_nothing()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"));
        await h.SettleAsync();
        await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"));
        await h.SettleAsync();

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });
        await h.SettleAsync();
        Assert.Equal(h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack, (await h.Escrow.FindByUserAsync("a"))!.Stack);

        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        await h.SettleAsync();
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
    }

    /// <summary>
    /// A mesa recusa depois do débito (a mão começou entre a pré-checagem e a recompra): o estorno grava a recusa na chave e
    /// a repetição devolve essa recusa, sem débito e sem ir à mesa.
    /// </summary>
    [Fact]
    public async Task Same_key_after_a_table_refusal_and_revert_returns_the_refusal_without_a_debit()
    {
        HookedWallet? hooked = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => hooked = new HookedWallet(w));
        var seat = await SeatMidHandAsync(h, "a");
        var actor = h.Table(seat.TableId).Actor;
        hooked!.BeforeTopUp = async request =>
        {
            if (request.IdempotencyKey != Cmd.RebuyKey("a", "cmd-x")) return;
            // Depois da pré-checagem e antes da recompra: deixa a mão acabar e a próxima começar com "a" nela.
            while (!actor.Current.State.InHand(seat.Seat) || actor.Current.State.Phase != TablePhase.InHand)
            {
                h.Clock.AdvanceTo(h.Clock.NextDueMs!.Value);
                await actor.InvokeAsync(_ => 0);
            }
        };
        var balance = await h.Wallet.GetBalanceAsync("a");

        var r1 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-x"));
        await h.SettleAsync();
        Assert.Equal(ErrorCodes.WrongPhase, r1.ErrorCode);
        var key = Cmd.RebuyKey("a", "cmd-x");
        Assert.Equal([key, "revert:" + key],
            h.Wallet.Ledger.Where(l => l.IdempotencyKey.EndsWith(key, StringComparison.Ordinal)).Select(l => l.IdempotencyKey));
        Assert.Equal(balance, await h.Wallet.GetBalanceAsync("a"));

        hooked.BeforeTopUp = null;
        var ledger = h.Wallet.Ledger.Count;
        var r2 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-x"));
        await h.SettleAsync();
        Assert.Equal(ErrorCodes.WrongPhase, r2.ErrorCode);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(0, Rebought(h, seat));
        Assert.Equal(balance, await h.Wallet.GetBalanceAsync("a"));
    }

    /// <summary>
    /// O cenário do SEC-T8-01 com a M4-T18: a chave foi recusada e estornada e é reenviada quando a recompra valeria. Antes,
    /// a chave continuava "Ok" e a mesa aplicava a recompra sem débito.
    /// </summary>
    [Fact]
    public async Task Reused_key_of_a_reverted_rebuy_is_refused_even_when_a_rebuy_would_be_valid_now()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        // A 1ª vez (recusada pela mesa e estornada), como o Matchmaker grava com a chave do usuário.
        var first = new TopUpRequest(seat.TableId, seat.Seat, 100, Cmd.RebuyKey("a", "cmd-z"));
        Assert.True((await h.Wallet.TopUpAsync(first)).Ok);
        Assert.True((await h.Wallet.RevertTopUpAsync(first, ErrorCodes.WrongPhase)).Ok);
        var ledger = h.Wallet.Ledger.Count;

        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-z"));
        await h.SettleAsync();

        Assert.Equal(ErrorCodes.WrongPhase, replay.ErrorCode);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(0, Rebought(h, seat));
        Assert.Equal(400, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(400, (await h.Escrow.FindByUserAsync("a"))!.Stack);

        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-novo"))).Ok); // chave nova: recompra normal
        await h.SettleAsync();
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Fact]
    public async Task Same_key_with_another_amount_is_invalid_amount_and_changes_nothing()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"))).Ok);
        await h.SettleAsync();
        var ledger = h.Wallet.Ledger.Count;

        var other = await h.Matchmaker.RebuyAsync("a", 50, Cmd.Id("cmd-1"));
        await h.SettleAsync();

        Assert.Equal(ErrorCodes.InvalidAmount, other.ErrorCode);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(1, Rebought(h, seat));
        Assert.Equal(500, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>A repetição devolve o desfecho gravado mesmo que a mesa, agora, recusasse a recompra (mão em curso).</summary>
    [Fact]
    public async Task Replay_of_an_applied_rebuy_is_ok_even_after_the_table_changed_phase()
    {
        await using var h = new MatchmakerHarness();
        var seat = await SeatMidHandAsync(h, "a");
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"))).Ok); // fora da mão em curso: vale
        await h.SettleAsync();
        var actor = h.Table(seat.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State is { Phase: TablePhase.InHand } s && s.InHand(seat.Seat));
        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-2"))).ErrorCode);
        var ledger = h.Wallet.Ledger.Count;

        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-1"));

        Assert.True(replay.Ok);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(1, Rebought(h, seat));
    }

    /// <summary>
    /// Mesmo padrão no buy-in: repetir a chave de um buy-in já feito (e já devolvido) no mesmo assento da mesma mesa não
    /// senta de novo. Antes, a carteira devolvia "Ok" sem débito e a mesa recebia o <c>SitDown</c> (fichas sem débito).
    /// </summary>
    [Fact]
    public async Task Repeated_buy_in_key_never_seats_again()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var b = await h.SeatAsync("b", buyIn: 1000); // mantém a mesa viva: a volta cai no mesmo assento
        var player = h.User("a");
        var first = await h.Matchmaker.JoinAsync(new JoinRequest(player, "rookie", 400, "j-1"));
        await h.SettleAsync();
        Assert.Equal((JoinStatus.Seated, b.TableId), (first.Status, first.Seat!.TableId));
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Null(h.StateOf(b.TableId).Seats[first.Seat.Seat]);
        var ledger = h.Wallet.Ledger.Count;

        var replay = await h.Matchmaker.JoinAsync(new JoinRequest(player, "rookie", 400, "j-1"));
        await h.SettleAsync();

        Assert.Equal((JoinStatus.Rejected, ErrorCodes.AlreadySeated), (replay.Status, replay.ErrorCode));
        Assert.Null(h.StateOf(b.TableId).Seats[first.Seat.Seat]);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.False(h.Registry.TryGetSeat("a", out _));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(player, 400)).Status); // sem chave repetida: entra
    }

    /// <summary>
    /// SEC-T8-02: recompra aplicada na mesa sem passar pela carteira. A INV-02 da mesa não vê nada (é autorreferente); a
    /// <c>INV-02-LEDGER</c> do Matchmaker acusa no fim da mão, antes de gravar o escrow (P-160): o escrow fica sem as 100.
    /// <para>
    /// Desde a M4-T19 não há caminho de produção para isso (<c>SubmitAsync</c> recusa <c>Rebuy</c> e só o Matchmaker
    /// chama <c>RebuyAsync</c>, depois do débito; ver <c>RebuyOnlyThroughMatchmakerTests</c>). O teste injeta o bug
    /// chamando <c>RebuyAsync</c> direto, sem débito, para manter o detector coberto.
    /// </para>
    /// </summary>
    [Fact]
    public async Task INV_02_ledger_flags_chips_the_table_has_but_the_ledger_never_debited()
    {
        await using var h = new MatchmakerHarness { ExpectLedgerViolations = true };
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        var actor = h.Table(seat.TableId).Actor;
        Assert.True((await actor.RebuyAsync(seat.Seat, seat.PlayerId, 100)).Ok); // bug injetado: sem débito
        await h.SettleAsync();

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);

        Assert.Equal(0, actor.ConservationViolations);
        Assert.True((await actor.ReadCashAsync()).Conserved);
        Assert.Equal(1, h.Matchmaker.LedgerViolations);
        var escrow = (await h.Escrow.FindByUserAsync("a"))!;
        Assert.Equal((0L, 400L), (escrow.HandNumber, escrow.Stack)); // a mão da divergência não foi gravada (P-160)
    }

    /// <summary>Mesa com mão em curso (humano "b" + bots) e <paramref name="user"/> sentado no meio dela (fora da mão).</summary>
    private static async Task<SeatAssignment> SeatMidHandAsync(MatchmakerHarness h, string user)
    {
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false; // a mão fica parada até o relógio andar
        var seat = await h.SeatAsync(user, buyIn: 400);
        Assert.Equal(b.TableId, seat.TableId);
        Assert.False(actor.Current.State.InHand(seat.Seat));
        return seat;
    }

    /// <summary>Carteira que deixa o teste agir no meio de uma recompra (entre a pré-checagem e o débito).</summary>
    private sealed class HookedWallet(IWalletService inner) : IWalletService
    {
        public Func<TopUpRequest, Task>? BeforeTopUp { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
        {
            if (BeforeTopUp is { } hook) await hook(request);
            return await inner.TopUpAsync(request, ct);
        }
    }
}
