using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão C4 do Security, pós-merge do #112 (M4-T18, recompra idempotente até o ledger; P-145,
/// <c>docs/reviews/m4-t18-112-security-review.md</c>). Carteira PostgreSQL real (Testcontainers).
/// <list type="bullet">
/// <item><c>SEC_R112_01_*</c> documentava o finding e foi <b>invertido</b> pela correção da P-146 (assento retido gravado por
/// delta): Σ fichas = concedido depois do crash recovery, com e sem o débito incerto gravado.</item>
/// <item><c>P_137_*</c> e <c>P_141_*</c> provam as conclusões da revisão e ficam como regressão.</item>
/// </list>
/// </summary>
[Collection("pg")]
public sealed class PostMerge112SecurityReviewTests(PgContainerFixture pg)
{
    private const string Drain = ErrorCodes.ServerDraining;

    // ------------------------------------------------------------------ SEC-R112-01 (finding, Médio)

    /// <summary>
    /// SEC-R112-01 (invertido na P-146): com o assento retido por uma recompra incerta (P-94), o escrow dele acompanha a mesa
    /// <b>por delta</b> (<c>stack = stack + (novo − último gravado)</c>), na mesma instrução e na mesma mão das outras
    /// cadeiras. O jogador retido perde fichas para a mesa e o processo cai antes de o estorno responder: o crash recovery
    /// (03 §5 regra 4) paga o stack da mesa dele, e Σ fichas = concedido antes e depois do recovery (antes da correção, o
    /// escrow guardava o stack velho e o recovery <b>criava</b> a perda). Aqui o débito incerto não chegou ao banco.
    /// </summary>
    [Fact]
    public async Task SEC_R112_01_retained_seat_losing_at_the_table_is_refunded_its_table_stack_by_crash_recovery()
    {
        await using var db = await pg.CreateAsync();
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        var a = Guid.NewGuid().ToString();
        var b = await h.SeatAsync(Guid.NewGuid().ToString(), buyIn: 1000);
        var seat = await h.SeatAsync(a, buyIn: 400);
        Assert.Equal(b.TableId, seat.TableId);
        var granted = await db.GrantedAsync();

        // Débito sem resposta que não chegou ao banco: assento retido, escrow de "a" = 400, estorno sem resposta.
        flaky!.Sabotage(Cmd.RebuyKey(a, "k"), commitTopUp: false, topUpThrows: 3, revertThrows: int.MaxValue);
        Assert.Equal(Drain, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);

        // Os humanos do harness só perdem antes: "a" joga com o assento retido até fechar uma mão abaixo de 400.
        PotsAwarded? LastAward() => h.Sink.Updates.Where(u => u.TableId == seat.TableId)
            .SelectMany(u => u.Events).OfType<PotsAwarded>().LastOrDefault();
        long? StackOfA(PotsAwarded? p) => p is null ? null : p.Stacks.Where(s => s.Seat == seat.Seat).Select(s => (long?)s.Amount).FirstOrDefault();
        await h.AdvanceUntilAsync(() => StackOfA(LastAward()) is < 400);
        await h.SettleAsync(); // o Matchmaker já gravou o escrow da última mão fechada (sem o relógio, nenhuma outra fecha)

        // "Queda" do processo nessa janela (o estorno ainda não respondeu): o Matchmaker para, nada mais é gravado.
        await h.Matchmaker.DisposeAsync();
        var lastHand = (await db.Escrow.GetAsync(b.TableId, b.Seat))!.HandNumber;
        Assert.True(lastHand > 0);
        var loss = 400 - StackOfA(LastAward())!.Value;
        Assert.True(loss > 0);
        var escrowA = (await db.Escrow.GetAsync(seat.TableId, seat.Seat))!;
        Assert.Equal((lastHand, 400L - loss), (escrowA.HandNumber, escrowA.Stack)); // a mesma mão das outras cadeiras

        // Corrigido (P-146): o estado gravado fecha com o concedido, e o recovery paga o stack da mesa.
        Assert.Equal(granted, await db.ChipsInSystemAsync());
        await db.Ledger.RecoverEscrowAsync();
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(MatchmakerHarness.Balance - loss, await db.Wallet.GetBalanceAsync(a)); // a mesa dizia 400 − perda
        Assert.Equal(granted, await db.ChipsInSystemAsync()); // regra de ouro 6
    }

    /// <summary>
    /// SEC-R112-01 com o débito incerto <b>gravado</b> (commit sem resposta): o escrow do retido tem stack da mesa + 100, e a
    /// gravação por delta mantém os 100 lá mão a mão. O processo cai antes do estorno: o recovery devolve o stack da mesa e o
    /// débito juntos (o jogador recebe de volta os 100 que a mesa nunca aplicou) e Σ fichas = concedido.
    /// </summary>
    [Fact]
    public async Task SEC_R112_01_retained_seat_with_the_debit_committed_keeps_it_in_the_escrow_through_the_crash()
    {
        await using var db = await pg.CreateAsync();
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        var a = Guid.NewGuid().ToString();
        var b = await h.SeatAsync(Guid.NewGuid().ToString(), buyIn: 1000);
        var seat = await h.SeatAsync(a, buyIn: 400);
        Assert.Equal(b.TableId, seat.TableId);
        var granted = await db.GrantedAsync();

        flaky!.Sabotage(Cmd.RebuyKey(a, "k2"), commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);
        Assert.Equal(Drain, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k2"))).ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(500, (await db.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);

        PotsAwarded? LastAward() => h.Sink.Updates.Where(u => u.TableId == seat.TableId)
            .SelectMany(u => u.Events).OfType<PotsAwarded>().LastOrDefault();
        long? StackOfA(PotsAwarded? p) => p is null ? null : p.Stacks.Where(s => s.Seat == seat.Seat).Select(s => (long?)s.Amount).FirstOrDefault();
        await h.AdvanceUntilAsync(() => StackOfA(LastAward()) is < 400);
        await h.SettleAsync();

        await h.Matchmaker.DisposeAsync();
        var lastHand = (await db.Escrow.GetAsync(b.TableId, b.Seat))!.HandNumber;
        var loss = 400 - StackOfA(LastAward())!.Value;
        Assert.True(loss > 0);
        var escrowA = (await db.Escrow.GetAsync(seat.TableId, seat.Seat))!;
        Assert.Equal((lastHand, 500L - loss), (escrowA.HandNumber, escrowA.Stack)); // stack da mesa + o débito incerto

        Assert.Equal(granted, await db.ChipsInSystemAsync());
        await db.Ledger.RecoverEscrowAsync();
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(MatchmakerHarness.Balance - loss, await db.Wallet.GetBalanceAsync(a)); // −500 no débito, +500 − perda no recovery
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }

    // ------------------------------------------------------------------ P-137 (SEC-FX-02) não alcança a recompra

    /// <summary>
    /// P-137 (SEC-FX-02) é do buy-in: o estorno da quarentena (<c>CashOutAsync</c> com <c>revert:{chave}</c>) trava só a
    /// chave do estorno e pode ler o escrow antes de um commit em voo. O estorno da recompra (<c>RevertTopUpAsync</c>) entra
    /// pelo <c>RunAsync(chave original)</c>: trava a chave do débito antes de tudo. Aqui o débito fica em voo (preso na
    /// trava da linha do escrow, já com a trava da chave) e o estorno começa depois: ele <b>espera</b> o débito e, quando o
    /// débito grava, acha o débito e o desfaz. Não há a corrida do buy-in: um débito que ainda pode gravar segura a chave.
    /// </summary>
    [Fact]
    public async Task P_137_rebuy_revert_waits_for_a_debit_in_flight_on_the_original_key_and_undoes_it()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(10_000);
        const string table = "r112t1";
        var key = Matchmaker.RebuyKey(a, Guid.NewGuid());
        Assert.True((await db.Ledger.BuyInAsync(table, 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(a)), 400, "buyin:r112")).Ok);
        var granted = await db.GrantedAsync();

        // Outra transação segura a linha do escrow: o débito toma a trava da chave e para no FOR UPDATE.
        await using var holder = await db.DataSource.OpenConnectionAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT 1 FROM table_escrow WHERE table_id = $1 AND seat = 0 FOR UPDATE", holder, tx))
        {
            hold.Parameters.Add(new NpgsqlParameter { Value = table });
            await hold.ExecuteNonQueryAsync();
        }
        var debit = db.Ledger.TopUpAsync(table, 0, 100, key);
        await WaitForAsync(async () => await AdvisoryLocksAsync(db, granted: true) == 1);

        var revert = db.Ledger.RevertTopUpAsync(table, 0, 100, key, Drain);
        await WaitForAsync(async () => await AdvisoryLocksAsync(db, granted: false) == 1); // o estorno espera a chave original
        Assert.False(debit.IsCompleted);
        Assert.False(revert.IsCompleted);

        await tx.CommitAsync();
        Assert.True((await debit).Ok);
        var undone = await revert;
        Assert.True(undone.Ok); // achou o débito que gravou depois de ele começar (o buy-in da P-137 leria NOT_SEATED)

        Assert.Equal(400, (await db.Ledger.GetEscrowAsync(table, 0))!.Stack);
        Assert.Equal(10_000 - 400, await db.Ledger.GetBalanceAsync(Guid.Parse(a)));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM wallet_operations WHERE idempotency_key = '{key}' AND outcome = '{Drain}'"));
        var replay = await db.Wallet.FindTopUpAsync(new TopUpRequest(table, 0, 100, key));
        Assert.Equal((false, Drain), (replay!.Ok, replay.Code));
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }

    // ------------------------------------------------------------------ P-141: desfecho pendente só em memória

    /// <summary>
    /// P-141 (decidida na revisão, D-078): o desfecho "estorno pendente" só existe na memória do Matchmaker. O pior caso é o
    /// estorno que a carteira <b>recusa</b> com o débito gravado: no banco a chave continua "débito feito" para sempre. Depois
    /// de reiniciar (crash recovery), a repetição do <c>commandId</c> nunca ouve "aplicada" nem move fichas: fora da mesa,
    /// <c>NOT_SEATED</c>; sentado de novo, a mesa é outra (o id da mesa nunca se repete no banco, SEC-M4L-02, mesmo com o
    /// gerador recomeçando), então o conteúdo gravado não bate e a resposta é <c>INVALID_AMOUNT</c>.
    /// </summary>
    [Fact]
    public async Task P_141_pending_outcome_lost_on_restart_never_answers_applied_for_the_old_commandId()
    {
        await using var db = await pg.CreateAsync();
        var a = Guid.NewGuid().ToString();
        var key = Cmd.RebuyKey(a, "p141");
        RefusingRevertWallet? wallet = null;
        long firstBoot = 0, secondBoot = 0;
        string seatTable;
        var granted = 0L;

        await using (var h1 = new MatchmakerHarness(pg: db, wrapWallet: w => wallet = new RefusingRevertWallet(w, key),
                         tableIds: () => $"r112p{Interlocked.Increment(ref firstBoot)}"))
        {
            h1.HumansPlay = false;
            h1.ExpectLedgerViolations = true; // antes da M4-T20, o débito que o estorno não desfez sumia no próximo fim de mão
            var seat = await h1.SeatAsync(a, buyIn: 400);
            seatTable = seat.TableId;
            granted = await db.GrantedAsync();

            Assert.Equal(Drain, (await h1.Matchmaker.RebuyAsync(a, 100, Cmd.Id("p141"))).ErrorCode);
            // Dispara só a 1ª repetição do estorno e espera o fim dela com o relógio parado (P-259). Ela roda fora do laço,
            // no banco, e o SettleAsync não a vê: avançar de prazo em prazo até lá chegava a sentar os bots e a abrir a mão,
            // e a mesa suspensa no meio da mão ainda tinha "a" sentado (SERVER_DRAINING).
            await h1.AdvanceAsync(Matchmaker.QuarantineBackoffMs[0]);
            await WaitForAsync(() => Task.FromResult(h1.Matchmaker.RetainedSeats == 0));
            await h1.SettleAsync();
            Assert.True(wallet!.Refused > 0);
            Assert.Equal(1, h1.Matchmaker.SuspendedTables); // gatilho 4 fora do laço (M4-T20): a mesa vazia drena e "a" sai
            Assert.Equal(ErrorCodes.NotSeated, (await h1.Matchmaker.RebuyAsync(a, 100, Cmd.Id("p141"))).ErrorCode); // recusa, nunca "aplicada"
            var op = await db.Wallet.FindTopUpAsync(new TopUpRequest(seat.TableId, seat.Seat, 100, key));
            Assert.True(op!.Ok); // no banco, a chave ainda diz "débito feito": só a memória responde a recusa
        }

        // Reinício: crash recovery devolve o escrow; um Matchmaker novo com o gerador de id recomeçando do mesmo ponto.
        await db.Ledger.RecoverEscrowAsync();
        var entries = await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key LIKE '%{key}'");
        await using var h2 = new MatchmakerHarness(pg: db, tableIds: () => $"r112p{Interlocked.Increment(ref secondBoot)}");
        h2.HumansPlay = false;

        Assert.Equal(ErrorCodes.NotSeated, (await h2.Matchmaker.RebuyAsync(a, 100, Cmd.Id("p141"))).ErrorCode);
        var again = await h2.JoinAsync(new MatchmakingPlayer(a, "Nome_a", "dev-a", "10.9.9.1"), 400);
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.NotEqual(seatTable, again.Seat!.TableId); // SEC-M4L-02: o id usado antes do reinício não volta
        Assert.Equal(ErrorCodes.InvalidAmount, (await h2.Matchmaker.RebuyAsync(a, 100, Cmd.Id("p141"))).ErrorCode);
        await h2.SettleAsync();
        Assert.Equal(entries, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key LIKE '%{key}'"));
        Assert.Equal(400, (await db.Escrow.GetAsync(again.Seat.TableId, again.Seat.Seat))!.Stack);
        Assert.Equal(granted, await db.GrantedAsync());
    }

    // ------------------------------------------------------------------ apoio

    private static Task<long> AdvisoryLocksAsync(PgDatabase db, bool granted) => db.ScalarAsync($"""
        SELECT count(*) FROM pg_locks
        WHERE locktype = 'advisory' AND granted = {(granted ? "true" : "false")}
          AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
        """);

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 2_000; i++)
        {
            if (await condition()) return;
            await Task.Delay(10);
        }
        Assert.Fail("condição não ocorreu em 20 s");
    }

    /// <summary>
    /// Carteira cujo débito da chave grava e perde a resposta (3 vezes) e cujo estorno dela volta recusado pela carteira
    /// (o caso "só por bug" da regra 7), sem efeito.
    /// </summary>
    private sealed class RefusingRevertWallet(IWalletService inner, string key) : IWalletService
    {
        private int _topUps;

        public int Refused { get; private set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
        {
            if (request.IdempotencyKey != key) return await inner.TopUpAsync(request, ct);
            if (++_topUps == 1) await inner.TopUpAsync(request, ct);
            throw new TimeoutException("carteira sem resposta (teste)");
        }

        public async ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
        {
            if (original.IdempotencyKey != key) return await inner.RevertTopUpAsync(original, refusalCode, ct);
            Refused++;
            return WalletResult.Fail(ErrorCodes.InvalidAmount, 0);
        }
    }
}
