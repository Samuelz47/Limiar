using System.Globalization;
using Limiar.Contracts;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #192 (P-418 e P-417), <c>docs/reviews/m4-191-192-security-review.md</c> (D-155): commits de um processo
/// morto, de todos os tipos, que saem antes, durante e depois do crash recovery.
/// </summary>
[Collection("pg")]
public sealed class Review192SecurityTests(PgContainerFixture pg)
{
    private const int Gate = 192;

    /// <summary>
    /// Oito mesas mortas com jogadores e bots, algumas com fichas perdidas de verdade. Em cada uma, no máximo um commit em voo: fim
    /// de mão, recompra, cash-out ou buy-in. Uns saem durante o boot, outros só depois dele. Cada escrow é pago uma vez, pelo boot,
    /// pela devolução pedida pelo anúncio (dois pedidos juntos) ou pelo boot seguinte; todo 4404 traz a perda real da mesa.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SEC_R192_dead_commits_landing_around_the_boot_are_paid_once_and_alerts_carry_only_the_real_loss(int seed)
    {
        await using var db = await pg.CreateAsync();
        await using var h = new MatchmakerHarness((ulong)seed, pg: db);
        var random = new Random(seed);
        await db.ExecAsync($"""
            CREATE FUNCTION r192_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF current_setting('limiar.dead', true) = '1' THEN
                PERFORM pg_advisory_xact_lock_shared({Gate}, substr(COALESCE(NEW.table_id, OLD.table_id), 6)::int);
              END IF;
              RETURN NULL;
            END $$;
            CREATE CONSTRAINT TRIGGER r192_gate AFTER INSERT OR UPDATE OR DELETE ON table_escrow DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION r192_gate();
            """);
        await using var deadSource = LimiarDbContext.CreateDataSource(
            new NpgsqlConnectionStringBuilder(db.ConnectionString) { Options = "-c limiar.dead=1" }.ConnectionString);
        var deadLedger = new LedgerService(deadSource, TimeSpan.FromSeconds(60));
        IWalletService dead = new PgWalletService(deadLedger);

        var losses = new Dictionary<string, long>();
        var players = new List<string>();
        var flying = new List<Task>();
        var gates = new List<(NpgsqlConnection Connection, int Table, bool AfterBoot)>();
        for (var t = 0; t < 8; t++)
        {
            var table = $"morta{t}";
            var seats = random.Next(2, 5);
            for (var s = 0; s < seats; s++)
                await BuyInAsync(db.Wallet, table, s, bot: s > 0 && random.Next(3) == 0);
            losses[table] = random.Next(2) * 10 * (t + 1);
            if (losses[table] > 0)
            {
                await BuyInAsync(db.Wallet, table, 5, bot: false);
                Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(table, 5, 500 - losses[table], $"cashout:{table}:5:1"))).Ok);
            }

            var kind = random.Next(5);
            if (kind == 4) continue; // nada em voo
            var gate = await db.DataSource.OpenConnectionAsync();
            await ExecAsync(gate, $"SELECT pg_advisory_lock({Gate}, {t})");
            gates.Add((gate, t, AfterBoot: kind == 3 && random.Next(2) == 0)); // só o buy-in: os outros seguram o boot
            flying.Add(kind switch
            {
                0 => deadLedger.PersistHandAsync(table, 7, [(0, 700), (1, 300)]),
                1 => dead.TopUpAsync(new TopUpRequest(table, 0, 200, $"rebuy:{table}")).AsTask(),
                2 => dead.CashOutAsync(new CashOutRequest(table, 1, 500, $"cashout:{table}:1:2")).AsTask(),
                _ => BuyInAsync(dead, table, 4, bot: false),
            });
        }
        await UntilAsync(async () => flying.Any(f => f.IsCompleted) || await WaitingAsync(db) == flying.Count);
        await Task.WhenAll(flying.Where(f => f.IsCompleted)); // operação que falhou antes de esperar: o erro dela, não "não aconteceu"
        Assert.DoesNotContain(flying, f => f.IsCompleted);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log);
        var boot = recovery.StartingAsync(CancellationToken.None);
        foreach (var gate in gates.Where(g => !g.AfterBoot).OrderBy(_ => random.Next()))
        {
            await Task.Delay(random.Next(60));
            await ExecAsync(gate.Connection, $"SELECT pg_advisory_unlock({Gate}, {gate.Table})");
        }
        await boot;
        foreach (var gate in gates.Where(g => g.AfterBoot))
            await ExecAsync(gate.Connection, $"SELECT pg_advisory_unlock({Gate}, {gate.Table})");
        await Task.WhenAll(flying);

        // Só o buy-in que apareceu depois da listagem pode ter sobrado; o anúncio de cada jogador o devolve, com dois pedidos juntos.
        Assert.All(await db.Escrow.ListAsync(), e => Assert.Equal(4, e.Seat));
        await Task.WhenAll(players.Concat(players).Select(p => Task.Run(() => h.Matchmaker.ReturnOrphanEscrowAsync(p))));
        Assert.Empty(await db.Escrow.ListAsync());
        await new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log).StartingAsync(CancellationToken.None);

        foreach (var (table, loss) in losses)
        {
            Assert.Equal(new TableLedgerAudit(loss, 0), await db.Wallet.AuditTableAsync(table));
            var alerts = Alerts(log.Entries.Concat(h.Log.Entries), table);
            Assert.All(alerts, a => Assert.Equal(loss, a));
            Assert.Equal(loss > 0, alerts.Length > 0);
        }
        Assert.Equal(await db.GrantedAsync() - losses.Values.Sum(), await db.ChipsInSystemAsync());
        foreach (var gate in gates) await gate.Connection.DisposeAsync();

        async Task BuyInAsync(IWalletService wallet, string table, int seat, bool bot)
        {
            var owner = EscrowOwner.Bot;
            if (!bot)
            {
                // O buy-in em voo cria o jogador enquanto o laço segue para a próxima mesa: `players[^1]` podia ser o do outro (D-179).
                var user = await db.NewUserAsync(1_000);
                lock (players) players.Add(user);
                owner = EscrowOwner.User(user);
            }
            Assert.True((await wallet.BuyInAsync(new BuyInRequest(table, seat, "rookie", owner, 500, $"buyin:{table}:{seat}:x"))).Ok);
        }
    }

    /// <summary>
    /// SEC-R192-01 (P-437), corrigido: o <c>UPDATE</c> do fim de mão do processo morto ainda está <b>executando</b>, com um assento
    /// já gravado e o outro não, quando o boot começa. O boot espera ele terminar e cada um recebe o stack da mão gravada, sem 4404.
    /// Antes, um assento saía pelo stack antigo e o outro pelo novo (300 fichas a mais ou a menos).
    /// </summary>
    [Theory]
    [InlineData(300, 900)]
    [InlineData(900, 300)]
    public async Task SEC_R192_01_hand_update_still_running_during_the_boot_is_waited_for_and_pays_a_single_hand(long first, long second)
    {
        await using var db = await pg.CreateAsync();
        var users = new[] { await db.NewUserAsync(1_000), await db.NewUserAsync(1_000) };
        for (var seat = 0; seat < 2; seat++)
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("morta", seat, "rookie", EscrowOwner.User(users[seat]), 600, $"buyin:morta:{seat}:x"))).Ok);
        await db.ExecAsync($"""
            CREATE FUNCTION r192_slow() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_advisory_xact_lock_shared({Gate}, 1); RETURN NEW; END $$;
            CREATE TRIGGER r192_slow BEFORE UPDATE ON table_escrow FOR EACH ROW EXECUTE FUNCTION r192_slow();
            """);
        await using var gate = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(gate, $"SELECT pg_advisory_lock({Gate}, 1)");
        var hand = db.Escrow.PersistHandAsync("morta", 1, [new(1, second), new(0, first)]).AsTask(); // alcança o assento 1 primeiro
        await UntilAsync(async () => await WaitingAsync(db) == 1); // parado nele; o recovery começa pelo 0

        var log = new ListLogger<EscrowRecoveryService>();
        var boot = new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log).StartingAsync(CancellationToken.None);
        await UntilAsync(async () => await WaitingAsync(db) == 2);
        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, 1)");
        await Task.WhenAll(hand, boot);

        Assert.Equal((400 + first, 400 + second), (await db.Wallet.GetBalanceAsync(users[0]), await db.Wallet.GetBalanceAsync(users[1])));
        Assert.Empty(Alerts(log.Entries, "morta"));
        Assert.Empty(await db.Escrow.ListAsync());
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>O assento da mesa morta mudou de dono entre a leitura e a trava: a devolução pedida para um não paga ninguém.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SEC_R192_refund_never_pays_a_seat_that_changed_owner(bool postgres)
    {
        await using var db = await pg.CreateAsync();
        await using var h = new MatchmakerHarness(pg: postgres ? db : null);
        IWalletService wallet = postgres ? db.Wallet : h.Wallet;
        IEscrowStore escrow = postgres ? db.Escrow : h.Escrow;
        var (a, b) = (h.User(Guid.NewGuid().ToString(), balance: 1_000).UserId, h.User(Guid.NewGuid().ToString(), balance: 1_000).UserId);
        Assert.True((await wallet.BuyInAsync(new BuyInRequest("morta", 0, "rookie", EscrowOwner.User(a), 600, "buyin:morta:0:a"))).Ok);
        var refund = CashOutRequest.RefundOf((await escrow.FindByUserAsync(a))!);
        Assert.True((await wallet.CashOutAsync(new CashOutRequest("morta", 0, 600, "cashout:morta:0:1"))).Ok);
        Assert.True((await wallet.BuyInAsync(new BuyInRequest("morta", 0, "rookie", EscrowOwner.User(b), 500, "buyin:morta:0:b"))).Ok);

        Assert.Equal(ErrorCodes.NotSeated, (await wallet.CashOutAsync(refund)).Code);
        Assert.Equal((1_000L, 500L), (await wallet.GetBalanceAsync(a), await wallet.GetBalanceAsync(b)));
        Assert.Equal(500, (await escrow.FindByUserAsync(b))!.Stack);
    }

    private static long[] Alerts(IEnumerable<(Microsoft.Extensions.Logging.LogLevel, string Message, Exception?)> entries, string table)
    {
        var prefix = $"ALERTA INV-02 mesa {table}: ";
        return [.. entries.Where(e => e.Message.StartsWith(prefix, StringComparison.Ordinal))
            .Select(e => long.Parse(e.Message[prefix.Length..e.Message.IndexOf(" fichas", StringComparison.Ordinal)], CultureInfo.InvariantCulture))];
    }

    private static Task<long> WaitingAsync(PgDatabase db) =>
        db.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < limit, "não aconteceu em 20 s");
            await Task.Delay(5);
        }
    }

    private static async Task ExecAsync(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }
}
