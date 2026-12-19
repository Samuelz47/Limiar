using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// M4-T2 de ponta a ponta: Matchmaker + mesas reais (relógio virtual, humanos headless que agem na hora, bots) com a
/// carteira, o escrow e o ledger no PostgreSQL. A <c>INV-02-LEDGER</c> é conferida a cada fim de mão pelo próprio
/// Matchmaker (o <see cref="MatchmakerHarness.DisposeAsync"/> falha se houver violação) e a INV-02 global é conferida
/// no banco no fim (04 B3, DoD da M4-T2).
/// </summary>
[Collection("pg")]
public sealed class PgMatchmakerTests(PgContainerFixture pg, ITestOutputHelper output)
{
    private const int Humans = 24;

    [Fact]
    public async Task INV_02_holds_in_the_database_after_1000_headless_hands()
    {
        await using var db = await pg.CreateAsync();
        var worker = new PersistenceWorker(db.DataSource, NullLogger<PersistenceWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        var h = new MatchmakerHarness(seed: 7, pg: db, historySink: (sink, registry) => new HandHistorySink(sink, worker, registry));
        var started = DateTime.UtcNow;
        try
        {
            var players = Enumerable.Range(0, Humans).Select(_ => h.User(Guid.NewGuid().ToString())).ToList();

            var hands = 0;
            while (hands < 1_000)
            {
                // Quem quebrou (ou saiu) volta: a mesa continua com humanos e o dinheiro continua girando.
                foreach (var p in players)
                    if (!h.Registry.TryGetSeat(p.UserId, out _))
                        await h.Matchmaker.JoinAsync(new JoinRequest(p, "rookie", 1_000));
                await h.AdvanceAsync(30_000);
                hands = Hands(h);
            }
            output.WriteLine($"{hands} mãos em {(DateTime.UtcNow - started).TotalSeconds:F1} s, {h.Registry.Tables.Count()} mesas");

            // Para tudo sem crash: drenagem = cash-out de todos no próximo HandCleanup (03 §7).
            await h.Matchmaker.DrainAsync();
            await h.AdvanceUntilAsync(() => !h.Registry.Tables.Any(), maxMs: 3_600_000);
            await h.SettleAsync();
        }
        finally
        {
            await h.DisposeAsync(); // falha se a INV-02-LEDGER acusou alguma mão
        }

        var granted = await db.GrantedAsync();
        Assert.Equal(Humans * MatchmakerHarness.Balance, granted);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        // INV-02 global no banco: Σ carteiras + Σ bancas = Σ concedido (escrow vazio depois da drenagem).
        Assert.Equal(granted, await db.ChipsInSystemAsync());
        // Cada saldo é a soma dos próprios lançamentos (ledger íntegro).
        Assert.Equal(0, await db.ScalarAsync("""
            SELECT count(*) FROM wallets w
            WHERE w.balance <> (SELECT COALESCE(SUM(delta), 0) FROM chip_ledger l WHERE l.user_id = w.user_id)
            """));
        Assert.Equal(0, await db.ScalarAsync("""
            SELECT count(*) FROM house_accounts a
            WHERE a.balance <> (SELECT COALESCE(SUM(delta), 0) FROM house_ledger l WHERE l.tier = a.tier)
            """));
        // O ledger de cada mesa fecha em zero: tudo o que entrou saiu.
        Assert.Equal(0, await db.ScalarAsync("""
            SELECT count(*) FROM (
              SELECT ref_id, SUM(delta) s FROM (
                SELECT ref_id, delta FROM chip_ledger WHERE reason IN ('table_buyin', 'table_cashout')
                UNION ALL SELECT ref_id, delta FROM house_ledger) x
              GROUP BY ref_id HAVING SUM(delta) <> 0) y
            """));

        // hand_history pelo PersistenceWorker, fora do loop: uma linha por mão, com o resumo.
        await worker.FlushAsync();
        await worker.StopAsync(CancellationToken.None);
        var played = Hands(h);
        Assert.Equal(0, worker.Dropped);
        Assert.Equal(played, await db.ScalarAsync("SELECT count(*) FROM hand_history"));
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM hand_history WHERE NOT (summary ? 'events') OR limit_value NOT BETWEEN 5 AND 12"));
        // M4-T13: cada mão diz qual conta estava em cada assento participante (os jobs de 04 A5 atribuem por aqui), e só
        // contas reais (bots com userId null).
        Assert.Equal(0, await db.ScalarAsync("""
            SELECT count(*) FROM hand_history h
             WHERE jsonb_array_length(h.summary->'seats') <> jsonb_array_length(h.summary->'events'->0->'data'->'participants')
            """));
        Assert.True(await db.ScalarAsync("""
            SELECT count(*) FROM hand_history h, jsonb_array_elements(h.summary->'seats') s
             WHERE (s->>'userId') IN (SELECT id::text FROM users) AND NOT (s->>'bot')::boolean
            """) > 0);
        Assert.Equal(0, await db.ScalarAsync("""
            SELECT count(*) FROM hand_history h, jsonb_array_elements(h.summary->'seats') s
             WHERE (s->>'bot')::boolean AND s->>'userId' IS NOT NULL
            """));
    }

    [Fact]
    public async Task LED_05_crash_with_active_tables_returns_every_escrow_on_boot()
    {
        await using var db = await pg.CreateAsync();
        var h = new MatchmakerHarness(seed: 11, pg: db);
        foreach (var p in Enumerable.Range(0, 7).Select(_ => h.User(Guid.NewGuid().ToString())).ToList())
            await h.Matchmaker.JoinAsync(new JoinRequest(p, "rookie", 800));
        await h.AdvanceUntilAsync(() => Hands(h) >= 20);
        await h.AdvanceUntilAsync(() => h.Registry.Tables.Any(t => t.Actor.Current.State.Phase == TablePhase.InHand));

        // Queda no meio da mão: as mesas morrem sem cash-out.
        await h.Matchmaker.DisposeAsync();
        Assert.NotEqual(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        var granted = await db.GrantedAsync();

        // Boot: o serviço de recuperação roda antes de qualquer conexão.
        var recovery = new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), NullLogger<EscrowRecoveryService>.Instance);
        await recovery.StartingAsync(CancellationToken.None);

        Assert.True(recovery.Report!.Refunded > 0);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(granted, await db.ChipsInSystemAsync()); // Σ carteiras + banca = antes da mão anulada
        Assert.Equal(recovery.Report.Refunded, await db.ScalarAsync("SELECT count(*) FROM wallet_operations WHERE kind = 'crash'"));
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
    }

    private static int Hands(MatchmakerHarness h) =>
        h.Sink.Updates.Sum(u => u.Events.Count(e => e is HandEnded));
}
