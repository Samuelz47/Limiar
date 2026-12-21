using System.Collections.Concurrent;
using Limiar.Server.Persistence;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// P-186 (M4-T29, D-100): o crash recovery (03 §5 regra 4) confere o ledger de cada mesa recuperada, como o encerramento da
/// mesa suspensa (P-182). Depois de devolver todo o escrow, o ledger da mesa tem de voltar a 0; diferente disso, as fichas
/// que a recuperação não acerta saem no 4404 da mesa (04 A7.3), nunca somem sem alerta.
/// </summary>
[Collection("pg")]
public sealed class RecoveryLedgerAuditTests(PgContainerFixture pg)
{
    /// <summary>
    /// LED-05/P-79: "a" saiu no meio da mão (cash-out de 300, com 100 no pote) e o servidor caiu antes de gravar o fim dela. O
    /// recovery devolve o escrow de "b" (400, a mão anulada) e as 100 de "a" não voltam para ninguém: ledger da mesa = +100 →
    /// 4404 com 100. A outra mesa, balanceada (o escrow gravado soma o que entrou), não gera 4404.
    /// </summary>
    [Fact]
    public async Task Unbalanced_ledger_after_recovery_raises_4404_and_a_balanced_one_does_not()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        var c = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tdesb", 0, "rookie", EscrowOwner.User(a), 400, "k-a"))).Ok);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tdesb", 1, "rookie", EscrowOwner.User(b), 400, "k-b"))).Ok);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("tdesb", 0, 300, "cashout:tdesb:0:9"))).Ok);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tok", 0, "rookie", EscrowOwner.User(c), 500, "k-c"))).Ok);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tok", 1, "rookie", EscrowOwner.Bot, 300, "k-bot"))).Ok);
        await db.Escrow.PersistHandAsync("tok", 4, [new EscrowStack(0, 650), new EscrowStack(1, 150)]);

        var log = new EventLogger<EscrowRecoveryService>();
        var recovery = new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log);
        await recovery.StartingAsync(CancellationToken.None);

        Assert.Equal(3, recovery.Report!.Refunded);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(100, await db.Wallet.GetTableNetAsync("tdesb"));
        Assert.Equal(0, await db.Wallet.GetTableNetAsync("tok"));

        var adjust = Assert.Single(log.Entries, e => e.Id == IntegrityLog.ManualAdjustId.Id);
        Assert.Equal(LogLevel.Critical, adjust.Level);
        Assert.StartsWith("ALERTA INV-02 mesa tdesb: 100 fichas para ajuste manual", adjust.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("mesa tok", StringComparison.Ordinal) && e.Id == IntegrityLog.ManualAdjustId.Id);
        // Nada muda no banco pela conferência: Σ fichas = concedido − as 100 que ficaram no pote anulado (alerta acima).
        Assert.Equal(await db.GrantedAsync() - 100, await db.ChipsInSystemAsync());
    }

    /// <summary>Ledger em 0 depois do recovery (a mesa só tinha escrow com lastro): nenhum 4404.</summary>
    [Fact]
    public async Task Balanced_recovery_raises_no_4404()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tlimpa", 2, "rookie", EscrowOwner.User(a), 600, "k-a"))).Ok);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tlimpa", 3, "rookie", EscrowOwner.Bot, 400, "k-bot"))).Ok);
        await db.Escrow.PersistHandAsync("tlimpa", 2, [new EscrowStack(2, 900), new EscrowStack(3, 100)]);

        var log = new EventLogger<EscrowRecoveryService>();
        await new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log).StartingAsync(CancellationToken.None);

        Assert.Equal(0, await db.Wallet.GetTableNetAsync("tlimpa"));
        Assert.DoesNotContain(log.Entries, e => e.Id == IntegrityLog.ManualAdjustId.Id);
        Assert.Contains(log.Entries, e => e.Message.Contains("ledger conferido em 1 mesa(s), 0 com diferença", StringComparison.Ordinal));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>Logger que guarda o <c>EventId</c> (o alerta de A7.3 é identificado por ele).</summary>
    private sealed class EventLogger<T> : ILogger<T>
    {
        private readonly ConcurrentQueue<(int Id, LogLevel Level, string Message)> _entries = new();

        public IReadOnlyList<(int Id, LogLevel Level, string Message)> Entries => [.. _entries];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue((eventId.Id, logLevel, formatter(state, exception)));
    }
}
