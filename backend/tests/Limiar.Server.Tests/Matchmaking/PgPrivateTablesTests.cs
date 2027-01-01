using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// S1-T7a com PostgreSQL real: PRV-01, PRV-03 (savepoint, conta inativa e gate fechado), PRV-04 (commit sem resposta:
/// gravado, não gravado e em voo; quarentena, <c>IsBusy</c>, <c>IsAtAnyTable</c>, P-402 intocado e <c>LongHeldSeats</c>),
/// PRV-13 (recompra privada com gate no PG), PRV-19 (crash recovery) e PRV-20 (drain).
/// </summary>
[Collection("pg")]
public sealed class PgPrivateTablesTests(PgContainerFixture pg)
{
    private static PrivateTableOptions DefaultPrivate => new() { MaxTables = 50, StallSeconds = 15, MaxBotReplacements = 2 };

    private static PrivateStart MakeStart(Guid[] ids, bool fillWithBots = false, string? tableId = null) =>
        new(
            Guid.NewGuid(),
            tableId ?? PrivateStart.NewTableId(),
            ids[0],
            fillWithBots,
            [.. ids.Select((id, i) => new PrivatePlayer(
                id, $"Jog{i}", i == 0 ? PrivateEntryVia.Host : PrivateEntryVia.Link, [$"DEV{i}"], "198.51.100.1"))]);

    /// <summary>PRV-03 no PostgreSQL real: recusa do 4º jogador desfaz inclusive escrita da conferência (savepoint), conta inativa dá ENTRY_NOT_ALLOWED e sem gate recusa sempre.</summary>
    [Fact]
    public async Task PRV_03_pg_group_buyin_rolls_back_gate_write_on_refusal_and_closed_gate_refuses_all()
    {
        await using var db = await pg.CreateAsync();
        await db.ExecAsync("CREATE TABLE test_gate_entries (table_id text NOT NULL, user_id uuid NOT NULL)");

        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        await db.NewUserAsync(1_150, ids[0]);
        await db.NewUserAsync(200, ids[1]);
        await db.NewUserAsync(900, ids[2]);
        await db.NewUserAsync(0, ids[3]); // D sem saldo

        // 1. Sem IPrivateEntryGate (ClosedPrivateEntryGate): recusa entrada e recompra.
        var closedStart = MakeStart(ids);
        var closedRes = await db.Ledger.BuyInGroupAsync(closedStart, RoomTier.Rookie, 200);
        Assert.Equal(PrivateEntryRefusal.Group, closedRes.Refusal);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));

        // 2. Com gate que grava linha em test_gate_entries antes do saldo de D falhar: savepoint desfaz tudo!
        var writingGate = new RecordingGate("test_gate_entries");
        var ledger = new LedgerService(db.DataSource, privateGate: writingGate);
        var noBalanceRes = await ledger.BuyInGroupAsync(MakeStart(ids), RoomTier.Rookie, 200);
        Assert.Equal(new PrivateEntryRefusal(ids[3], PrivateEntryCodes.InsufficientBalance), noBalanceRes.Refusal);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM test_gate_entries"));
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM wallet_operations"));
        Assert.Equal(1_150, await ledger.GetBalanceAsync(ids[0]));
        Assert.Equal(200, await ledger.GetBalanceAsync(ids[1]));
        Assert.Equal(900, await ledger.GetBalanceAsync(ids[2]));
        Assert.Equal(0, await ledger.GetBalanceAsync(ids[3]));

        // 3. Conta suspensa/inativa dá ENTRY_NOT_ALLOWED e desfaz escrita do gate.
        await db.SetBalanceAsync(ids[3].ToString("D"), 500);
        await db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{ids[2]}'");
        var bannedRes = await ledger.BuyInGroupAsync(MakeStart(ids), RoomTier.Rookie, 200);
        Assert.Equal(new PrivateEntryRefusal(ids[2], PrivateEntryCodes.EntryNotAllowed), bannedRes.Refusal);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM test_gate_entries"));
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));

        // 4. Todos ativos e com saldo: grava 4 débitos + 4 escrows + 4 linhas do gate; recompra privada passa pelo gate.
        await db.ExecAsync($"UPDATE users SET status = 'active' WHERE id = '{ids[2]}'");
        var okStart = MakeStart(ids);
        var okRes = await ledger.BuyInGroupAsync(okStart, RoomTier.Rookie, 200);
        Assert.Null(okRes.Refusal);
        Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM test_gate_entries"));
        Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));

        // Sem gate (ClosedPrivateEntryGate): recompra privada é recusada sem gravar chave.
        var closedRebuy = await db.Ledger.TopUpAsync(okStart.TableId, 0, 200, $"rebuy:{ids[0]:D}:{Guid.NewGuid():D}", privateTable: true);
        Assert.Equal((LedgerStatus.Refused, PrivateEntryCodes.EntryNotAllowed), (closedRebuy.Status, closedRebuy.RefusalCode));

        // Com gate recusando por PRIVATE_LOSS_LIMIT: devolve o código sem gravar chave nem debitar.
        writingGate.RebuyRefusal = new PrivateEntryRefusal(ids[0], PrivateEntryCodes.PrivateLossLimit);
        var rebuyKey = $"rebuy:{ids[0]:D}:{Guid.NewGuid():D}";
        var refusedRebuy = await ledger.TopUpAsync(okStart.TableId, 0, 200, rebuyKey, privateTable: true);
        Assert.Equal((LedgerStatus.Refused, PrivateEntryCodes.PrivateLossLimit), (refusedRebuy.Status, refusedRebuy.RefusalCode));
        Assert.Null(await ledger.FindTopUpAsync(okStart.TableId, 0, 200, rebuyKey));

        // Com gate liberando: recompra debita 200.
        writingGate.RebuyRefusal = null;
        var okRebuy = await ledger.TopUpAsync(okStart.TableId, 0, 200, rebuyKey, privateTable: true);
        Assert.True(okRebuy.Ok);
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// PRV-04 no PostgreSQL real (caso 1: commit gravado sem resposta):
    /// 4 assentos em quarentena, <c>QuarantinedSeats == 4</c>, <c>IsBusy == true</c>, entrada pública/privada bloqueadas,
    /// P-402 não toca os escrows, outra mesa joga normalmente, após 5 min <c>LongHeldSeats == 4</c> e, quando o banco volta,
    /// cada conta é estornada uma única vez e as carteiras voltam intactas.
    /// </summary>
    [Fact]
    public async Task PRV_04_pg_commit_without_response_quarantines_all_four_blocks_reentry_and_reverts_once()
    {
        await using var db = await pg.CreateAsync();
        var ledger = new LedgerService(db.DataSource, privateGate: new AllowGate());
        var pgWallet = new PgWalletService(ledger);
        var pgEscrow = new PgEscrowStore(ledger);

        var fault = new CommitWithoutResponseWallet(pgWallet) { ThrowAfterGroupCommit = true, BlockCashOutsForTable = null };
        await using var h = new MatchmakerHarness(
            seed: 404,
            pg: db,
            privateTables: DefaultPrivate,
            wrapWallet: _ => fault,
            wrapEscrow: _ => pgEscrow);

        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var players = ids.Select(id => h.User(id.ToString("D"), balance: 1_000)).ToArray();
        var start = MakeStart(ids);
        fault.BlockCashOutsForTable = start.TableId;

        var res = await h.Matchmaker.StartAsync(start);
        Assert.Equal(PrivateStartResult.Failed, res);

        // Os 4 estão em quarentena; o commit gravou os 4 escrows (carteiras em 800).
        Assert.Equal(4, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(4, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{start.TableId}'"));
        foreach (var id in ids)
        {
            Assert.True(h.Matchmaker.IsBusy(id));
            Assert.Equal(800, await ledger.GetBalanceAsync(id));
        }

        // Nenhuma das 4 contas consegue entrar em mesa pública (ALREADY_SEATED) nem em nova privada (START_FAILED).
        var pubAttempt = await h.Matchmaker.JoinAsync(new JoinRequest(players[0], "rookie", 200));
        Assert.Equal(ErrorCodes.AlreadySeated, pubAttempt.ErrorCode);
        var privAttempt = await h.Matchmaker.StartAsync(MakeStart(ids));
        Assert.Equal(PrivateStartResult.Failed, privAttempt);

        // P-402 (escrow órfão) NÃO toca a mesa em quarentena deste processo.
        Assert.False(await h.Matchmaker.ReturnOrphanEscrowAsync(ids[0].ToString("D")));
        Assert.Equal(4, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{start.TableId}'"));

        // Enquanto os 4 estão em quarentena, outra mesa privada joga normalmente!
        var otherIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in otherIds) h.User(id.ToString("D"), balance: 1_000);
        var otherStart = MakeStart(otherIds);
        fault.ThrowAfterGroupCommit = false;
        Assert.True((await h.Matchmaker.StartAsync(otherStart)).Ok);
        await h.AdvanceUntilAsync(() => h.Sink.Updates.Where(u => u.TableId == otherStart.TableId).SelectMany(u => u.Events).OfType<HandEnded>().Any());

        // Passados 5 min (HeldSeatAlertMs), LongHeldSeats sobe para 4.
        await h.AdvanceAsync(Matchmaker.HeldSeatAlertMs + 1_000);
        Assert.Equal(4, h.Matchmaker.LongHeldSeats);

        // O banco volta a responder para os estornos: cada conta recebe 200 uma única vez.
        fault.BlockCashOutsForTable = null;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        await h.SettleAsync();

        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{start.TableId}'"));
        foreach (var id in ids)
        {
            Assert.False(h.Matchmaker.IsBusy(id));
            Assert.Equal(1_000, await ledger.GetBalanceAsync(id));
        }

        // Encerra a outra mesa e confere conservação global no banco.
        await h.Matchmaker.StopAsync();
        await h.AdvanceUntilAsync(() => h.Matchmaker.Status.Tables == 0);
        await h.SettleAsync();
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// PRV-04 no PostgreSQL real (casos 2 e 3: commit NÃO gravado + débito atrasado que chega depois do estorno; e estorno
    /// que chega com o débito em voo): 0 débitos líquidos, sem deadlock e todas as carteiras intactas.
    /// </summary>
    [Fact]
    public async Task PRV_04_pg_revert_before_delayed_group_debit_and_revert_while_debit_in_flight()
    {
        await using var db = await pg.CreateAsync();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids) await db.NewUserAsync(1_000, id);

        // Caso 2: commit não gravou; estorno do assento 2 chega antes e grava recusa na chave → BuyInGroupAsync atrasado
        // trava todas as 4 chaves 0..3 antes de consultar wallet_operations, vê a chave 2 usada e recusa o grupo inteiro!
        var ledger = new LedgerService(db.DataSource, privateGate: new AllowGate());
        var startLate = MakeStart(ids);
        var rev2 = await ledger.RevertBuyInAsync(
            startLate.TableId, 2, RoomTier.Rookie, LedgerOwner.User(ids[2]), 200,
            LedgerService.PrivateBuyInKey(startLate, 2), ErrorCodes.ServerDraining);
        Assert.Equal(LedgerStatus.NotSeated, rev2.Status);

        var delayedGroup = await ledger.BuyInGroupAsync(startLate, RoomTier.Rookie, 200);
        Assert.Equal(PrivateEntryRefusal.Group, delayedGroup.Refusal);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{startLate.TableId}'"));
        foreach (var id in ids) Assert.Equal(1_000, await ledger.GetBalanceAsync(id));

        // Caso 3: BuyInGroupAsync em voo (segurando as 4 travas consultivas) enquanto os 4 estornos chegam concorrentemente.
        var enteredGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pausedLedger = new LedgerService(db.DataSource, TimeSpan.FromSeconds(15), new PausingGate(enteredGate, releaseGate));
        var startInFlight = MakeStart(ids);

        var inFlightGroup = pausedLedger.BuyInGroupAsync(startInFlight, RoomTier.Rookie, 200);
        await enteredGate.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Os 4 estornos chegam enquanto BuyInGroupAsync segura as travas: ficam esperando sem deadlock.
        var reverts = Enumerable.Range(0, 4).Select(seat =>
            ledger.RevertBuyInAsync(startInFlight.TableId, seat, RoomTier.Rookie, LedgerOwner.User(ids[seat]), 200,
                LedgerService.PrivateBuyInKey(startInFlight, seat), ErrorCodes.ServerDraining)).ToArray();

        await Task.Delay(100);
        Assert.All(reverts, t => Assert.False(t.IsCompleted));

        releaseGate.SetResult();
        var groupDone = await inFlightGroup;
        Assert.Null(groupDone.Refusal);
        var revertResults = await Task.WhenAll(reverts);
        Assert.All(revertResults, r => Assert.True(r.Ok));

        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{startInFlight.TableId}'"));
        foreach (var id in ids) Assert.Equal(1_000, await ledger.GetBalanceAsync(id));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>PRV-19 e PRV-20 no PostgreSQL real: queda depois do commit antes de sentar, queda no meio de uma mão (crash recovery idempotente) e drain.</summary>
    [Fact]
    public async Task PRV_19_and_20_pg_crash_recovery_and_drain_conserve_every_chip()
    {
        await using var db = await pg.CreateAsync();
        var ledger = new LedgerService(db.DataSource, privateGate: new AllowGate());
        var pgWallet = new PgWalletService(ledger);
        var pgEscrow = new PgEscrowStore(ledger);

        // 1. Queda depois do commit antes de sentar: 4 escrows de 200 devolvidos pelo crash recovery, sem pagamento duplo.
        var cIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in cIds) await db.NewUserAsync(1_000, id);
        var commitOnly = MakeStart(cIds);
        Assert.Null((await ledger.BuyInGroupAsync(commitOnly, RoomTier.Rookie, 200)).Refusal);

        var rec1 = new EscrowRecoveryService(ledger, db.DataSource, new PersistenceOptions(), NullLogger<EscrowRecoveryService>.Instance);
        await rec1.StartingAsync(CancellationToken.None);
        Assert.Equal(4, rec1.Report!.Refunded);
        Assert.Equal(800, rec1.Report.ToWallets);
        foreach (var id in cIds) Assert.Equal(1_000, await ledger.GetBalanceAsync(id));

        // Rodar de novo não paga duas vezes.
        var rec1Again = new EscrowRecoveryService(ledger, db.DataSource, new PersistenceOptions(), NullLogger<EscrowRecoveryService>.Instance);
        await rec1Again.StartingAsync(CancellationToken.None);
        Assert.Equal(0, rec1Again.Report!.Refunded);
        foreach (var id in cIds) Assert.Equal(1_000, await ledger.GetBalanceAsync(id));

        // 2. Queda no meio de uma mão (com bots): crash recovery devolve stacks da mão anterior para carteiras e banca.
        var h = new MatchmakerHarness(seed: 19, pg: db, privateTables: DefaultPrivate, wrapWallet: _ => pgWallet, wrapEscrow: _ => pgEscrow);
        var pIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in pIds) h.User(id.ToString("D"), balance: 1_000);
        var sMid = MakeStart(pIds, fillWithBots: true);
        Assert.True((await h.Matchmaker.StartAsync(sMid)).Ok);
        await h.AdvanceUntilAsync(() => h.Sink.Updates.Where(u => u.TableId == sMid.TableId).SelectMany(u => u.Events).OfType<HandEnded>().Count() >= 3);
        await h.AdvanceUntilAsync(() => h.Registry.TryGetTable(sMid.TableId, out var t) && t.Actor.Current.State.Phase == TablePhase.InHand);

        await h.Matchmaker.DisposeAsync(); // queda sem cash-out
        Assert.True(await db.ScalarAsync("SELECT count(*) FROM table_escrow") > 0);
        var rec2 = new EscrowRecoveryService(ledger, db.DataSource, new PersistenceOptions(), NullLogger<EscrowRecoveryService>.Instance);
        await rec2.StartingAsync(CancellationToken.None);
        Assert.True(rec2.Report!.Refunded >= 2);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());

        // 3. PRV-20: DrainAsync com PG real termina a mão, paga todos e fecha o ledger da mesa em 0.
        await using var hDrain = new MatchmakerHarness(seed: 20, pg: db, privateTables: DefaultPrivate, wrapWallet: _ => pgWallet, wrapEscrow: _ => pgEscrow)
        {
            HumansPlay = false,
        };
        var dIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in dIds) hDrain.User(id.ToString("D"), balance: 1_000);
        var sDrain = MakeStart(dIds);
        Assert.True((await hDrain.Matchmaker.StartAsync(sDrain)).Ok);
        await hDrain.SettleAsync();
        Assert.Equal(TablePhase.InHand, hDrain.StateOf(sDrain.TableId).Phase);

        await hDrain.Matchmaker.DrainAsync();
        hDrain.HumansPlay = true;
        await hDrain.AdvanceUntilAsync(() => hDrain.Matchmaker.Status.Tables == 0);
        await hDrain.SettleAsync();
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(0, await ledger.GetTableNetAsync(sDrain.TableId));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    private sealed class AllowGate : IPrivateEntryGate
    {
        public Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct) =>
            Task.FromResult<PrivateEntryRefusal?>(null);
        public Task<PrivateEntryRefusal?> CheckRebuyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct) =>
            Task.FromResult<PrivateEntryRefusal?>(null);
    }

    private sealed class RecordingGate(string tableName) : IPrivateEntryGate
    {
        public PrivateEntryRefusal? RebuyRefusal { get; set; }

        public async Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct)
        {
            foreach (var p in start.Players)
            {
                await using var cmd = new NpgsqlCommand($"INSERT INTO {tableName} (table_id, user_id) VALUES ($1, $2)", conn, tx);
                cmd.Parameters.AddWithValue(start.TableId);
                cmd.Parameters.AddWithValue(p.Account);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            return null;
        }

        public Task<PrivateEntryRefusal?> CheckRebuyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct) =>
            Task.FromResult(RebuyRefusal);
    }

    private sealed class PausingGate(TaskCompletionSource entered, TaskCompletionSource release) : IPrivateEntryGate
    {
        public async Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return null;
        }

        public Task<PrivateEntryRefusal?> CheckRebuyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct) =>
            Task.FromResult<PrivateEntryRefusal?>(null);
    }

    private sealed class CommitWithoutResponseWallet(IWalletService inner) : IWalletService
    {
        public bool ThrowAfterGroupCommit { get; set; }
        public string? BlockCashOutsForTable { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);

        public async ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default)
        {
            var r = await inner.BuyInGroupAsync(start, tier, amount, ct).ConfigureAwait(false);
            if (ThrowAfterGroupCommit)
                throw new TimeoutException("Commit gravado sem resposta simulado (PRV-04).");
            return r;
        }

        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) => inner.RevertTopUpAsync(original, refusalCode, ct);

        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            BlockCashOutsForTable is { } tbl && request.TableId == tbl
                ? ValueTask.FromException<WalletResult>(new TimeoutException("Carteira fora do ar durante a quarentena."))
                : inner.CashOutAsync(request, ct);

        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }
}
