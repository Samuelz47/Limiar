using Limiar.Server.Matchmaking;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// P-332: o estorno da recompra incerta e a repetição da quarentena rodam fora do laço do Matchmaker, e o
/// <see cref="Matchmaker.SyncAsync"/> não os vê. O <see cref="MatchmakerHarness.SettleAsync"/> tem de esperar a resposta
/// deles, senão o <c>AdvanceUntilAsync</c> anda o relógio com a carteira ainda respondendo (o PostgreSQL é o caso real).
/// Aqui a carteira demora de propósito, em tempo real.
/// </summary>
public sealed class MatchmakerHarnessTests
{
    private const int SlowMs = 300;

    [Fact]
    public async Task P_332_settle_waits_for_the_revert_of_a_retained_seat_still_in_flight()
    {
        SlowWallet? slow = null;
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => flaky = new FlakyRebuyWallet(slow = new SlowWallet(w)));
        h.HumansPlay = false;
        await h.SeatAsync("a", buyIn: 400);
        flaky!.Sabotage(Cmd.RebuyKey("a", "k"), commitTopUp: true, topUpThrows: 3, revertThrows: 0);
        await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"));
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.RetainedSeats);

        slow!.DelayMs = SlowMs;
        await h.AdvanceAsync(Matchmaker.QuarantineBackoffMs[0]);

        Assert.Equal(0, h.Matchmaker.RetainedSeats);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Fact]
    public async Task P_332_settle_waits_for_the_cash_out_of_a_quarantined_seat_still_in_flight()
    {
        SlowWallet? slow = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => slow = new SlowWallet(w));
        h.HumansPlay = false;
        await h.SeatAsync("a", buyIn: 400);
        slow!.CashOutDown = true;
        await h.Matchmaker.LeaveAsync("a");
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);

        slow.CashOutDown = false;
        slow.DelayMs = SlowMs;
        await h.AdvanceAsync(Matchmaker.QuarantineBackoffMs[0]);

        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>Carteira em memória que passa a demorar no estorno e no cash-out (e o cash-out que pode não responder).</summary>
    private sealed class SlowWallet(IWalletService inner) : IWalletService
    {
        public int DelayMs { get; set; }
        public bool CashOutDown { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

        public async ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
        {
            await Task.Delay(DelayMs, ct);
            return await inner.RevertTopUpAsync(original, refusalCode, ct);
        }

        public async ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
        {
            if (CashOutDown) throw new TimeoutException("carteira sem resposta (teste)");
            await Task.Delay(DelayMs, ct);
            return await inner.CashOutAsync(request, ct);
        }
    }
}
