using System.Collections.Concurrent;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #169 e do #171 (D-134, <c>docs/reviews/m4-169-171-security-review.md</c> §3.3). Não depende do
/// código dos dois PRs.
/// </summary>
public sealed class Review171SecurityTests
{
    /// <summary>
    /// SEC-M4L-01, regra de ouro 5: o cash-out gravado <b>sem resposta</b> vai para a quarentena, e a repetição fora do laço
    /// usa a <b>mesma</b> chave, então a carteira responde replay e o jogador recebe uma vez só. Com uma chave nova o dinheiro
    /// ainda estaria certo (o escrow já saiu), mas só por essa segunda proteção.
    /// </summary>
    [Fact]
    public async Task Quarantine_retries_a_committed_cash_out_with_the_same_key_and_pays_once()
    {
        LostAnswerWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new LostAnswerWallet(w)) { HumansPlay = false };
        await h.SeatAsync("a", buyIn: 400);
        wallet!.Lose = true;
        await h.Matchmaker.LeaveAsync("a");
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        var inLoop = wallet.CashOuts.Count;

        wallet.Lose = false;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        await h.SettleAsync();

        var calls = wallet.CashOuts.ToList();
        Assert.True(calls.Count > inLoop, "a quarentena não repetiu o cash-out");
        Assert.Single(calls.Select(c => c.Key).Distinct());
        Assert.True(calls[^1].Result is { Ok: true, Replayed: true }, $"a repetição não foi replay: {calls[^1].Result}");
        Assert.Equal(1, calls.Count(c => c.Result is { Ok: true, Replayed: false }));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>Carteira que grava o cash-out e perde a resposta enquanto <see cref="Lose"/>; guarda cada chamada de humano.</summary>
    private sealed class LostAnswerWallet(IWalletService inner) : IWalletService
    {
        public volatile bool Lose;
        public ConcurrentQueue<(string Key, WalletResult Result)> CashOuts { get; } = new();

        public async ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
        {
            var result = await inner.CashOutAsync(request, ct);
            CashOuts.Enqueue((request.IdempotencyKey, result));
            return Lose ? throw new TimeoutException("cash-out gravado sem resposta (teste)") : result;
        }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }
}
