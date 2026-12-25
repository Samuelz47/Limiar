using System.Globalization;
using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #196 (P-437 = SEC-R192-01), <c>docs/reviews/m4-196-198-security-review.md</c> (D-160): o crash recovery
/// espera as escritas que o processo morto deixou em andamento em <c>table_escrow</c>, e o que ainda resta depois dessa espera.
/// </summary>
[Collection("pg")]
public sealed class Review196SecurityTests(PgContainerFixture pg)
{
    private const string Dead = "morta";
    private const int Gate = 196;
    private const int DeleteGate = 1_000;
    private const int StartGate = 1_001;

    /// <summary>
    /// Oito mesas mortas, algumas com fichas perdidas de verdade, e em cada uma no máximo uma escrita em andamento: fim de mão parado
    /// num assento qualquer, fim de mão que o banco aborta ali, ou o COMMIT de um fim de mão, buy-in ou cash-out. Todas acabam durante a
    /// espera. O próprio boot paga tudo, cada mesa por <b>uma mão só</b> (a nova inteira ou, se abortou, a antiga inteira), e o 4404
    /// só leva a perda real.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SEC_R196_writes_running_at_the_crash_never_mix_two_hands(int seed)
    {
        await using var db = await pg.CreateAsync();
        var random = new Random(seed);
        await db.ExecAsync($"""
            CREATE TABLE r196_gate (table_id text PRIMARY KEY, id int, seat int);
            CREATE FUNCTION r196_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF current_setting('limiar.dead', true) = '1' THEN
                PERFORM pg_advisory_xact_lock_shared({Gate}, g.id) FROM r196_gate g
                  WHERE g.table_id = COALESCE(NEW.table_id, OLD.table_id) AND (TG_WHEN = 'AFTER') = (g.seat IS NULL)
                    AND (g.seat IS NULL OR g.seat = NEW.seat);
              END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER r196_running BEFORE UPDATE ON table_escrow FOR EACH ROW EXECUTE FUNCTION r196_gate();
            CREATE CONSTRAINT TRIGGER r196_commit AFTER INSERT OR UPDATE OR DELETE ON table_escrow DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION r196_gate();
            """);
        await using var deadSource = LimiarDbContext.CreateDataSource(
            new NpgsqlConnectionStringBuilder(db.ConnectionString) { Options = "-c limiar.dead=1" }.ConnectionString);
        var deadLedger = new LedgerService(deadSource, TimeSpan.FromSeconds(60));
        IWalletService dead = new PgWalletService(deadLedger);

        var losses = new Dictionary<string, long>();
        var expected = new Dictionary<string, long>(); // saldo final de cada jogador
        long house = 0;
        var flying = new List<Task>();
        var gates = new List<(NpgsqlConnection Connection, int Table, bool Abort)>();
        var starts = new List<Func<Task>>(); // só depois de todos sentados
        for (var t = 0; t < 8; t++)
        {
            var table = $"morta{t}";
            var kind = t < 5 ? t : random.Next(6); // cada tipo ao menos uma vez
            var seats = random.Next(2, 6);
            // O cash-out é sempre de jogador: o de um bot prende a banca, e outro esperaria por ela antes de escrever no escrow.
            // Cada assento passa uma quantia ao seguinte: a mão conserva fichas e nenhum stack fica igual ao de antes.
            var moved = Enumerable.Range(0, seats).Select(i => (long)(i + 1) * 40).ToArray();
            var after = Enumerable.Range(0, seats).Select(i => 500 - moved[i] + moved[(i + 1) % seats]).ToArray();
            for (var s = 0; s < seats; s++)
                await BuyInAsync(db.Wallet, table, s, bot: s > 0 && random.Next(3) == 0 && !(kind == 4 && s == 1), kind is 0 or 2 ? after[s] : 500);
            losses[table] = random.Next(2) * 10 * (t + 1);
            if (losses[table] > 0)
            {
                await BuyInAsync(db.Wallet, table, 5, bot: false, 500 - losses[table]);
                Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(table, 5, 500 - losses[table], $"cashout:{table}:5:1"))).Ok);
            }
            if (kind == 5) continue; // nada em andamento

            var gated = kind < 2 ? random.Next(seats).ToString(CultureInfo.InvariantCulture) : "NULL";
            await db.ExecAsync($"INSERT INTO r196_gate VALUES ('{table}', {t}, {gated})");
            var gate = await db.DataSource.OpenConnectionAsync();
            await ExecAsync(gate, $"SELECT pg_advisory_lock({Gate}, {t})");
            gates.Add((gate, t, Abort: kind == 1));
            var hand = Enumerable.Range(0, seats).OrderBy(_ => random.Next()).Select(s => (s, after[s])).ToArray();
            starts.Add(() => kind switch
            {
                0 or 2 => deadLedger.PersistHandAsync(table, 7, hand),
                1 => Assert.ThrowsAnyAsync<NpgsqlException>(() => deadLedger.PersistHandAsync(table, 7, hand)),
                3 => BuyInAsync(dead, table, 5, bot: false, 500),
                _ => dead.CashOutAsync(new CashOutRequest(table, 1, 500, $"cashout:{table}:1:2")).AsTask(),
            });
        }
        flying.AddRange(starts.Select(start => start()));
        await UntilAsync(async () => await WaitingAsync(db) == flying.Count);

        var log = new ListLogger<EscrowRecoveryService>();
        var recovery = Recovery(db.Ledger, db, log);
        var boot = recovery.StartingAsync(CancellationToken.None);
        await UntilAsync(async () => await WaitingAsync(db) == flying.Count + 1);
        foreach (var gate in gates.OrderBy(_ => random.Next()))
        {
            await Task.Delay(random.Next(40));
            if (gate.Abort)
                Assert.Equal(1, await db.ScalarAsync($"""
                    SELECT count(pg_terminate_backend(l.pid)) FROM pg_locks l JOIN pg_database d ON d.oid = l.database
                    WHERE d.datname = current_database() AND l.locktype = 'advisory' AND l.classid = {Gate} AND l.objid = {gate.Table} AND NOT l.granted
                    """));
            await ExecAsync(gate.Connection, $"SELECT pg_advisory_unlock({Gate}, {gate.Table})");
        }
        await boot;
        await Task.WhenAll(flying);

        Assert.Equal(0, recovery.Report!.Skipped);
        Assert.Empty(await db.Escrow.ListAsync());
        foreach (var (player, balance) in expected)
            Assert.Equal(balance, await db.Wallet.GetBalanceAsync(player));
        Assert.Equal(house, await db.Wallet.GetHouseBalanceAsync("rookie"));
        foreach (var (table, loss) in losses)
            Assert.Equal(loss > 0 ? [loss] : [], Alerts(log, table));
        Assert.Equal(await db.GrantedAsync() - losses.Values.Sum(), await db.ChipsInSystemAsync());
        foreach (var gate in gates) await gate.Connection.DisposeAsync();

        async Task BuyInAsync(IWalletService wallet, string table, int seat, bool bot, long final)
        {
            var owner = EscrowOwner.Bot;
            if (bot) house += final - 500;
            else
            {
                var player = await db.NewUserAsync(1_000);
                expected[player] = 500 + final;
                owner = EscrowOwner.User(player);
            }
            Assert.True((await wallet.BuyInAsync(new BuyInRequest(table, seat, "rookie", owner, 500, $"buyin:{table}:{seat}:{Guid.NewGuid():N}"))).Ok);
        }
    }

    /// <summary>
    /// O resíduo aceito na D-160: a mistura de duas mãos ainda acontece se o <c>UPDATE</c> só começa depois que o boot soltou o
    /// <c>LOCK</c> e já paga o assento 0, porque chegou nessa hora ou durante a espera, na fila atrás do <c>LOCK</c>
    /// (<paramref name="queued"/>). Nos dois, o 4404 sai com a diferença exata, positiva ou negativa, e nada além dela muda. O
    /// <c>UPDATE</c> que já executava não mistura mais (P-581): ver o teste seguinte.
    /// </summary>
    [Theory]
    [InlineData(false, 300, 900)]
    [InlineData(false, 900, 300)]
    [InlineData(true, 300, 900)]
    [InlineData(true, 900, 300)]
    public async Task SEC_R196_residual_mix_is_always_alerted_with_the_exact_value(bool queued, long first, long second)
    {
        await using var db = await pg.CreateAsync();
        var users = await SeatTwoAsync(db);
        await using var gate = await HoldHandAsync(db);
        var log = new ListLogger<EscrowRecoveryService>();
        var (hand, boot) = await MixAsync(db, gate, users, first, second, queued, TimeSpan.FromSeconds(5), log);
        await UntilAsync(async () => await WaitingAsync(db, "IN ('transactionid', 'tuple')") == 1); // o boot espera o assento 1
        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, 1)");
        await Task.WhenAll(hand, boot);

        var lost = 600 - second; // o assento 0 saiu com os 600 de antes da mão
        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("não terminou em", StringComparison.Ordinal));
        Assert.Equal((1_000L, 400 + second), (await db.Wallet.GetBalanceAsync(users[0]), await db.Wallet.GetBalanceAsync(users[1])));
        Assert.Equal([lost], Alerts(log, Dead));
        // O sinal da mistura para quem confere à mão (04 A7.3, regra 4): as chaves da mesa levam mãos diferentes.
        Assert.Equal([$"crash:{Dead}:0:0:{users[0]}", $"crash:{Dead}:1:1:{users[1]}"],
            (await db.TableLedgerAsync()).Select(l => l.IdempotencyKey).Where(k => k.StartsWith("crash:", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Empty(await db.Escrow.ListAsync());
        Assert.Equal(await db.GrantedAsync() - lost, await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// O <c>UPDATE</c> que já executava e passa do prazo (P-581): ele trava os assentos do menor para o maior, a mesma ordem do boot,
    /// então o boot nunca paga um assento pela mão velha com o outro já na nova. Ele cai na primeira linha sem pagar ninguém, e o
    /// boot seguinte paga a mão inteira, sem 4404. Antes, com o assento 1 no começo da lista, as duas mãos se misturavam.
    /// </summary>
    [Theory]
    [InlineData(300, 900)]
    [InlineData(900, 300)]
    public async Task SEC_R196_update_running_past_the_deadline_never_mixes_two_hands(long first, long second)
    {
        await using var db = await pg.CreateAsync();
        var users = await SeatTwoAsync(db);
        await using var gate = await HoldHandAsync(db);
        var hand = new LedgerService(db.DataSource, TimeSpan.FromSeconds(60)).PersistHandAsync(Dead, 1, [(1, second), (0, first)]);
        await UntilAsync(async () => await WaitingAsync(db) == 1); // parado no UPDATE do assento 1

        var log = new ListLogger<EscrowRecoveryService>();
        await Assert.ThrowsAnyAsync<Exception>(() =>
            Recovery(new LedgerService(db.DataSource, TimeSpan.FromSeconds(1)), db, log).StartingAsync(CancellationToken.None));
        Assert.Contains(log.Entries, e => e.Message.Contains("não terminou em", StringComparison.Ordinal));
        Assert.Equal(2, (await db.Escrow.ListAsync()).Count);

        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, 1)");
        Assert.Equal(2, await hand);
        await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Empty(Alerts(log, Dead));
        Assert.Equal((400 + first, 400 + second), (await db.Wallet.GetBalanceAsync(users[0]), await db.Wallet.GetBalanceAsync(users[1])));
        Assert.Empty(await db.Escrow.ListAsync());
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// A partida só segue enquanto não precisa da linha que o <c>UPDATE</c> prende: nela, a devolução também vence e a partida cai,
    /// sem alerta. O boot seguinte termina a mesa e dá o 4404 com a diferença exata, uma vez.
    /// </summary>
    [Fact]
    public async Task SEC_R196_boot_that_falls_on_the_stuck_row_leaves_the_alert_to_the_next_one()
    {
        await using var db = await pg.CreateAsync();
        var users = await SeatTwoAsync(db);
        await using var gate = await HoldHandAsync(db);
        var log = new ListLogger<EscrowRecoveryService>();
        var (hand, boot) = await MixAsync(db, gate, users, 300, 900, queued: false, TimeSpan.FromSeconds(3), log);
        await Assert.ThrowsAnyAsync<Exception>(() => boot);
        Assert.Empty(Alerts(log, Dead));
        Assert.Equal(1_000, await db.Wallet.GetBalanceAsync(users[0]));
        Assert.Single(await db.Escrow.ListAsync());

        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, 1)");
        await hand;
        for (var i = 0; i < 2; i++)
            await Recovery(db.Ledger, db, log).StartingAsync(CancellationToken.None);
        Assert.Equal([-300L], Alerts(log, Dead));
        Assert.Equal(1_300, await db.Wallet.GetBalanceAsync(users[1]));
        Assert.Equal(await db.GrantedAsync() + 300, await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// Força a mistura: o boot paga o assento 0 pela mão velha e, antes de ele chegar ao 1, o <c>UPDATE</c> da mão nova o trava e
    /// para nele (<see cref="Gate"/>, 1). Volta com o boot solto para esperar essa linha.
    /// </summary>
    private static async Task<(Task<int> Hand, Task Boot)> MixAsync(
        PgDatabase db, NpgsqlConnection gate, string[] users, long first, long second, bool queued, TimeSpan deadline, ListLogger<EscrowRecoveryService> log)
    {
        var seat1 = $"hashtextextended('crash:{Dead}:1:0:{users[1]}', 0)"; // a chave da devolução do assento 1 segura o boot antes dele
        await ExecAsync(gate, $"SELECT pg_advisory_lock({Gate}, {DeleteGate}), pg_advisory_lock({Gate}, {StartGate}), pg_advisory_lock({seat1})");
        await using var writer = await db.DataSource.OpenConnectionAsync();
        var hand = Task.FromResult(0);
        if (queued) await ExecAsync(writer, "BEGIN; LOCK TABLE table_escrow IN ROW EXCLUSIVE MODE");

        var boot = Recovery(new LedgerService(db.DataSource, deadline), db, log).StartingAsync(CancellationToken.None);
        if (queued)
        {
            await UntilAsync(async () => await WaitingAsync(db) == 1);
            StartHand();
            await UntilAsync(async () => await WaitingAsync(db, "= 'relation'") == 2); // na fila, atrás do LOCK
            await ExecAsync(writer, "ROLLBACK");
        }
        else
        {
            await UntilAsync(async () => await WaitingAsync(db, "= 'advisory'") == 1); // o boot pagando o assento 0
            StartHand();
        }
        await UntilAsync(async () => await WaitingAsync(db, "= 'advisory'") == 2); // e o UPDATE no começo, sem linha travada
        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, {StartGate})");
        await UntilAsync(async () => await WaitingAsync(db, "IN ('transactionid', 'tuple')") == 1); // o UPDATE espera o assento 0
        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, {DeleteGate})");
        await UntilAsync(async () => await WaitingAsync(db, "= 'advisory'") == 2); // o UPDATE no assento 1 e o boot antes dele
        await ExecAsync(gate, $"SELECT pg_advisory_unlock({seat1})");
        return (hand, boot);

        void StartHand() =>
            hand = new LedgerService(db.DataSource, TimeSpan.FromSeconds(60)).PersistHandAsync(Dead, 1, [(1, second), (0, first)]);
    }

    /// <summary>
    /// A trava na fila não derruba ninguém: um fim de mão espera a linha de outra transação, que por sua vez só escreve depois do
    /// <c>LOCK</c> entrar na fila. O PostgreSQL desfaz o ciclo pela ordem da fila, as duas escritas terminam e a espera também.
    /// </summary>
    [Fact]
    public async Task SEC_R196_queued_lock_never_deadlocks_the_writers_it_waits_for()
    {
        await using var db = await pg.CreateAsync();
        await SeatTwoAsync(db);
        await using var other = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(other, "BEGIN; SELECT 1 FROM table_escrow WHERE seat = 0 FOR UPDATE");
        var hand = new LedgerService(db.DataSource, TimeSpan.FromSeconds(60)).PersistHandAsync(Dead, 1, [(0, 900), (1, 300)]);
        await UntilAsync(async () => await WaitingAsync(db) == 1);
        var wait = db.Ledger.WaitForEscrowWritersAsync();
        await UntilAsync(async () => await WaitingAsync(db) == 2);

        await ExecAsync(other, "UPDATE table_escrow SET stack = stack WHERE seat = 0; COMMIT");
        Assert.Equal(2, await hand);
        Assert.True(await wait);
    }

    /// <summary>Quem só lê (o <c>pg_dump</c> do backup, a sessão de anúncio) não atrasa o boot.</summary>
    [Fact]
    public async Task SEC_R196_readers_do_not_delay_the_boot()
    {
        await using var db = await pg.CreateAsync();
        await using var reader = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(reader, "BEGIN; LOCK TABLE table_escrow IN ACCESS SHARE MODE; SELECT count(*) FROM table_escrow");
        Assert.True(await db.Ledger.WaitForEscrowWritersAsync());
    }

    private static EscrowRecoveryService Recovery(LedgerService ledger, PgDatabase db, ListLogger<EscrowRecoveryService> log) =>
        new(ledger, db.DataSource, new PersistenceOptions(), log);

    private static async Task<string[]> SeatTwoAsync(PgDatabase db)
    {
        var users = new[] { await db.NewUserAsync(1_000), await db.NewUserAsync(1_000) };
        for (var seat = 0; seat < 2; seat++)
            Assert.True((await db.Wallet.BuyInAsync(
                new BuyInRequest(Dead, seat, "rookie", EscrowOwner.User(users[seat]), 600, $"buyin:{Dead}:{seat}:x"))).Ok);
        return users;
    }

    /// <summary>
    /// Prende o <c>UPDATE</c> do assento 1 (chave 1) e, se tomadas, o <c>DELETE</c> do assento 0 (<see cref="DeleteGate"/>) e o
    /// começo do <c>UPDATE</c>, antes da primeira linha (<see cref="StartGate"/>).
    /// </summary>
    private static async Task<NpgsqlConnection> HoldHandAsync(PgDatabase db)
    {
        await db.ExecAsync($"""
            CREATE FUNCTION r196_hold() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF TG_OP = 'DELETE' THEN PERFORM pg_advisory_xact_lock_shared({Gate}, {DeleteGate}); RETURN OLD; END IF;
              IF TG_LEVEL = 'STATEMENT' THEN PERFORM pg_advisory_xact_lock_shared({Gate}, {StartGate}); RETURN NULL; END IF;
              PERFORM pg_advisory_xact_lock_shared({Gate}, 1);
              RETURN NEW;
            END $$;
            CREATE TRIGGER r196_start BEFORE UPDATE ON table_escrow FOR EACH STATEMENT EXECUTE FUNCTION r196_hold();
            CREATE TRIGGER r196_update BEFORE UPDATE ON table_escrow FOR EACH ROW WHEN (OLD.seat = 1) EXECUTE FUNCTION r196_hold();
            CREATE TRIGGER r196_delete BEFORE DELETE ON table_escrow FOR EACH ROW WHEN (OLD.seat = 0) EXECUTE FUNCTION r196_hold();
            """);
        var c = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(c, $"SELECT pg_advisory_lock({Gate}, 1)");
        return c;
    }

    /// <summary>Os valores dos 4404 da mesa, em ordem.</summary>
    private static long[] Alerts(ListLogger<EscrowRecoveryService> log, string table)
    {
        var prefix = $"ALERTA INV-02 mesa {table}: ";
        return [.. log.Entries.Where(e => e.Message.StartsWith(prefix, StringComparison.Ordinal))
            .Select(e => long.Parse(e.Message[prefix.Length..e.Message.IndexOf(" fichas", StringComparison.Ordinal)], CultureInfo.InvariantCulture))];
    }

    private static Task<long> WaitingAsync(PgDatabase db, string lockType = "IS NOT NULL") => db.ScalarAsync(
        $"SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND wait_event {lockType}");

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
