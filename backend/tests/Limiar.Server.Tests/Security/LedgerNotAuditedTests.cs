using System.Collections.Concurrent;
using System.Reflection;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// P-217 (SEC-R128-04, 04 A7.3): a mesa suspensa encerra e a leitura do ledger dela fica sem resposta. Antes saía só um
/// <c>Critical</c> sem EventId, que o monitor não lê; agora sai um 4404 da mesa "ledger não conferido", sem valor. O caminho do
/// crash recovery está em <see cref="Review155SecurityTests"/>.
/// </summary>
public sealed class LedgerNotAuditedTests
{
    /// <summary>
    /// O escrow de "a" tem 50 sem débito (INV02-R7): a mesa é suspensa com o 4404 de −50, e o ledger final é exatamente isso.
    /// Com a leitura do encerramento respondida, nada mais sai; sem resposta, sai um 4404 a mais, sem valor. Nos dois casos as
    /// fichas ficam no mesmo lugar.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SEC_R128_04_unanswered_closing_audit_raises_one_4404_without_an_amount(bool answered)
    {
        NetWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new NetWallet(w) { Answers = answered }) { ExpectLedgerViolations = true };
        var log = new EventLog();
        typeof(Matchmaker).GetField("_log", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(h.Matchmaker, log); // guarda o EventId
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        lock (h.Escrow.Gate)
        {
            var e = h.Escrow.Find(t, a.Seat)!;
            h.Escrow.Replace(e with { Stack = e.Stack + 50 });
        }
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();

        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(answered ? 1 : 3, wallet!.NetReads); // as tentativas de sempre do laço, nenhuma a mais
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted + 50, h.ChipsInSystem);

        var adjusts = log.Entries.Where(e => e.Id == IntegrityLog.ManualAdjustId.Id).ToList();
        Assert.StartsWith($"ALERTA INV-02 mesa {t}: -50 fichas", adjusts[0].Message, StringComparison.Ordinal);
        if (answered)
        {
            Assert.Single(adjusts);
            return;
        }
        Assert.Equal(2, adjusts.Count);
        Assert.Equal(LogLevel.Critical, adjusts[1].Level);
        AssertNoAmount(adjusts[1].Message, t);
    }

    /// <summary>Contrato do alerta: 4404 <c>Critical</c>, começa por <c>ALERTA INV-02</c>, nenhum número além do id da mesa.</summary>
    [Fact]
    public void Not_audited_alert_has_the_4404_id_the_exception_and_no_amount()
    {
        var log = new EventLog();
        var error = new TimeoutException("x");
        IntegrityLog.TableNotAudited(log, "t1", "motivo", error);
        var e = Assert.Single(log.Entries);
        Assert.Equal((4404, "IntegrityManualAdjust", LogLevel.Critical), (e.Id.Id, e.Id.Name, e.Level));
        Assert.Same(error, e.Error);
        AssertNoAmount(e.Message, "t1");
    }

    private static void AssertNoAmount(string message, string table)
    {
        var prefix = $"ALERTA INV-02 mesa {table}: ledger não conferido";
        Assert.StartsWith(prefix, message, StringComparison.Ordinal);
        Assert.DoesNotContain("fichas", message, StringComparison.Ordinal);
        Assert.DoesNotMatch("[0-9]", message[prefix.Length..].Replace("4404", "", StringComparison.Ordinal)
            .Replace("04 A7.3", "", StringComparison.Ordinal)); // a referência à spec não é valor (P-337)
    }

    private sealed class EventLog : ILogger
    {
        private readonly ConcurrentQueue<(EventId Id, LogLevel Level, string Message, Exception? Error)> _entries = new();
        public IReadOnlyList<(EventId Id, LogLevel Level, string Message, Exception? Error)> Entries => [.. _entries];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue((eventId, logLevel, formatter(state, exception), exception));
    }

    /// <summary>Carteira cuja leitura do ledger da mesa (só o encerramento a usa) pode ficar sem resposta.</summary>
    private sealed class NetWallet(IWalletService inner) : IWalletService
    {
        private int _netReads;
        public bool Answers { get; init; }
        public int NetReads => Volatile.Read(ref _netReads);

        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _netReads);
            return Answers ? inner.GetTableNetAsync(tableId, ct) : throw new TimeoutException("carteira sem resposta (teste)");
        }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }
}
