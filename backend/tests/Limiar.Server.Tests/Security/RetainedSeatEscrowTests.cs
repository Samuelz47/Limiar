using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// <c>fix/assento-retido-escrow</c> (P-146, SEC-R112-01; SEC-R117-04; P-165): o escrow de um assento retido por recompra
/// incerta acompanha a mesa por delta, na mesma instrução do fim de mão das outras cadeiras, também quando a gravação do
/// fim de mão falha (com ou sem commit); e o escrow de quem saiu no meio da mão guarda o que a mesa deve até o cash-out.
/// Em todos: Σ carteiras + bancas + escrow = concedido a cada ponto parado (o que o crash recovery pagaria).
/// </summary>
public sealed class RetainedSeatEscrowTests(ITestOutputHelper output)
{
    /// <summary>
    /// A gravação do fim de uma mão falha com o assento retido: <paramref name="committed"/> = gravou sem resposta (as 3
    /// tentativas lançam), ou não gravou. O Matchmaker não sabe qual; o espelho do escrow guarda as duas mãos-base e a
    /// próxima mão casa só a do banco. O escrow do retido fica sempre na mesma mão das outras cadeiras (SEC-R117-04) e
    /// com o débito incerto (+100), e Σ = concedido logo depois da falha e depois da mão seguinte.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_hand_persist_with_a_retained_seat_keeps_every_seat_on_the_same_hand(bool committed)
    {
        FlakyRebuyWallet? flaky = null;
        FlakyEscrow? escrow = null;
        await using var h = new MatchmakerHarness(
            wrapWallet: w => flaky = new FlakyRebuyWallet(w), wrapEscrow: e => escrow = new FlakyEscrow(e));
        h.HumansPlay = false;
        var b = await h.SeatAsync("b", buyIn: 1000);
        var a = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(b.TableId, a.TableId);
        var t = a.TableId;
        flaky!.Sabotage(Cmd.RebuyKey("a", "f"), commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("f"))).ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);

        // A 1ª mão que terminar falha ao gravar.
        escrow!.FailNext(commit: committed);
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => escrow.FailedHand is { } f && LastHand(h, t) >= f);
        await h.SettleAsync();
        var failed = escrow.FailedHand!.Value;
        AssertSameHand(h, t, committed ? failed : failed - 1);
        Assert.Equal(committed ? LastStack(h, t, a.Seat, failed) + 100 : 500, (await h.Escrow.GetAsync(t, a.Seat))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);

        // A mão seguinte grava as duas mesas-base possíveis; só a do banco casa.
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("b").Result is { } e && e.HandNumber > failed);
        await h.SettleAsync();
        var hand = (await h.Escrow.FindByUserAsync("b"))!.HandNumber;
        AssertSameHand(h, t, hand);
        Assert.Equal(LastStack(h, t, a.Seat, hand) + 100, (await h.Escrow.GetAsync(t, a.Seat))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        output.WriteLine($"falhou a mão {failed} (commit {committed}); escrow na mão {hand}");

        // A carteira volta: o estorno tira o débito do escrow e o assento é solto, sem gravação à parte.
        flaky.RevertThrows = 0;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        await h.SettleAsync();
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
    }

    /// <summary>
    /// P-165: quem sai no meio da mão tem stack 0 no <c>PotsAwarded</c> (forfeit). Com o cash-out em quarentena (carteira
    /// sem resposta), o fim da mão gravava esse 0 no escrow dele, e a repetição do cash-out passava do escrow
    /// (<c>INVALID_AMOUNT</c>, gatilho 3: o jogador perdia o que a mesa devia). Agora o fim da mão grava o que a mesa deve
    /// a ele, e a repetição paga sem recusa.
    /// </summary>
    [Fact]
    public async Task Quarantined_mid_hand_leaver_keeps_what_the_table_owes_in_the_escrow()
    {
        Review117SecurityTests.ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w));
        var b = await h.SeatAsync("b", buyIn: 1000);
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand && actor.Current.State.InHand(a.Seat));
        h.HumansPlay = false;
        var hand = actor.Current.State.HandNumber;

        // O cash-out de "a" fica sem resposta até o fim desta mão estar gravado no escrow.
        wallet!.CashOut = r => r.IdempotencyKey.StartsWith($"cashout:{t}:{a.Seat}:", StringComparison.Ordinal)
                               && h.Escrow.GetAsync(t, a.Seat).Result is { } e && e.HandNumber < hand
            ? throw new TimeoutException("carteira sem resposta (teste)")
            : null;
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        var (_, _, cashOut) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == "a");

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        await h.SettleAsync();
        output.WriteLine($"mão {hand}; cash-out {cashOut}");

        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
        Assert.Null(await h.Escrow.GetAsync(t, a.Seat));
        Assert.Equal(MatchmakerHarness.Balance - 400 + cashOut, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(b.TableId, t);
    }

    // ------------------------------------------------------------------ apoio

    private static long LastHand(MatchmakerHarness h, string t) =>
        h.Sink.Updates.Where(u => u.TableId == t).SelectMany(u => u.Events).OfType<HandStarted>().Select(e => e.HandNumber).DefaultIfEmpty().Max();

    /// <summary>Stack do assento no <c>PotsAwarded</c> da mão <paramref name="hand"/>.</summary>
    private static long LastStack(MatchmakerHarness h, string t, int seat, long hand)
    {
        var stacks = h.Sink.Updates.Where(u => u.TableId == t)
            .SelectMany(u => u.Events.Select(e => (u.State.HandNumber, Event: e)))
            .Where(x => x.Event is PotsAwarded && x.HandNumber == hand).Select(x => (PotsAwarded)x.Event).Last();
        return stacks.Stacks.Single(s => s.Seat == seat).Amount;
    }

    private static void AssertSameHand(MatchmakerHarness h, string t, long hand)
    {
        var entries = h.Escrow.ListAsync().Result.Where(e => e.TableId == t).ToList();
        Assert.True(entries.Count >= 2);
        Assert.All(entries, e => Assert.Equal(hand, e.HandNumber));
    }

    /// <summary>Escrow cuja gravação de um fim de mão falha nas 3 tentativas (com ou sem commit, como uma resposta perdida).</summary>
    internal sealed class FlakyEscrow(IEscrowStore inner) : IEscrowStore
    {
        private bool _failNext;
        private bool _commit;

        public long? FailedHand { get; private set; }

        public void FailNext(bool commit)
        {
            _commit = commit;
            _failNext = true;
        }

        public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => inner.GetAsync(tableId, seat, ct);
        public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inner.FindByUserAsync(userId, ct);
        public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => inner.IsTableIdUsedAsync(tableId, ct);

        public async ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default)
        {
            if (_failNext)
            {
                _failNext = false;
                FailedHand = handNumber;
            }
            if (handNumber != FailedHand)
                return await inner.PersistHandAsync(tableId, handNumber, stacks, ct);
            if (_commit)
                await inner.PersistHandAsync(tableId, handNumber, stacks, ct);
            throw new TimeoutException("banco sem resposta no fim da mão (teste)");
        }
    }
}
