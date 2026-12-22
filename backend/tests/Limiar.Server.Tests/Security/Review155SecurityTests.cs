using System.Collections.Concurrent;
using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #155 (conferência do ledger por mesa no crash recovery, P-256, D-119),
/// <c>docs/reviews/m4-155-156-security-review.md</c>, no PostgreSQL real. O <c>SEC_R155_01_*</c> documentava o
/// defeito e foi <b>invertido</b> pela correção (P-217); os outros são propriedades que o #155 tem de manter.
/// </summary>
[Collection("pg")]
public sealed class Review155SecurityTests(PgContainerFixture pg)
{
    /// <summary>
    /// <b>SEC-R155-01 (Baixo), corrigido na P-217.</b> O banco não responde à conferência de uma mesa com diferença: antes saía
    /// um <c>Critical</c> sem EventId, que o monitor não lê (ele procura 4401, 4402 e 4404). Agora sai <b>um</b> 4404 por mesa
    /// dizendo que o ledger não foi conferido, sem valor (asserção invertida). Nenhum outro boot a confere nem repete o alerta.
    /// As devoluções acontecem todas, mesmo com todas as conferências sem resposta, no tempo do teto de cada uma.
    /// </summary>
    [Fact]
    public async Task SEC_R155_01_an_unanswered_audit_raises_one_4404_without_an_amount_per_table()
    {
        await using var db = await pg.CreateAsync();
        string[] tables = ["ta", "tb", "tc"];
        foreach (var t in tables) await TableAsync(db, t, seats: 2, lost: 100);
        var log = new EventLog();
        var impatient = new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(500));
        var recovery = Recovery(impatient, db, log);

        await using (var blocker = await db.DataSource.OpenConnectionAsync())
        await using (var tx = await blocker.BeginTransactionAsync())
        {
            // A devolução de humano não toca na house_ledger; a leitura do ledger da mesa, sim.
            await using (var cmd = new NpgsqlCommand("LOCK TABLE house_ledger IN ACCESS EXCLUSIVE MODE", blocker, tx))
                await cmd.ExecuteNonQueryAsync();
            await recovery.StartingAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            await tx.RollbackAsync();
        }

        Assert.Equal(3, recovery.Report!.Refunded);
        Assert.Equal(await db.GrantedAsync() - 300, await db.ChipsInSystemAsync());
        var critical = log.Entries.Where(e => e.Level == LogLevel.Critical).ToList();
        Assert.Equal(3, critical.Count);
        Assert.All(critical, e => Assert.Equal(IntegrityLog.ManualAdjustId.Id, e.Id)); // SEC-R155-01 corrigido: o monitor lê
        Assert.All(critical, e => Assert.NotNull(e.Error));
        Assert.Equal(tables, log.NotAudited);
        Assert.Empty(log.Adjusts); // nenhum valor
        Assert.Contains(log.Entries, e => e.Message.Contains("conferido em 0 mesa(s), 0 com diferença, 3 sem resposta", StringComparison.Ordinal));

        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Empty(log.Adjusts); // o boot seguinte, com o banco bom, não confere
        Assert.Equal(tables, log.NotAudited); // nem repete o alerta
        foreach (var t in tables) Assert.Equal(100, await db.Wallet.GetTableNetAsync(t));
    }

    /// <summary>
    /// P-297, janela aceita (D-117): o processo morre entre o commit da última devolução e a conferência. O boot seguinte não
    /// alerta, mas a diferença continua no ledger e a consulta da revisão a acha, com o valor certo; mesa em 0 ou com escrow
    /// não aparece.
    /// </summary>
    [Fact]
    public async Task Accepted_window_the_difference_stays_in_the_ledger_and_the_query_finds_it()
    {
        await using var db = await pg.CreateAsync();
        await TableAsync(db, "tmorta", seats: 2, lost: 100);
        await TableAsync(db, "tlimpa", seats: 2, lost: 0);
        await db.Ledger.RecoverEscrowAsync(); // devolveu e gravou; "morreu" antes de conferir
        await TableAsync(db, "tviva", seats: 2, lost: 50);

        const string query = """
            SELECT string_agg(ref_id || ':' || net, ',' ORDER BY ref_id) FROM (
              SELECT ref_id, -SUM(delta) AS net FROM (
                SELECT ref_id, delta FROM chip_ledger WHERE reason IN ('table_buyin', 'table_cashout', 'crash_refund')
                UNION ALL SELECT ref_id, delta FROM house_ledger WHERE ref_id IS NOT NULL) l
              WHERE NOT EXISTS (SELECT 1 FROM table_escrow e WHERE e.table_id = l.ref_id)
              GROUP BY ref_id HAVING SUM(delta) <> 0) d
            """;
        await using (var cmd = db.DataSource.CreateCommand(query))
            Assert.Equal("tmorta:100", await cmd.ExecuteScalarAsync());

        var log = new EventLog();
        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(["tviva: 50"], log.Adjusts);
    }

    /// <summary>
    /// A devolução falha e o banco some em seguida (nenhuma conexão nova): não dá para saber se a mesa esvaziou. O erro que
    /// derruba a partida é o da devolução, a dúvida sai num 4404 "ledger não conferido" sem valor (P-217), e o boot seguinte paga
    /// e confere.
    /// </summary>
    [Fact]
    public async Task Property_the_database_gone_after_a_failed_refund_keeps_the_original_error()
    {
        await using var db = await pg.CreateAsync();
        await TableAsync(db, "ta", seats: 2, lost: 100);
        await FailRefundsAsync(db, "ta", 1);
        var gone = false;
        var b = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(db.ConnectionString) { Pooling = false }.ConnectionString);
        b.MapEnum<LedgerReason>("ledger_reason");
        b.MapEnum<RoomTier>("room_tier");
        void Check(NpgsqlConnection _) { if (gone) throw new IOException("banco fora (teste)"); }
        b.UsePhysicalConnectionInitializer(Check, c => { Check(c); return Task.CompletedTask; });
        await using var ds = b.Build();
        var log = new EventLog();
        // O erro da devolução chega ao cliente; a partir dele, nenhuma conexão nova.
        var ledger = new LedgerService(ds);
        AppDomain.CurrentDomain.FirstChanceException += OnError;
        try
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => Recovery(ledger, db, log).StartingAsync(CancellationToken.None));
            Assert.Equal(Injected + "ta", error.MessageText);
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= OnError; }
        Assert.True(gone);
        var doubt = Assert.Single(log.Entries, e => e.Level == LogLevel.Critical);
        Assert.Equal(IntegrityLog.ManualAdjustId.Id, doubt.Id);
        Assert.Contains("não deu para saber se ela ficou sem escrow", doubt.Message, StringComparison.Ordinal);
        Assert.NotNull(doubt.Error);
        Assert.Equal(["ta"], log.NotAudited);
        Assert.Empty(log.Adjusts);

        await AllowRefundsAsync(db);
        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(["ta: 100"], log.Adjusts);
        Assert.Equal(["ta"], log.NotAudited);
        Assert.Equal(await db.GrantedAsync() - 100, await db.ChipsInSystemAsync());

        void OnError(object? _, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is PostgresException { MessageText: Injected + "ta" }) gone = true;
        }
    }

    /// <summary>Diferença <b>negativa</b> (o escrow tinha mais do que entrou, e a devolução pagou): também sai no 4404.</summary>
    [Fact]
    public async Task Property_a_table_that_paid_more_than_it_took_is_reported_too()
    {
        await using var db = await pg.CreateAsync();
        await TableAsync(db, "ta", seats: 2, lost: 0);
        await db.ExecAsync("UPDATE table_escrow SET stack = stack + 70 WHERE table_id = 'ta'");
        var log = new EventLog();
        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(["ta: -70"], log.Adjusts);
    }

    /// <summary>
    /// Roteiros sorteados: 6 mesas de 1 a 3 assentos (humanos e bots), com ou sem diferença, e uma devolução qualquer que falha
    /// em cada boot, até acabar. Cada mesa com diferença sai <b>uma vez</b>, com o valor dela; mesa em 0 nunca sai; ninguém é
    /// pago duas vezes.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Property_each_table_is_reported_once_whatever_refund_fails(int seed)
    {
        var rng = new Random(seed);
        await using var db = await pg.CreateAsync();
        var expected = new List<string>();
        for (var t = 0; t < 6; t++)
        {
            var lost = rng.Next(3) == 0 ? 0 : rng.Next(1, 300);
            await TableAsync(db, $"t{t}", seats: rng.Next(2, 5), lost, bots: rng.Next(2) == 0);
            if (lost != 0) expected.Add($"t{t}: {lost}");
        }
        var before = await db.ChipsInSystemAsync();
        var log = new EventLog();
        for (var boot = 0; ; boot++)
        {
            var left = await db.Ledger.ListEscrowAsync();
            var row = left.Count == 0 || boot >= 5 ? null : left[rng.Next(left.Count)];
            if (row is null)
            {
                await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
                break;
            }
            await FailRefundsAsync(db, row.TableId, row.Seat);
            await Assert.ThrowsAsync<PostgresException>(() => Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None));
            await AllowRefundsAsync(db);
        }
        Assert.Equal(expected, log.Adjusts.Order(StringComparer.Ordinal));
        Assert.Empty(log.NotAudited); // toda leitura respondeu
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(before, await db.ChipsInSystemAsync());
    }

    // ------------------------------------------------------------------ apoio

    private const string Injected = "falha injetada em ";

    private static EscrowRecoveryService Recovery(LedgerService ledger, PgDatabase db, EventLog log) =>
        new(ledger, db.DataSource, new PersistenceOptions(), log);

    /// <summary>O assento 0 saiu no meio da mão com <paramref name="lost"/> no pote (LED-05/P-79); os outros têm escrow.</summary>
    private static async Task TableAsync(PgDatabase db, string table, int seats, long lost, bool bots = false)
    {
        for (var s = 0; s < seats; s++)
        {
            var owner = bots && s == seats - 1 ? EscrowOwner.Bot : EscrowOwner.User(await db.NewUserAsync(1_000));
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(table, s, "rookie", owner, 400, $"k-{table}-{s}"))).Ok);
        }
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(table, 0, 400 - lost, $"cashout:{table}:0:9"))).Ok);
    }

    private static Task FailRefundsAsync(PgDatabase db, string table, int seat) => db.ExecAsync($"""
        CREATE FUNCTION fail_refund() RETURNS trigger LANGUAGE plpgsql AS $f$ BEGIN RAISE EXCEPTION '{Injected}%', OLD.table_id; END $f$;
        CREATE TRIGGER fail_refund BEFORE DELETE ON table_escrow FOR EACH ROW WHEN (OLD.table_id = '{table}' AND OLD.seat = {seat})
          EXECUTE FUNCTION fail_refund();
        """);

    private static Task AllowRefundsAsync(PgDatabase db) =>
        db.ExecAsync("DROP TRIGGER fail_refund ON table_escrow; DROP FUNCTION fail_refund()");

    private sealed class EventLog : ILogger<EscrowRecoveryService>
    {
        private readonly ConcurrentQueue<(int Id, LogLevel Level, string Message, Exception? Error)> _entries = new();
        public IReadOnlyList<(int Id, LogLevel Level, string Message, Exception? Error)> Entries => [.. _entries];
        /// <summary>Os 4404 com valor, como "mesa: valor", na ordem.</summary>
        public IReadOnlyList<string> Adjusts =>
            [.. Entries.Where(e => e.Id == IntegrityLog.ManualAdjustId.Id && !IsNotAudited(e.Message))
                .Select(e => e.Message["ALERTA INV-02 mesa ".Length..e.Message.IndexOf(" fichas", StringComparison.Ordinal)])];
        /// <summary>As mesas dos 4404 "ledger não conferido" (P-217), na ordem.</summary>
        public IReadOnlyList<string> NotAudited =>
            [.. Entries.Where(e => e.Id == IntegrityLog.ManualAdjustId.Id && IsNotAudited(e.Message))
                .Select(e => e.Message["ALERTA INV-02 mesa ".Length..e.Message.IndexOf(": ledger não conferido", StringComparison.Ordinal)])];
        private static bool IsNotAudited(string message) => message.Contains(": ledger não conferido", StringComparison.Ordinal);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue((eventId.Id, logLevel, formatter(state, exception), exception));
    }
}
