using Limiar.Contracts;
using Limiar.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// P-581 (D-207): a ordem das travas do ledger (03 §5 regra 5) no PostgreSQL real, com cada janela <b>forçada</b>, sem depender de
/// sorte. Quem espera quem vem de <c>pg_stat_activity</c>, nunca de espera fixa.
/// </summary>
[Collection("pg")]
public sealed class LedgerLockOrderTests(PgContainerFixture pg)
{
    private const string Table = "p581";
    private const int Gate = 581; // pg_advisory_lock(581, 1)

    /// <summary>
    /// O ciclo de três do <c>ci-backend</c>: o fim de mão segura o assento 0 e espera o 1; o cash-out do bot segura o 1 e espera a
    /// banca; o buy-in de outro bot segura a banca, já leu o assento 0 vazio e, no <c>INSERT</c>, espera o fim de mão, porque um
    /// rival gravou esse assento no meio. Com a trava do assento antes da conta, o rival espera e a janela não abre.
    /// </summary>
    [Fact]
    public async Task P_581_buy_in_never_waits_for_a_seat_while_holding_the_account()
    {
        await using var db = await pg.CreateAsync();
        var human = await db.NewUserAsync(10_000);
        // Só o fim de mão procura deadlock a tempo: a vítima é sempre ele, que não repete sozinho, e o 40P01 aparece no teste.
        await using var slow = Source(db, "deadlock_timeout=1min");
        await using var quick = Source(db, "deadlock_timeout=2s");
        var wallet = new PgWalletService(new LedgerService(slow, TimeSpan.FromSeconds(30)));
        var hands = new LedgerService(quick, TimeSpan.FromSeconds(30));
        Assert.True((await wallet.BuyInAsync(Bot(1, "leaver"))).Ok);

        // Para o buy-in do bot no assento 0 depois da leitura do assento e antes de o INSERT chegar ao índice.
        await db.ExecAsync($"""
            CREATE FUNCTION p581_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_advisory_xact_lock_shared({Gate}, 1); RETURN NEW; END $$;
            CREATE TRIGGER p581_gate BEFORE INSERT ON table_escrow
              FOR EACH ROW WHEN (NEW.owner_type = 'bot') EXECUTE FUNCTION p581_gate();
            """);
        await using var gate = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(gate, $"SELECT pg_advisory_lock({Gate}, 1)");
        var bot = wallet.BuyInAsync(Bot(0, "bot")).AsTask();
        await WaitingAsync(db, 1);

        var rival = wallet.BuyInAsync(new BuyInRequest(Table, 0, "rookie", EscrowOwner.User(human), 600, "buyin:p581:0:h")).AsTask();
        await UntilAsync(async () => rival.IsCompleted || await CountWaitingAsync(db) == 2);
        var waiting = await CountWaitingAsync(db);
        var leaver = wallet.CashOutAsync(new CashOutRequest(Table, 1, 600, "cashout:p581:1:1")).AsTask();
        await WaitingAsync(db, waiting + 1); // segura o assento 1 e espera a banca
        var hand = hands.PersistHandAsync(Table, 1, [(0, 600L), (1, 600L)]);
        await WaitingAsync(db, waiting + 2); // espera o assento 1

        await ExecAsync(gate, $"SELECT pg_advisory_unlock({Gate}, 1)");
        Assert.Equal(0, await hand); // o assento 1 saiu e o 0 entrou depois de a mão começar
        Assert.True((await leaver).Ok);
        Assert.True((await bot).Ok);
        Assert.Equal((false, ErrorCodes.AlreadySeated), ((await rival).Ok, (await rival).Code));

        Assert.Equal(10_000, await db.Wallet.GetBalanceAsync(human));
        Assert.Equal(new TableLedgerAudit(600, 600), await db.Wallet.AuditTableAsync(Table)); // INV-02-LEDGER
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// O fim de mão trava os assentos do menor para o maior, qualquer que seja a ordem da lista, das linhas na tabela ou do plano:
    /// enquanto espera o 0, não segura o 1.
    /// </summary>
    [Theory]
    [InlineData("enable_nestloop=on")]
    [InlineData("enable_nestloop=off")]
    [InlineData("enable_hashjoin=off -c enable_nestloop=off")]
    [InlineData("enable_indexscan=off -c enable_bitmapscan=off -c enable_indexonlyscan=off")] // sem índice, só o ORDER BY ordena (SEC-R245-01)
    public async Task P_581_hand_locks_the_seats_in_seat_order(string plan)
    {
        await using var db = await pg.CreateAsync();
        await using var source = Source(db, plan);
        for (var seat = 1; seat >= 0; seat--)
            Assert.True((await db.Wallet.BuyInAsync(Bot(seat, "s"))).Ok);
        await using var other = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(other, "BEGIN; SELECT 1 FROM table_escrow WHERE seat = 0 FOR UPDATE");
        var hand = new LedgerService(source, TimeSpan.FromSeconds(30)).PersistHandAsync(Table, 1, [(1, 300L), (0, 900L)]);
        await WaitingAsync(db, 1);

        await ExecAsync(other, "SELECT 1 FROM table_escrow WHERE seat = 1 FOR UPDATE"); // 40P01 se o fim de mão já o segura
        await ExecAsync(other, "COMMIT");
        Assert.Equal(2, await hand);
        Assert.Equal([(0, 900L, 1L), (1, 300L, 1L)], (await db.Ledger.ListEscrowAsync()).Select(e => (e.Seat, e.Stack, e.HandNumber)));
    }

    /// <summary>
    /// A trava em ordem não troca o valor lido: um estorno de recompra que grava enquanto o fim de mão espera é visto pela linha
    /// delta (P-146), e a mão atrasada continua sem efeito sobre uma mais nova.
    /// </summary>
    [Fact]
    public async Task P_581_hand_uses_the_row_as_it_is_after_the_wait()
    {
        await using var db = await pg.CreateAsync();
        for (var seat = 0; seat < 3; seat++)
            Assert.True((await db.Wallet.BuyInAsync(Bot(seat, "w"))).Ok);
        await using var other = await db.DataSource.OpenConnectionAsync();
        await ExecAsync(other, """
            BEGIN;
            UPDATE table_escrow SET stack = stack - 100 WHERE seat = 0;
            UPDATE table_escrow SET stack = 777, hand_number = 9 WHERE seat = 1;
            """);
        // Assento 0: delta com as duas mãos-base possíveis; só a 0 casa.
        var hand = db.Ledger.PersistHandAsync(Table, 5, [(2, 500L, null), (1, 1L, null), (0, 50L, 0L), (0, 70L, 4L)]);
        await WaitingAsync(db, 1);
        await ExecAsync(other, "COMMIT");

        Assert.Equal(2, await hand);
        Assert.Equal([(0, 550L, 5L), (1, 777L, 9L), (2, 500L, 5L)],
            (await db.Ledger.ListEscrowAsync()).Select(e => (e.Seat, e.Stack, e.HandNumber)));
    }

    /// <summary>
    /// PRV-04 / SEC-S1-177 / SEC-S1-185: débito coletivo (<c>BuyInGroupAsync</c>) em ordem de contas misturada concorrendo
    /// com estornos por assento (<c>RevertBuyInAsync</c>), recompras privadas (<c>TopUpAsync</c>) e a ordem de travas de
    /// compra/social (<c>users FOR SHARE → wallets FOR UPDATE</c>) nas mesmas contas, sem deadlock e com conservação exata.
    /// </summary>
    [Fact]
    public async Task PRV_04_group_buyin_revert_rebuy_and_wallet_lock_order_never_deadlock()
    {
        await using var db = await pg.CreateAsync();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        // Embaralha a ordem dos assentos (não monotônica nos UUIDs) para provar que users/wallets travam por id crescente.
        var reversed = ids.OrderByDescending(x => x).ToArray();
        foreach (var id in ids) await db.NewUserAsync(2_000, id);

        await using var ds = Source(db, "deadlock_timeout=500ms");
        var ledger = new LedgerService(ds, TimeSpan.FromSeconds(15), new AllowAllGate());

        for (var round = 0; round < 10; round++)
        {
            var tableId = $"prvlock{round}";
            var start = new PrivateStart(Guid.NewGuid(), tableId, reversed[0], FillWithBots: false,
                [.. reversed.Select((id, i) => new PrivatePlayer(id, $"P{i}", i == 0 ? PrivateEntryVia.Host : PrivateEntryVia.Link, [$"D{i}"], null))]);

            // 1. Débito coletivo + estornos em ordem reversa + compra/bloqueio travando users→wallets simultaneamente.
            var groupTask = ledger.BuyInGroupAsync(start, RoomTier.Rookie, 200);
            var revertTasks = Enumerable.Range(0, 4).Reverse().Select(seat =>
                ledger.RevertBuyInAsync(tableId, seat, RoomTier.Rookie, LedgerOwner.User(reversed[seat]), 200,
                    LedgerService.PrivateBuyInKey(start, seat), ErrorCodes.ServerDraining)).ToArray();
            var walletLockTask = Task.Run(async () =>
            {
                await using var c = await ds.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                await using (var u = new NpgsqlCommand("SELECT id FROM users WHERE id = ANY($1) ORDER BY id FOR SHARE", c, tx))
                {
                    u.Parameters.AddWithValue(ids);
                    await u.ExecuteNonQueryAsync();
                }
                await using (var w = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = ANY($1) ORDER BY user_id FOR UPDATE", c, tx))
                {
                    w.Parameters.AddWithValue(ids);
                    await w.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
            });

            var groupResult = await groupTask;
            await Task.WhenAll(revertTasks);
            await walletLockTask;

            // Se o grupo conseguiu debitar (antes de algum estorno) ou foi recusado (estorno chegou antes):
            // depois de todos os estornos, cada conta tem exatamente 2.000 e 0 escrows restam.
            if (groupResult.Refusal is null)
            {
                // Qualquer estorno que tenha rodado antes de o grupo gravar não deveria existir aqui; todos estornam.
                Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId}'"));
            }
            else
            {
                Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId}'"));
            }
            foreach (var id in ids)
                Assert.Equal(2_000, await ledger.GetBalanceAsync(id));
        }

        // 2. Grupo sentado + recompras privadas simultâneas + trava users→wallets concorrente (sem deadlock).
        var liveTable = "prvrebuy0";
        var liveStart = new PrivateStart(Guid.NewGuid(), liveTable, reversed[0], FillWithBots: false,
            [.. reversed.Select((id, i) => new PrivatePlayer(id, $"P{i}", i == 0 ? PrivateEntryVia.Host : PrivateEntryVia.Link, [$"D{i}"], null))]);
        Assert.Null((await ledger.BuyInGroupAsync(liveStart, RoomTier.Rookie, 200)).Refusal);

        var rebuys = Enumerable.Range(0, 4).Select(seat =>
            ledger.TopUpAsync(liveTable, seat, 200, $"rebuy:{reversed[seat]:D}:{Guid.NewGuid():D}", privateTable: true)).ToArray();
        var concurrentLock = Task.Run(async () =>
        {
            await using var c = await ds.OpenConnectionAsync();
            await using var tx = await c.BeginTransactionAsync();
            await using (var u = new NpgsqlCommand("SELECT id FROM users WHERE id = ANY($1) ORDER BY id FOR SHARE", c, tx))
            {
                u.Parameters.AddWithValue(ids);
                await u.ExecuteNonQueryAsync();
            }
            await using (var w = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = ANY($1) ORDER BY user_id FOR UPDATE", c, tx))
            {
                w.Parameters.AddWithValue(ids);
                await w.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });
        var rebuyResults = await Task.WhenAll(rebuys);
        await concurrentLock;
        Assert.All(rebuyResults, r => Assert.True(r.Ok));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    private sealed class AllowAllGate : IPrivateEntryGate
    {
        public Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct) =>
            Task.FromResult<PrivateEntryRefusal?>(null);
        public Task<PrivateEntryRefusal?> CheckRebuyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct) =>
            Task.FromResult<PrivateEntryRefusal?>(null);
    }

    private static BuyInRequest Bot(int seat, string nonce) => new(Table, seat, "rookie", EscrowOwner.Bot, 600, $"botbuyin:p581:{seat}:{nonce}");

    private static NpgsqlDataSource Source(PgDatabase db, string setting) =>
        LimiarDbContext.CreateDataSource(new NpgsqlConnectionStringBuilder(db.ConnectionString) { Options = $"-c {setting}" }.ConnectionString);

    private static Task<long> CountWaitingAsync(PgDatabase db) => db.ScalarAsync(
        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");

    private static Task WaitingAsync(PgDatabase db, long count) => UntilAsync(async () => await CountWaitingAsync(db) == count);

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
