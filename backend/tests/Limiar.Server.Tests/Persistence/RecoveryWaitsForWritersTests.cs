using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// P-437 (SEC-R192-01, D-157): o crash recovery espera as escritas que o processo morto deixou em andamento em
/// <c>table_escrow</c> antes de listar o escrow (03 §5 regra 4). Vencido o prazo, registra e segue como antes.
/// </summary>
[Collection("pg")]
public sealed class RecoveryWaitsForWritersTests(PgContainerFixture pg)
{
    private const string Dead = "morta";
    private const int Gate = 437;

    /// <summary>
    /// O <c>UPDATE</c> do fim de mão parado entre um assento e outro, com jogador e bot: os dois saem pela mão gravada. Só a perda
    /// real (<paramref name="lost"/>, de quem saiu no meio de uma mão anulada) sai no 4404.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public async Task Running_hand_update_that_finishes_pays_that_hand_and_alerts_only_the_real_loss(long lost)
    {
        await using var db = await pg.CreateAsync();
        var player = await SeatAsync(db, 0, 600);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(Dead, 1, "rookie", EscrowOwner.Bot, 600, "k-bot"))).Ok);
        if (lost > 0)
        {
            await SeatAsync(db, 2, 400);
            Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(Dead, 2, 400 - lost, $"cashout:{Dead}:2:9"))).Ok);
        }
        await using var gate = await HoldAsync(db, "TRIGGER p437_gate BEFORE UPDATE ON table_escrow");
        var hand = db.Escrow.PersistHandAsync(Dead, 4, [new(1, 300), new(0, 900)]).AsTask();
        await WaitForLocksAsync(db, 1);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db.Ledger, db, log);
        var boot = recovery.StartingAsync(CancellationToken.None);
        await WaitForLocksAsync(db, 2);
        await ReleaseAsync(gate);
        await Task.WhenAll(hand, boot);

        Assert.Equal(new LedgerRecoveryReport(2, 900, 300, 0), recovery.Report);
        Assert.Equal(1_300, await db.Wallet.GetBalanceAsync(player));
        Assert.Equal(-300, await db.Wallet.GetHouseBalanceAsync("rookie"));
        Assert.Equal(lost == 0 ? [] : [$"ALERTA INV-02 mesa {Dead}: {lost} fichas"], Alerts(log));
        Assert.Equal(await db.GrantedAsync() - lost, await db.ChipsInSystemAsync());
        Assert.False(Expired(log));
    }

    /// <summary>O COMMIT de um buy-in em voo termina durante a espera: o próprio boot o devolve, e não o pedido seguinte do jogador.</summary>
    [Fact]
    public async Task Buy_in_commit_that_finishes_during_the_wait_is_returned_by_the_boot()
    {
        await using var db = await pg.CreateAsync();
        await using var gate = await HoldAsync(db, "CONSTRAINT TRIGGER p437_gate AFTER INSERT ON table_escrow DEFERRABLE INITIALLY DEFERRED");
        var buyIn = SeatAsync(db, 0, 600);
        await WaitForLocksAsync(db, 1);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db.Ledger, db, log);
        var boot = recovery.StartingAsync(CancellationToken.None);
        await WaitForLocksAsync(db, 2);
        await ReleaseAsync(gate);
        await boot;

        Assert.Equal(new LedgerRecoveryReport(1, 600, 0, 0), recovery.Report);
        Assert.Equal(1_000, await db.Wallet.GetBalanceAsync(await buyIn));
        Assert.Empty(Alerts(log));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// Escrita presa além do prazo, numa linha que o recovery não vê: o boot registra, devolve o resto e sobe. Quando ela termina,
    /// o escrow aparece e volta depois, uma vez.
    /// </summary>
    [Fact]
    public async Task Stuck_write_is_logged_and_does_not_hold_the_boot()
    {
        await using var db = await pg.CreateAsync();
        var other = await SeatAsync(db, 0, 400, "outra");
        await using var gate = await HoldAsync(db, "CONSTRAINT TRIGGER p437_gate AFTER INSERT ON table_escrow DEFERRABLE INITIALLY DEFERRED");
        var dead = new PgWalletService(new LedgerService(db.DataSource, TimeSpan.FromSeconds(60)));
        var late = await db.NewUserAsync(1_000);
        var buyIn = dead.BuyInAsync(new BuyInRequest(Dead, 0, "rookie", EscrowOwner.User(late), 600, "k-late")).AsTask();
        await WaitForLocksAsync(db, 1);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(new LedgerService(db.DataSource, TimeSpan.FromSeconds(1)), db, log);
        await recovery.StartingAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(Expired(log));
        Assert.False(buyIn.IsCompleted);
        Assert.Equal(new LedgerRecoveryReport(1, 400, 0, 0), recovery.Report);
        Assert.Equal(1_000, await db.Wallet.GetBalanceAsync(other));
        Assert.Empty(Alerts(log));

        await ReleaseAsync(gate);
        Assert.True((await buyIn).Ok);
        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal(1_000, await db.Wallet.GetBalanceAsync(late));
        Assert.Empty(Alerts(log));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// O COMMIT do fim de mão sai só depois do prazo, com o recovery já na trava da linha: vale a releitura da P-418, como antes.
    /// </summary>
    [Fact]
    public async Task Hand_commit_landing_after_the_deadline_is_still_reread()
    {
        await using var db = await pg.CreateAsync();
        var (a, b) = (await SeatAsync(db, 0, 600), await SeatAsync(db, 1, 600));
        await using var gate = await HoldAsync(db, "CONSTRAINT TRIGGER p437_gate AFTER UPDATE ON table_escrow DEFERRABLE INITIALLY DEFERRED");
        var hand = new LedgerService(db.DataSource, TimeSpan.FromSeconds(60)).PersistHandAsync(Dead, 4, [(0, 900), (1, 300)]);
        await WaitForLocksAsync(db, 1);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db.Ledger, db, log);
        var boot = recovery.StartingAsync(CancellationToken.None);
        await UntilAsync(() => Task.FromResult(Expired(log)));
        await WaitForLocksAsync(db, 2); // já listou e espera a linha
        await ReleaseAsync(gate);
        await Task.WhenAll(hand, boot);

        Assert.Equal(new LedgerRecoveryReport(2, 1_200, 0, 0), recovery.Report);
        Assert.Equal((1_300L, 700L), (await db.Wallet.GetBalanceAsync(a), await db.Wallet.GetBalanceAsync(b)));
        Assert.Empty(Alerts(log));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>A partida cancelada durante a espera para ali: não é prazo vencido e nada é devolvido.</summary>
    [Fact]
    public async Task Startup_cancelled_during_the_wait_stops_without_refunding()
    {
        await using var db = await pg.CreateAsync();
        await SeatAsync(db, 0, 600);
        await using var writer = await db.DataSource.OpenConnectionAsync();
        await using var tx = await writer.BeginTransactionAsync();
        await ExecAsync(writer, "UPDATE table_escrow SET stack = stack");

        using var stop = new CancellationTokenSource();
        var log = new ListLogger<EscrowRecoveryService>();
        var boot = Recovery(db.Ledger, db, log).StartingAsync(stop.Token);
        await WaitForLocksAsync(db, 1);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => boot);
        Assert.False(Expired(log));
        Assert.Single(await db.Escrow.ListAsync());
    }

    /// <summary>
    /// O <c>lock_timeout</c> não fica na conexão do pool, nem com a trava concedida nem com o prazo vencido. Pool de uma conexão e
    /// sem o <c>DISCARD ALL</c> da devolução, que esconderia o vazamento.
    /// </summary>
    [Fact]
    public async Task Lock_timeout_does_not_leak_to_the_pooled_connection()
    {
        await using var db = await pg.CreateAsync();
        await using var ds = LimiarDbContext.CreateDataSource(new NpgsqlConnectionStringBuilder(db.ConnectionString)
        { MaxPoolSize = 1, NoResetOnClose = true }.ConnectionString);
        var ledger = new LedgerService(ds, TimeSpan.FromMilliseconds(300));
        var before = await StateAsync();

        Assert.True(await ledger.WaitForEscrowWritersAsync());
        Assert.Equal(before, await StateAsync());

        await using var writer = await db.DataSource.OpenConnectionAsync();
        await using var tx = await writer.BeginTransactionAsync();
        await ExecAsync(writer, "LOCK TABLE table_escrow IN ROW EXCLUSIVE MODE");
        Assert.False(await ledger.WaitForEscrowWritersAsync());
        Assert.Equal(before, await StateAsync());

        async Task<string?> StateAsync() // o pid prova que é a mesma conexão
        {
            await using var cmd = ds.CreateCommand("SELECT pg_backend_pid() || ' ' || current_setting('lock_timeout')");
            return (string?)await cmd.ExecuteScalarAsync();
        }
    }

    private static EscrowRecoveryService Recovery(LedgerService ledger, PgDatabase db, ListLogger<EscrowRecoveryService> log) =>
        new(ledger, db.DataSource, new PersistenceOptions(), log);

    private static bool Expired(ListLogger<EscrowRecoveryService> log) =>
        log.Entries.Any(e => e.Item1 == LogLevel.Warning && e.Message.Contains("não terminou em", StringComparison.Ordinal));

    /// <summary>Os 4404, até o valor.</summary>
    private static string[] Alerts(ListLogger<EscrowRecoveryService> log) =>
        [.. log.Entries.Where(e => e.Message.StartsWith("ALERTA", StringComparison.Ordinal))
            .Select(e => e.Message[..(e.Message.IndexOf(" fichas", StringComparison.Ordinal) + " fichas".Length)])];

    private static async Task<string> SeatAsync(PgDatabase db, int seat, long stack, string table = Dead)
    {
        var user = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(table, seat, "rookie", EscrowOwner.User(user), stack, $"k-{table}-{seat}"))).Ok);
        return user;
    }

    /// <summary>Prende no servidor quem dispara <paramref name="trigger"/>, até <see cref="ReleaseAsync"/>.</summary>
    private static async Task<NpgsqlConnection> HoldAsync(PgDatabase db, string trigger)
    {
        await db.ExecAsync($"""
            CREATE FUNCTION p437_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_advisory_xact_lock_shared({Gate}, 1); RETURN NEW; END $$;
            CREATE {trigger} FOR EACH ROW EXECUTE FUNCTION p437_gate();
            """);
        var c = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(c, $"SELECT pg_advisory_lock({Gate}, 1)");
        return c;
    }

    private static Task ReleaseAsync(NpgsqlConnection gate) => ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, 1)");

    private static async Task ExecAsync(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    private static Task WaitForLocksAsync(PgDatabase db, int waiting) => UntilAsync(async () =>
        await db.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") >= waiting);

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < limit, "não aconteceu em 20 s");
            await Task.Delay(5);
        }
    }
}

/// <summary>
/// P-437: o <c>limiar_app</c>, com os <c>roles.sql</c> e <c>grants.sql</c> reais, pode tomar a trava (basta o <c>DELETE</c> em
/// <c>table_escrow</c>, que ele já tem).
/// </summary>
public sealed class RecoveryWaitsForWritersRoleTests(DbRolesFixture fx) : IClassFixture<DbRolesFixture>
{
    [Fact]
    public async Task The_api_role_can_wait_for_the_writers()
    {
        await using var ds = LimiarDbContext.CreateDataSource(fx.AppConnectionString);
        await using (var cmd = ds.CreateCommand("SELECT current_user::text"))
            Assert.Equal("limiar_app", await cmd.ExecuteScalarAsync());
        Assert.True(await new LedgerService(ds).WaitForEscrowWritersAsync());
    }
}
