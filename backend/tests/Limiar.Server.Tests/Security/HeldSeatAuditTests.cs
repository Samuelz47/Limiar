using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// SEC-M4L2-07 (P-119, D-167): a mesa com assento em quarentena continua auditada nos dois lados da <c>INV-02-LEDGER</c>, e o
/// assento parado por mais de 5 min vira alerta. A quarentena que termina com outro código sai da mesa e do contador:
/// <c>INV02_R5_*</c> (<see cref="Inv02ReactionTests"/>).
/// </summary>
public sealed class HeldSeatAuditTests
{
    /// <summary>Escrow que, ligado, grava <see cref="Skew"/> fichas a mais num assento em cada fim de mão (bug injetado).</summary>
    private sealed class SkewedEscrow(IEscrowStore inner) : IEscrowStore
    {
        public (int Seat, long Amount)? Skew { get; set; }

        public ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default) =>
            inner.PersistHandAsync(tableId, handNumber,
                Skew is { } s ? [.. stacks.Select(x => x.Seat == s.Seat ? x with { Stack = x.Stack + s.Amount } : x)] : stacks, ct);

        public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => inner.GetAsync(tableId, seat, ct);
        public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inner.FindByUserAsync(userId, ct);
        public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => inner.IsTableIdUsedAsync(tableId, ct);
    }

    private sealed record Rig(MatchmakerHarness H, SkewedEscrow Escrow, string Table, int SeatA, Action WalletBack);

    /// <summary>Três humanos; "c" sai entre mãos com a carteira sem resposta: quarentena até <c>WalletBack</c>.</summary>
    private static async Task<Rig> QuarantinedAsync(bool violations)
    {
        Review117SecurityTests.ReviewWallet? wallet = null;
        SkewedEscrow? escrow = null;
        var h = new MatchmakerHarness(wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w),
            wrapEscrow: e => escrow = new SkewedEscrow(e)) { ExpectLedgerViolations = violations, HumansPlay = false };
        var a = await h.SeatAsync("a", buyIn: 1000);
        await h.SeatAsync("b", buyIn: 1000);
        var c = await h.SeatAsync("c", buyIn: 400);
        var down = true;
        wallet!.CashOut = r => down && r.IdempotencyKey.StartsWith($"cashout:{c.TableId}:{c.Seat}:", StringComparison.Ordinal)
            ? throw new TimeoutException("carteira sem resposta (teste)")
            : null;
        Assert.True((await h.Matchmaker.LeaveAsync("c")).Ok);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        h.HumansPlay = true;
        return new Rig(h, escrow!, a.TableId, a.Seat, () => down = false);
    }

    private static int Hands(MatchmakerHarness h) =>
        h.Sink.Updates.SelectMany(u => u.Events).OfType<PotsAwarded>().Count();

    /// <summary>Antes, o lado do escrow ficava adiado enquanto houvesse quarentena, e esta divergência passava sem alarme.</summary>
    [Fact]
    public async Task SEC_M4L2_07_escrow_divergence_is_caught_with_a_seat_in_quarantine()
    {
        var rig = await QuarantinedAsync(violations: true);
        await using var h = rig.H;
        rig.Escrow.Skew = (rig.SeatA, 50);

        await h.AdvanceUntilAsync(() => Hands(h) == 1);
        await h.SettleAsync();

        Assert.Equal(1, h.Matchmaker.QuarantinedSeats); // a quarentena ainda não terminou
        Assert.Equal((1L, 1L), (h.Matchmaker.LedgerViolations, h.Matchmaker.SuspendedTables));
    }

    /// <summary>Sem divergência, a conferência com quarentena não dá falso positivo, antes, durante e depois do pagamento.</summary>
    [Fact]
    public async Task SEC_M4L2_07_healthy_table_with_a_quarantined_seat_is_audited_without_false_positive()
    {
        var rig = await QuarantinedAsync(violations: false);
        await using var h = rig.H;
        await h.AdvanceUntilAsync(() => Hands(h) >= 3);
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        rig.WalletBack();
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        var hands = Hands(h);
        await h.AdvanceUntilAsync(() => Hands(h) >= hands + 2);
        await h.SettleAsync();
        Assert.Equal((0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.SuspendedTables));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("c"));
    }

    [Fact]
    public async Task SEC_M4L2_07_quarantine_that_lasts_too_long_is_counted_once()
    {
        var rig = await QuarantinedAsync(violations: false);
        await using var h = rig.H;
        await h.AdvanceAsync(Matchmaker.HeldSeatAlertMs - 1_000);
        Assert.Equal(0, h.Matchmaker.LongHeldSeats);
        await h.AdvanceAsync(2_000);
        Assert.Equal(1, h.Matchmaker.LongHeldSeats);
        await h.AdvanceAsync(Matchmaker.HeldSeatAlertMs);
        Assert.Equal(1, h.Matchmaker.LongHeldSeats);
        rig.WalletBack();
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        Assert.Equal(1, h.Matchmaker.LongHeldSeats); // acumulado: o monitor vê a subida mesmo se ler depois
    }

    [Fact]
    public async Task SEC_M4L2_07_short_quarantine_is_not_an_alert()
    {
        var rig = await QuarantinedAsync(violations: false);
        await using var h = rig.H;
        rig.WalletBack();
        await h.AdvanceAsync(Matchmaker.HeldSeatAlertMs + 1_000);
        Assert.Equal((0, 0L), (h.Matchmaker.QuarantinedSeats, h.Matchmaker.LongHeldSeats));
    }
}
