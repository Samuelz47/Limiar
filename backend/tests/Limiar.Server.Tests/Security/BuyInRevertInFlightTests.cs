using Limiar.Contracts;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// P-137 (SEC-FX-02) no PostgreSQL real, com o COMMIT do buy-in <b>de fato em voo</b>: um gatilho adiado prende o COMMIT no
/// servidor até o teste soltar uma trava, e ignora o cancelamento do cliente (como um disco travado). O cliente perde a
/// resposta e a conexão; o banco termina o commit depois. Sinais vêm do <c>pg_locks</c>, nunca de espera fixa.
/// </summary>
[Collection("pg")]
public sealed class BuyInRevertInFlightTests(PgContainerFixture pg)
{
    private const string Table = "p137t1";
    private const int Gate = 137; // pg_advisory_lock(137, 1): espaço de dois int4, separado das chaves (bigint)

    /// <summary>Prende o COMMIT de todo buy-in da conta (INSERT no escrow) enquanto não for descartado.</summary>
    private sealed class CommitGate(NpgsqlConnection holder) : IAsyncDisposable
    {
        public static async Task<CommitGate> CloseAsync(PgDatabase db, string userId)
        {
            await db.ExecAsync($"""
                CREATE FUNCTION p137_gate() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  LOOP
                    BEGIN
                      PERFORM pg_advisory_xact_lock_shared({Gate}, 1);
                      RETURN NULL;
                    EXCEPTION WHEN query_canceled THEN NULL; -- o COMMIT já foi enviado: o cliente não o desfaz
                    END;
                  END LOOP;
                END $$;
                CREATE CONSTRAINT TRIGGER p137_gate AFTER INSERT ON table_escrow DEFERRABLE INITIALLY DEFERRED
                  FOR EACH ROW WHEN (NEW.user_id = '{userId}') EXECUTE FUNCTION p137_gate();
                """);
            var c = await db.DataSource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand($"SELECT pg_advisory_lock({Gate}, 1)", c);
            await cmd.ExecuteNonQueryAsync();
            return new CommitGate(c);
        }

        public async Task OpenAsync()
        {
            await using var cmd = new NpgsqlCommand($"SELECT pg_advisory_unlock({Gate}, 1)", holder);
            await cmd.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync() => await holder.DisposeAsync(); // devolver ao pool solta a trava de sessão
    }

    private static Task<long> CommitsHeldAsync(PgDatabase db) => LocksAsync(db, $"NOT granted AND classid = {Gate} AND objsubid = 2");

    /// <summary>Operações esperando a trava de uma chave (bigint: <c>objsubid = 1</c>).</summary>
    private static Task<long> WaitingForKeyAsync(PgDatabase db) => LocksAsync(db, "NOT granted AND objsubid = 1");

    private static Task<long> LocksAsync(PgDatabase db, string where) => db.ScalarAsync($"""
        SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND {where}
          AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
        """);

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < limit, "condição não ocorreu em 20 s");
            await Task.Delay(5);
        }
    }

    private static BuyInRequest BuyIn(string user, string key, int seat = 0) => new(Table, seat, "rookie", EscrowOwner.User(user), 600, key);

    private static async Task AssertUndoneAsync(PgDatabase db, string user, string table, long balance)
    {
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE user_id = '{user}'")); // sem escrow órfão
        Assert.Equal(balance, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"));
        var audit = await db.Wallet.AuditTableAsync(table);
        Assert.Equal(audit.EscrowTotal, audit.LedgerNet); // INV-02-LEDGER
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    // ------------------------------------------------------------------ o estorno chega com o commit em voo

    [Fact]
    public async Task P_137_revert_waits_for_the_buy_in_commit_in_flight_and_pays_it_back()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(10_000);
        await using var gate = await CommitGate.CloseAsync(db, a);
        var request = BuyIn(a, "buyin:p137:0:x");

        var debit = db.Wallet.BuyInAsync(request).AsTask();
        await WaitForAsync(async () => await CommitsHeldAsync(db) == 1);
        Assert.Null(await db.Escrow.GetAsync(Table, 0)); // o que o estorno lia antes da correção (NOT_SEATED)

        var revert = db.Wallet.CashOutAsync(CashOutRequest.RevertOf(request)).AsTask();
        await WaitForAsync(async () => await WaitingForKeyAsync(db) == 1);
        Assert.False(revert.IsCompleted);

        await gate.OpenAsync();
        Assert.True((await debit).Ok);
        Assert.Equal(WalletResult.Success(10_000), await revert);
        await AssertUndoneAsync(db, a, Table, 10_000);
        Assert.Equal([("buyin:p137:0:x", -600L), ("revert:buyin:p137:0:x", 600L)],
            (await db.TableLedgerAsync()).Select(e => (e.IdempotencyKey, e.Delta)));
    }

    /// <summary>O cenário inteiro do SEC-FX-02: 3 tentativas esgotadas, quarentena, repetições com o commit ainda em voo.</summary>
    [Fact]
    public async Task P_137_exhausted_buy_in_stays_quarantined_until_the_commit_in_flight_lands_and_is_paid_back()
    {
        await using var db = await pg.CreateAsync();
        var fast = new PgWalletService(new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(400)));
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: _ => fast) { HumansPlay = false };
        var other = await h.SeatAsync(Guid.NewGuid().ToString(), buyIn: 1000);
        var a = h.User(Guid.NewGuid().ToString());
        await using var gate = await CommitGate.CloseAsync(db, a.UserId);

        await Assert.ThrowsAnyAsync<Exception>(() => h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600)));
        Assert.Equal(1, await CommitsHeldAsync(db)); // o cliente desistiu; o COMMIT continua no servidor
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);

        for (var i = 0; i < 2; i++) // 1 s e 2 s: o estorno espera a chave do buy-in e não responde NOT_SEATED
        {
            h.Clock.AdvanceTo(h.Clock.NextDueMs!.Value);
            await h.SettleAsync();
            Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        }
        Assert.Equal(1, await CommitsHeldAsync(db));

        await gate.OpenAsync();
        await WaitForAsync(async () => await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE user_id = '{a.UserId}'") == 1);
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 60_000);
        await AssertUndoneAsync(db, a.UserId, other.TableId, MatchmakerHarness.Balance);

        var again = await h.JoinAsync(a, 600); // nem ele nem o assento ficam presos em ALREADY_SEATED
        Assert.Equal((JoinStatus.Seated, other.TableId), (again.Status, again.Seat!.TableId));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal((0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.SuspendedTables));
    }

    // ------------------------------------------------------------------ o estorno chega antes de o buy-in tomar a trava

    [Fact]
    public async Task P_137_buy_in_queued_behind_its_revert_is_refused_without_debit()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(10_000);
        var request = BuyIn(a, "buyin:p137:0:y");
        var reverting = CashOutRequest.RevertOf(request);

        // A chave revert: presa segura o estorno já com a trava da chave original; o buy-in entra na fila atrás dele.
        await using var holder = await db.DataSource.OpenConnectionAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"SELECT pg_advisory_xact_lock(hashtextextended('{reverting.IdempotencyKey}', 0))", holder, tx))
            await hold.ExecuteNonQueryAsync();
        var revert = db.Wallet.CashOutAsync(reverting).AsTask();
        await WaitForAsync(async () => await WaitingForKeyAsync(db) == 1);
        var debit = db.Wallet.BuyInAsync(request).AsTask();
        await WaitForAsync(async () => await WaitingForKeyAsync(db) == 2);
        await tx.CommitAsync();

        Assert.Equal(ErrorCodes.NotSeated, (await revert).Code);
        Assert.Equal((false, ErrorCodes.ServerDraining, true), ((await debit).Ok, (await debit).Code, (await debit).Replayed));
        await AssertUndoneAsync(db, a, Table, 10_000);
        Assert.Empty(await db.TableLedgerAsync());
        Assert.Equal(1, await db.ScalarAsync(
            $"SELECT count(*) FROM wallet_operations WHERE idempotency_key = '{request.IdempotencyKey}' AND kind = 'buyin' AND outcome = 'SERVER_DRAINING'"));
    }

    /// <summary>
    /// Pelo Matchmaker, em memória e no PostgreSQL: as 3 tentativas falham sem chegar ao banco, a quarentena libera o assento e
    /// só então uma delas chega. Humano (buy-in) e bot (preenchimento).
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task P_137_buy_in_attempt_landing_after_the_seat_was_released_moves_nothing(bool postgres, bool bot)
    {
        await using var db = postgres ? await pg.CreateAsync() : null;
        BuyInRequest? lost = null;
        IWalletService? inner = null;
        var faults = Matchmaker.WalletAttempts;
        var armed = false;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => new LostBuyInWallet(inner = w, r =>
        {
            if (!armed || (r.Owner == EscrowOwner.Bot) != bot || faults == 0) return false;
            faults--;
            lost = r;
            return true;
        })) { HumansPlay = false };
        var other = await h.SeatAsync(Guid.NewGuid().ToString(), buyIn: 1000);
        var a = h.User(Guid.NewGuid().ToString());
        armed = true;

        if (bot) await h.AdvanceUntilAsync(() => faults == 0);
        else await Assert.ThrowsAnyAsync<Exception>(() => h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600)));
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 60_000);

        var late = await inner!.BuyInAsync(lost!);
        Assert.Equal((false, ErrorCodes.ServerDraining, true), (late.Ok, late.Code, late.Replayed));

        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(a, 600)).Status);
        await h.SettleAsync();
        var audit = await inner.AuditTableAsync(other.TableId);
        Assert.Equal(audit.EscrowTotal, audit.LedgerNet);
        Assert.Equal(MatchmakerHarness.Balance - 600, await inner.GetBalanceAsync(a.UserId));
        if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
        else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal((0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.SuspendedTables));
    }

    // ------------------------------------------------------------------ travas

    /// <summary>
    /// Ordem única das travas (03 §5 regra 5): buy-in, estorno, recompra, estorno da recompra, cash-out, fim de mão e crash
    /// recovery disputando os mesmos assentos e contas, com a trava de instância tomada. O <c>LedgerService</c> repete sozinho
    /// um deadlock, então o teste conta os que o PostgreSQL detectou.
    /// </summary>
    [Fact]
    public async Task P_137_concurrent_ledger_operations_never_deadlock_and_leave_no_orphan_escrow()
    {
        const int seats = 6, rounds = 15;
        await using var db = await pg.CreateAsync();
        var users = new string[seats];
        for (var i = 0; i < seats; i++) users[i] = await db.NewUserAsync(10_000);
        await using var instance = await db.DataSource.OpenConnectionAsync();
        await using (var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(1280141617, 1)", instance)) // 0x4C4D6931 (03 §5 regra 4)
            Assert.Equal(true, await cmd.ExecuteScalarAsync());

        for (var round = 0; round < rounds; round++)
        {
            var table = $"p137r{round}"; // o id de mesa nunca se repete (SEC-M4L-02): ele vai na chave do crash recovery
            // Stacks de 600 (buy-in) ou 700 (com a recompra): o cash-out de 700 só paga um escrow inteiro, então nada é forfeit.
            var work = new List<Task>();
            for (var s = 0; s < seats; s++)
            {
                var (seat, n) = (s, round);
                var human = BuyIn(users[seat], $"buyin:c:{seat}:{n}", seat) with { TableId = table };
                var rival = new BuyInRequest(table, seat, "rookie", EscrowOwner.Bot, 600, $"botbuyin:c:{seat}:{n}");
                var topUp = new TopUpRequest(table, seat, 100, $"rebuy:c:{seat}:{n}");
                work.Add(Run(() => db.Wallet.BuyInAsync(human)));
                work.Add(Run(() => db.Wallet.CashOutAsync(CashOutRequest.RevertOf(human))));
                work.Add(Run(() => db.Wallet.BuyInAsync(rival)));
                work.Add(Run(() => db.Wallet.CashOutAsync(CashOutRequest.RevertOf(rival))));
                work.Add(Run(() => db.Wallet.TopUpAsync(topUp)));
                work.Add(Run(() => db.Wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)));
                work.Add(Run(() => db.Wallet.CashOutAsync(new CashOutRequest(table, seat, 700, $"cashout:c:{seat}:{n}"))));
            }
            work.Add(db.Ledger.PersistHandAsync(table, 1, [.. Enumerable.Range(0, seats).Select(i => (i, 0L, (long?)0))]));
            if (round % 3 == 0) work.Add(db.Ledger.RecoverEscrowAsync());
            await Task.WhenAll(work).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());

            await db.Ledger.RecoverEscrowAsync(); // o que o cash-out não pagou volta inteiro; a próxima rodada começa vazia
            Assert.Empty(await db.Escrow.ListAsync());
            Assert.Equal(new TableLedgerAudit(0, 0), await db.Wallet.AuditTableAsync(table));
        }

        // As estatísticas de cada conexão só saem dela ociosa ou ao fechar: fecha o pool e lê de fora.
        await instance.CloseAsync();
        db.DataSource.Clear();
        await WaitForAsync(async () => await db.ScalarAsync(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()") == 0);
        Assert.Equal(0, await db.ScalarAsync("SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()"));

        static Task Run(Func<ValueTask<WalletResult>> op) => Task.Run(async () => await op());
    }

    /// <summary>Buy-in que lança sem chegar à carteira quando <paramref name="lose"/> diz que sim.</summary>
    private sealed class LostBuyInWallet(IWalletService inner, Func<BuyInRequest, bool> lose) : IWalletService
    {
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) =>
            lose(request) ? throw new TimeoutException("sem resposta") : inner.BuyInAsync(request, ct);

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }
}
