using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// P-418 (SEC-R187-02, D-152): commits do processo que caiu ainda em voo durante o crash recovery (03 §5 regra 4). A linha que muda
/// é relida e paga no próprio boot, e o 4404 da mesa só leva o que falta de verdade: <c>ledger − escrow que resta</c>.
/// </summary>
[Collection("pg")]
public sealed class RecoveryInFlightTests(PgContainerFixture pg)
{
    private const string Dead = "morta";
    private const int Gate = 418;

    /// <summary>
    /// Fim de mão com o COMMIT em voo, com um jogador e um bot: os dois recebem o stack da mão gravada, uma vez só, e outro boot não
    /// paga de novo. <paramref name="lost"/>: fichas de quem saiu no meio de uma mão anulada; só elas saem no 4404.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public async Task Hand_commit_in_flight_pays_player_and_bot_at_the_same_boot(long lost)
    {
        await using var db = await pg.CreateAsync();
        var player = await SeatAsync(db, 0, 600);
        await SeatBotAsync(db, 1, 600);
        await LoseAsync(db, 2, lost);
        await using var gate = await HoldAsync(db, "UPDATE");
        var hand = db.Escrow.PersistHandAsync(Dead, 4, [new(0, 900), new(1, 300)]).AsTask();
        await WaitForLocksAsync(db, 1);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db, log);
        var boot = recovery.StartingAsync(CancellationToken.None);
        await WaitForLocksAsync(db, 2);
        await ReleaseAsync(gate);
        await Task.WhenAll(hand, boot);

        Assert.Equal(new LedgerRecoveryReport(2, 900, 300, 0), recovery.Report);
        for (var i = 0; i < 2; i++) // outro boot: nada a pagar nem a alertar
        {
            Assert.Empty(await db.Escrow.ListAsync());
            Assert.Equal(1_300, await db.Wallet.GetBalanceAsync(player));
            Assert.Equal(-300, await db.Wallet.GetHouseBalanceAsync("rookie"));
            Assert.Equal(lost == 0 ? [] : [lost], Adjusts(log));
            Assert.Equal(new TableLedgerAudit(lost, 0), await db.Wallet.AuditTableAsync(Dead));
            Assert.Equal(await db.GrantedAsync() - lost, await db.ChipsInSystemAsync());
            await Recovery(db, log).StartingAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// O COMMIT de um buy-in aparece depois da listagem e antes da conferência: o recovery não o devolve (quem devolve é o pedido do
    /// jogador, P-402), e o 4404 não conta esse escrow. Contar pagaria em dobro.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(70)]
    public async Task Escrow_that_appears_during_the_recovery_is_not_in_the_alert(long lost)
    {
        await using var db = await pg.CreateAsync();
        await SeatAsync(db, 0, 600);
        await LoseAsync(db, 2, lost);
        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db, log);

        await using (var c = await db.DataSource.OpenConnectionAsync())
        await using (var tx = await c.BeginTransactionAsync())
        {
            await using (var cmd = new NpgsqlCommand($"SELECT 1 FROM table_escrow WHERE table_id = '{Dead}' AND seat = 0 FOR UPDATE", c, tx))
                await cmd.ExecuteNonQueryAsync();
            var boot = recovery.StartingAsync(CancellationToken.None);
            await WaitForLocksAsync(db, 1); // já listou
            await SeatAsync(db, 1, 500);
            await tx.RollbackAsync();
            await boot;
        }

        Assert.Equal(1, recovery.Report!.Refunded);
        Assert.Equal(500, Assert.Single(await db.Escrow.ListAsync()).Stack);
        Assert.Equal(lost == 0 ? [] : [lost], Adjusts(log));
        Assert.Contains(log.Entries, e => e.Message.Contains($"a mesa {Dead} ainda tem 500 fichas em escrow", StringComparison.Ordinal));
        Assert.Equal(await db.GrantedAsync() - lost, await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// Uma linha que muda a cada leitura (uma view com <c>nextval</c> no lugar do <c>hand_number</c>) não prende o boot: as
    /// tentativas acabam, a mesa seguinte é devolvida, a partida segue sem 4404 e o boot seguinte, com a linha parada, a paga.
    /// </summary>
    [Fact]
    public async Task Row_that_never_stops_changing_does_not_hold_the_boot()
    {
        await using var db = await pg.CreateAsync();
        await SeatBotAsync(db, 0, 600);
        var other = await SeatAsync(db, 0, 400, "outra");
        await db.ExecAsync($"""
            CREATE SEQUENCE p418_hands;
            ALTER TABLE table_escrow RENAME TO table_escrow_real;
            CREATE VIEW table_escrow AS SELECT table_id, seat, owner_type, user_id, tier, stack,
              CASE WHEN table_id = '{Dead}' THEN nextval('p418_hands') ELSE hand_number END AS hand_number, updated_at FROM table_escrow_real;
            """);
        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db, log);
        await recovery.StartingAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(new LedgerRecoveryReport(1, 400, 0, 1), recovery.Report);
        Assert.InRange(await db.ScalarAsync("SELECT last_value FROM p418_hands"), 2, 3 * LedgerService.RecoveryAttemptsPerEscrow);
        Assert.Equal(1_000, await db.Wallet.GetBalanceAsync(other));
        Assert.Empty(Adjusts(log));

        await db.ExecAsync("DROP VIEW table_escrow; ALTER TABLE table_escrow_real RENAME TO table_escrow;");
        await Recovery(db, log).StartingAsync(CancellationToken.None);
        Assert.Empty(await db.Escrow.ListAsync());
        Assert.Equal(0, await db.Wallet.GetHouseBalanceAsync("rookie"));
        Assert.Empty(Adjusts(log));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    private static EscrowRecoveryService Recovery(PgDatabase db, ListLogger<EscrowRecoveryService> log) =>
        new(db.Ledger, db.DataSource, new PersistenceOptions(), log);

    /// <summary>Os valores dos 4404 da mesa morta.</summary>
    private static long[] Adjusts(ListLogger<EscrowRecoveryService> log)
    {
        const string Prefix = $"ALERTA INV-02 mesa {Dead}: ";
        return [.. log.Entries.Where(e => e.Message.StartsWith("ALERTA", StringComparison.Ordinal))
            .Select(e => long.Parse(e.Message[Prefix.Length..e.Message.IndexOf(" fichas", StringComparison.Ordinal)]))];
    }

    private static async Task<string> SeatAsync(PgDatabase db, int seat, long stack, string table = Dead)
    {
        var user = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(table, seat, "rookie", EscrowOwner.User(user), stack, $"k-{table}-{seat}"))).Ok);
        return user;
    }

    private static async Task SeatBotAsync(PgDatabase db, int seat, long stack) =>
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(Dead, seat, "rookie", EscrowOwner.Bot, stack, $"k-bot-{seat}"))).Ok);

    /// <summary>LED-05/P-79: alguém saiu no meio da mão e deixou <paramref name="lost"/> no pote.</summary>
    private static async Task LoseAsync(PgDatabase db, int seat, long lost)
    {
        if (lost == 0) return;
        await SeatAsync(db, seat, 400);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(Dead, seat, 400 - lost, $"cashout:{Dead}:{seat}:9"))).Ok);
    }

    /// <summary>Prende no servidor o COMMIT de quem faz <paramref name="on"/> no escrow, até <see cref="ReleaseAsync"/>.</summary>
    private static async Task<NpgsqlConnection> HoldAsync(PgDatabase db, string on)
    {
        await db.ExecAsync($"""
            CREATE FUNCTION p418_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_advisory_xact_lock_shared({Gate}, 1); RETURN NULL; END $$;
            CREATE CONSTRAINT TRIGGER p418_gate AFTER {on} ON table_escrow DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION p418_gate();
            """);
        var c = await db.DataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand($"SELECT pg_advisory_lock({Gate}, 1)", c);
        await cmd.ExecuteNonQueryAsync();
        return c;
    }

    private static async Task ReleaseAsync(NpgsqlConnection gate)
    {
        await using var cmd = new NpgsqlCommand($"SELECT pg_advisory_unlock({Gate}, 1)", gate);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task WaitForLocksAsync(PgDatabase db, int waiting)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (await db.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < waiting)
        {
            Assert.True(DateTime.UtcNow < limit, "ninguém esperou a trava em 20 s");
            await Task.Delay(5);
        }
    }
}
