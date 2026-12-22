using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Npgsql;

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

    // ------------------------------------------------------------------ recuperação interrompida (P-256, D-119)

    /// <summary>
    /// Quatro mesas, a devolução da terceira falha: as duas primeiras já foram conferidas (4404 só da que tem diferença), a que
    /// falhou e a seguinte ficam para o boot que as termina. No fim, um 4404 por mesa com diferença, com o valor dela.
    /// </summary>
    [Fact]
    public async Task Recovery_failing_midway_audits_each_emptied_table_once_across_boots()
    {
        await using var db = await pg.CreateAsync();
        await UnbalancedTableAsync(db, "ta", 100);
        await SeatAsync(db, "tb", 0, 500);
        await UnbalancedTableAsync(db, "tc", 70);
        await UnbalancedTableAsync(db, "td", 30);
        await FailRefundsAsync(db, "OLD.table_id = 'tc'");

        var log = new EventLogger<EscrowRecoveryService>();
        await AssertInjectedAsync(() => Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None));
        Assert.Equal(["ta: 100"], Adjusts(log));
        Assert.Equal(2, await db.ScalarAsync("SELECT count(*) FROM table_escrow")); // "tc" e "td"

        // Outro boot que falha no mesmo ponto não repete o alerta.
        await AssertInjectedAsync(() => Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None));
        Assert.Equal(["ta: 100"], Adjusts(log));

        await AllowRefundsAsync(db);
        for (var boot = 0; boot < 2; boot++)
            await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(["ta: 100", "tc: 70", "td: 30"], Adjusts(log));
        Assert.Equal(await db.GrantedAsync() - 200, await db.ChipsInSystemAsync()); // nada pago duas vezes
    }

    /// <summary>
    /// A falha cai entre as devoluções da mesma mesa: com um assento ainda por devolver, o ledger dela não está em 0 (100 + 400),
    /// então conferir ali daria um 4404 falso. A mesa só é conferida no boot que devolve o último assento.
    /// </summary>
    [Fact]
    public async Task Table_half_refunded_is_audited_only_by_the_boot_that_finishes_it()
    {
        await using var db = await pg.CreateAsync();
        await UnbalancedTableAsync(db, "ta", 100); // assentos 0 (já saiu) e 1
        await SeatAsync(db, "ta", 2, 400);
        await SeatAsync(db, "ta", 3, 400);
        await FailRefundsAsync(db, "OLD.table_id = 'ta' AND OLD.seat = 3");

        var log = new EventLogger<EscrowRecoveryService>();
        await AssertInjectedAsync(() => Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(500, await db.Wallet.GetTableNetAsync("ta"));
        Assert.Empty(Adjusts(log));

        await AllowRefundsAsync(db);
        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(["ta: 100"], Adjusts(log));
        Assert.Equal(await db.GrantedAsync() - 100, await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// A conferência de "ta" fica sem resposta (<c>house_ledger</c> travada: a devolução de humano não a toca, a leitura do
    /// ledger da mesa sim) e a devolução de "tb" falha: o que derruba a partida é o erro da devolução; a leitura sai
    /// no 4404 "ledger não conferido", sem valor (P-217), no tempo do teto.
    /// </summary>
    [Fact]
    public async Task Unanswered_audit_in_a_failed_recovery_keeps_the_original_error()
    {
        await using var db = await pg.CreateAsync();
        await UnbalancedTableAsync(db, "ta", 100);
        await SeatAsync(db, "tb", 0, 500);
        await FailRefundsAsync(db, "OLD.table_id = 'tb'");
        var log = new EventLogger<EscrowRecoveryService>();
        var impatient = new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(700));

        await using (var blocker = await db.DataSource.OpenConnectionAsync())
        await using (var tx = await blocker.BeginTransactionAsync())
        {
            await using (var cmd = new NpgsqlCommand("LOCK TABLE house_ledger IN ACCESS EXCLUSIVE MODE", blocker, tx))
                await cmd.ExecuteNonQueryAsync();
            await AssertInjectedAsync(() =>
                Recovery(impatient, db, log).StartingAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)));
            await tx.RollbackAsync();
        }

        Assert.Null(await db.Escrow.GetAsync("ta", 1)); // devolvida antes da leitura sem resposta
        var alert = Assert.Single(log.Entries, e => e.Level == LogLevel.Critical);
        Assert.Equal(IntegrityLog.ManualAdjustId.Id, alert.Id);
        Assert.StartsWith("ALERTA INV-02 mesa ta: ledger não conferido", alert.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A última devolução de "ta" grava, mas a conexão cai antes da resposta: para o recovery ela falhou e a partida cai, mas a
    /// mesa já não tem escrow e o próximo boot não a veria. Ela é conferida antes de o erro subir.
    /// </summary>
    [Fact]
    public async Task Last_refund_committed_without_an_answer_is_still_audited()
    {
        await using var db = await pg.CreateAsync();
        await UnbalancedTableAsync(db, "ta", 100);
        await SeatAsync(db, "tb", 0, 500);
        var log = new EventLogger<EscrowRecoveryService>();

        await using (var proxy = new CommitProxy(db.ConnectionString, onFirstCommit: () => false))
        await using (var ds = LimiarDbContext.CreateDataSource(proxy.ConnectionString))
            await Assert.ThrowsAnyAsync<Exception>(() =>
                Recovery(new LedgerService(ds), db, log).StartingAsync(CancellationToken.None));
        Assert.Null(await db.Escrow.GetAsync("ta", 1));
        Assert.NotNull(await db.Escrow.GetAsync("tb", 0));
        Assert.Equal(["ta: 100"], Adjusts(log));

        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(["ta: 100"], Adjusts(log));
        Assert.Equal(await db.GrantedAsync() - 100, await db.ChipsInSystemAsync());
    }

    /// <summary>A partida é cancelada (parada do processo) quando a última devolução de "ta" grava: a mesa ainda é conferida.</summary>
    [Fact]
    public async Task Startup_cancelled_after_the_last_refund_still_audits_the_table()
    {
        await using var db = await pg.CreateAsync();
        await UnbalancedTableAsync(db, "ta", 100);
        await SeatAsync(db, "tb", 0, 500);
        var log = new EventLogger<EscrowRecoveryService>();

        using var stop = new CancellationTokenSource();
        await using (var proxy = new CommitProxy(db.ConnectionString, onFirstCommit: () => { stop.Cancel(); return true; }))
        await using (var ds = LimiarDbContext.CreateDataSource(proxy.ConnectionString))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Recovery(new LedgerService(ds), db, log).StartingAsync(stop.Token));
        Assert.Null(await db.Escrow.GetAsync("ta", 1));
        Assert.NotNull(await db.Escrow.GetAsync("tb", 0));
        Assert.Equal(["ta: 100"], Adjusts(log));
    }

    private static EscrowRecoveryService Recovery(LedgerService ledger, PgDatabase db, ILogger<EscrowRecoveryService> log) =>
        new(ledger, db.DataSource, new PersistenceOptions(), log);

    /// <summary>Os 4404 dados, como "mesa: valor", na ordem.</summary>
    private static string[] Adjusts(EventLogger<EscrowRecoveryService> log) =>
        [.. log.Entries.Where(e => e.Id == IntegrityLog.ManualAdjustId.Id)
            .Select(e => e.Message["ALERTA INV-02 mesa ".Length..e.Message.IndexOf(" fichas", StringComparison.Ordinal)])];

    private static async Task SeatAsync(PgDatabase db, string table, int seat, long stack) =>
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(
            table, seat, "rookie", EscrowOwner.User(await db.NewUserAsync(1_000)), stack, $"k-{table}-{seat}"))).Ok);

    /// <summary>LED-05/P-79: o assento 0 saiu no meio da mão com <paramref name="lost"/> no pote; o 1 ainda tem escrow (400).</summary>
    private static async Task UnbalancedTableAsync(PgDatabase db, string table, long lost)
    {
        await SeatAsync(db, table, 0, 400);
        await SeatAsync(db, table, 1, 400);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(table, 0, 400 - lost, $"cashout:{table}:0:9"))).Ok);
    }

    private const string Injected = "falha injetada na devolucao";

    /// <summary>A devolução dos assentos que casam com <paramref name="when"/> falha com <see cref="Injected"/> (a transação volta).</summary>
    private static Task FailRefundsAsync(PgDatabase db, string when) => db.ExecAsync($"""
        CREATE FUNCTION fail_refund() RETURNS trigger LANGUAGE plpgsql AS $f$ BEGIN RAISE EXCEPTION '{Injected}'; END $f$;
        CREATE TRIGGER fail_refund BEFORE DELETE ON table_escrow FOR EACH ROW WHEN ({when}) EXECUTE FUNCTION fail_refund();
        """);

    private static Task AllowRefundsAsync(PgDatabase db) => db.ExecAsync("DROP TRIGGER fail_refund ON table_escrow");

    private static async Task AssertInjectedAsync(Func<Task> start) =>
        Assert.Equal(Injected, (await Assert.ThrowsAsync<PostgresException>(start)).MessageText);

    /// <summary>
    /// Proxy TCP na frente do PostgreSQL. Quando o banco responde ao primeiro <c>COMMIT</c> (já gravado), chama o gancho;
    /// <c>false</c> derruba a conexão sem entregar a resposta. O <c>\0</c> separa o COMMIT da transação do
    /// <c>COMMIT TRANSACTION</c> que o Npgsql manda ao carregar os tipos.
    /// </summary>
    private sealed class CommitProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<bool> _onFirstCommit;
        private readonly string _host;
        private readonly int _port;
        private readonly Task _accept;
        private int _commits;

        public CommitProxy(string connectionString, Func<bool> onFirstCommit)
        {
            var b = new NpgsqlConnectionStringBuilder(connectionString);
            (_host, _port, _onFirstCommit) = (b.Host!, b.Port, onFirstCommit);
            _listener.Start();
            b.Host = "127.0.0.1";
            b.Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            ConnectionString = b.ConnectionString;
            _accept = AcceptAsync();
        }

        public string ConnectionString { get; }

        private async Task AcceptAsync()
        {
            var links = new List<Task>();
            try
            {
                while (true) links.Add(LinkAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
            }
            catch (OperationCanceledException) { }
            await Task.WhenAll(links);
        }

        private async Task LinkAsync(TcpClient client)
        {
            using var _ = client;
            using var server = new TcpClient();
            try
            {
                await server.ConnectAsync(_host, _port, _stop.Token);
                var (c, s) = (client.GetStream(), server.GetStream());
                var committing = false;
                await Task.WhenAny(
                    PumpAsync(c, s, data =>
                    {
                        if (data.Span.IndexOf("COMMIT\0"u8) >= 0 && Interlocked.Increment(ref _commits) == 1) Volatile.Write(ref committing, true);
                        return true;
                    }),
                    PumpAsync(s, c, _ =>
                    {
                        if (!Volatile.Read(ref committing)) return true;
                        Volatile.Write(ref committing, false);
                        return _onFirstCommit();
                    }));
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
        }

        private async Task PumpAsync(NetworkStream from, NetworkStream to, Func<ReadOnlyMemory<byte>, bool> forward)
        {
            var buffer = new byte[16 * 1024];
            try
            {
                int n;
                while ((n = await from.ReadAsync(buffer, _stop.Token)) > 0 && forward(buffer.AsMemory(0, n)))
                    await to.WriteAsync(buffer.AsMemory(0, n), _stop.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _accept;
            _stop.Dispose();
        }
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
