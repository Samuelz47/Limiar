using Limiar.Contracts;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Wallet;

/// <summary>
/// Suíte de contrato da carteira (regra de ouro 5, 03 §5 regras 1–6): roda igual contra <see cref="InMemoryWalletService"/>
/// (<see cref="InMemoryWalletTests"/>) e <see cref="PgWalletService"/> (<see cref="PgWalletTests"/>), como pede a M4-T2 e a
/// condição C2 da M4-T18 (replay marcado, chave presa ao conteúdo e à conta, estorno que grava a recusa, falha que não
/// grava, <c>GetTableNetAsync</c>). As contas <c>a</c> e <c>b</c> começam com 1.000.
/// </summary>
public abstract class WalletContractTests : IAsyncLifetime
{
    protected const long Start = 1_000;

    protected IWalletService Wallet { get; set; } = null!;
    protected IEscrowStore Escrow { get; set; } = null!;

    /// <summary>Cria a implementação e as contas <c>a</c> e <c>b</c> com <see cref="Start"/>.</summary>
    protected abstract Task InitializeBackendAsync();

    /// <summary>Id da conta do apelido (em memória: o próprio apelido; Pg: o uuid criado).</summary>
    protected abstract string U(string alias);

    protected abstract Task SetBalanceAsync(string alias, long balance);

    /// <summary>Σ carteiras + Σ escrow + Σ bancas.</summary>
    protected abstract Task<long> TotalAsync();

    /// <summary>Lançamentos de mesa (buy-in, recompra, estorno, cash-out), sem os de cadastro.</summary>
    protected abstract Task<IReadOnlyList<LedgerEntry>> LedgerAsync();

    public virtual Task InitializeAsync() => InitializeBackendAsync();
    public virtual Task DisposeAsync() => Task.CompletedTask;

    private BuyInRequest BuyIn(string alias, int seat, long amount, string key, string table = "t1") =>
        new(table, seat, "rookie", EscrowOwner.User(U(alias)), amount, key);

    private async Task<(int Count, long Total)> SnapshotAsync() => ((await LedgerAsync()).Count, await TotalAsync());

    [Fact]
    public async Task Buy_in_debits_wallet_and_creates_escrow_atomically_and_is_idempotent()
    {
        var r1 = await Wallet.BuyInAsync(BuyIn("a", 2, 600, "k1"));
        var r2 = await Wallet.BuyInAsync(BuyIn("a", 2, 600, "k1"));

        Assert.True(r1.Ok);
        Assert.False(r1.Replayed);
        Assert.Equal(r1 with { Replayed = true }, r2);
        Assert.Equal(400, await Wallet.GetBalanceAsync(U("a")));
        Assert.Equal(600, (await Escrow.GetAsync("t1", 2))!.Stack);
        var entry = Assert.Single(await LedgerAsync());
        Assert.Equal(("user:" + U("a"), -600L, 400L, LedgerReasons.TableBuyIn, "t1", "k1"),
            (entry.Account, entry.Delta, entry.BalanceAfter, entry.Reason, entry.RefId, entry.IdempotencyKey));
    }

    [Fact]
    public async Task Failed_buy_ins_change_nothing()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 500, "k1"));
        var before = await SnapshotAsync();

        Assert.Equal(ErrorCodes.InsufficientBalance, (await Wallet.BuyInAsync(BuyIn("b", 1, 1_001, "k2"))).Code);
        Assert.Equal(ErrorCodes.AlreadySeated, (await Wallet.BuyInAsync(BuyIn("b", 0, 100, "k3"))).Code); // assento com escrow
        Assert.Equal(ErrorCodes.AlreadySeated, (await Wallet.BuyInAsync(BuyIn("a", 1, 100, "k4", "t2"))).Code); // 1 assento por usuário
        Assert.Equal(ErrorCodes.InvalidAmount, (await Wallet.BuyInAsync(BuyIn("b", 1, 0, "k5"))).Code);

        Assert.Equal(Start, await Wallet.GetBalanceAsync(U("b")));
        Assert.Equal(before, await SnapshotAsync());
        Assert.Single(await Escrow.ListAsync());
        // Nada foi gravado nas chaves que falharam: podem ser tentadas de novo.
        Assert.True((await Wallet.BuyInAsync(BuyIn("b", 1, 100, "k2"))).Ok);
    }

    [Fact]
    public async Task Cash_out_never_exceeds_the_escrow_and_zero_writes_no_ledger_entry()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 500, "k1"));
        await Wallet.BuyInAsync(BuyIn("b", 1, 500, "k2"));

        Assert.Equal(ErrorCodes.InvalidAmount, (await Wallet.CashOutAsync(new CashOutRequest("t1", 0, 501, "c1"))).Code);
        Assert.True((await Wallet.CashOutAsync(new CashOutRequest("t1", 0, 300, "c1"))).Ok);
        var again = await Wallet.CashOutAsync(new CashOutRequest("t1", 0, 300, "c1")); // repetição: sem efeito
        Assert.Equal((true, true), (again.Ok, again.Replayed));
        Assert.Equal(800, await Wallet.GetBalanceAsync(U("a")));
        Assert.Equal(ErrorCodes.NotSeated, (await Wallet.CashOutAsync(new CashOutRequest("t1", 0, 1, "c2"))).Code);

        var count = (await LedgerAsync()).Count;
        Assert.True((await Wallet.CashOutAsync(new CashOutRequest("t1", 1, 0, "c3"))).Ok);
        Assert.True((await Wallet.CashOutAsync(new CashOutRequest("t1", 1, 0, "c3"))).Replayed); // a chave fica gravada
        Assert.Equal(count, (await LedgerAsync()).Count);
        Assert.Empty(await Escrow.ListAsync());
    }

    [Fact]
    public async Task Bots_buy_from_the_house_which_may_go_negative()
    {
        Assert.True((await Wallet.BuyInAsync(new BuyInRequest("t1", 3, "rookie", EscrowOwner.Bot, 700, "b1"))).Ok);
        Assert.Equal(-700, await Wallet.GetHouseBalanceAsync("rookie"));
        await Escrow.PersistHandAsync("t1", 1, [new EscrowStack(3, 900)]);
        Assert.True((await Wallet.CashOutAsync(new CashOutRequest("t1", 3, 900, "b2"))).Ok);
        Assert.Equal(200, await Wallet.GetHouseBalanceAsync("rookie"));
        Assert.Equal(0, await Wallet.GetHouseBalanceAsync("mid"));
        Assert.Equal(
            [("house:rookie", -700L, LedgerReasons.BotBuyIn), ("house:rookie", 900L, LedgerReasons.BotCashOut)],
            (await LedgerAsync()).Select(e => (e.Account, e.Delta, e.Reason)));
    }

    [Fact]
    public async Task Top_up_and_revert_move_between_wallet_and_escrow()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        Assert.True((await Wallet.TopUpAsync(topUp)).Ok);
        Assert.Equal((500L, 500L), ((await Escrow.GetAsync("t1", 0))!.Stack, await Wallet.GetBalanceAsync(U("a"))));

        Assert.True((await Wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok);
        Assert.True((await Wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok); // idempotente
        Assert.Equal((300L, 700L), ((await Escrow.GetAsync("t1", 0))!.Stack, await Wallet.GetBalanceAsync(U("a"))));
        Assert.Equal(ErrorCodes.InsufficientBalance, (await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 701, "r2"))).Code);
        Assert.False((await Wallet.RevertTopUpAsync(new TopUpRequest("t1", 0, 50, "nunca"), ErrorCodes.WrongPhase)).Ok);
    }

    [Fact]
    public async Task Bot_top_up_debits_the_house()
    {
        await Wallet.BuyInAsync(new BuyInRequest("t1", 4, "mid", EscrowOwner.Bot, 1_000, "b1"));
        Assert.True((await Wallet.TopUpAsync(new TopUpRequest("t1", 4, 600, "br1"))).Ok);
        Assert.Equal(-1_600, await Wallet.GetHouseBalanceAsync("mid"));
        Assert.Equal(1_600, (await Escrow.GetAsync("t1", 4))!.Stack);
        Assert.Equal(LedgerReasons.BotRebuy, (await LedgerAsync())[^1].Reason);
    }

    // ------------------------------------------------ SEC-T8-01: idempotência da recompra (LED-01)

    [Fact]
    public async Task Repeated_top_up_key_is_a_marked_replay_without_a_second_debit()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        Assert.Null(await Wallet.FindTopUpAsync(topUp));

        var first = await Wallet.TopUpAsync(topUp);
        var again = await Wallet.TopUpAsync(topUp);

        Assert.Equal((true, false), (first.Ok, first.Replayed));
        Assert.Equal(first with { Replayed = true }, again);
        Assert.Equal(first with { Replayed = true }, await Wallet.FindTopUpAsync(topUp));
        Assert.Equal((500L, 500L), ((await Escrow.GetAsync("t1", 0))!.Stack, await Wallet.GetBalanceAsync(U("a"))));
        Assert.Equal(2, (await LedgerAsync()).Count);
    }

    [Fact]
    public async Task Top_up_key_is_bound_to_its_content()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        await Wallet.BuyInAsync(BuyIn("b", 1, 300, "k2"));
        Assert.True((await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 200, "r1"))).Ok);
        var before = (await SnapshotAsync(), await Wallet.GetBalanceAsync(U("a")), await Wallet.GetBalanceAsync(U("b")));

        foreach (var other in new[] { new TopUpRequest("t1", 0, 100, "r1"), new TopUpRequest("t1", 1, 200, "r1"), new TopUpRequest("t2", 0, 200, "r1") })
        {
            var r = await Wallet.TopUpAsync(other);
            Assert.Equal((false, ErrorCodes.InvalidAmount, true), (r.Ok, r.Code, r.Replayed));
            Assert.Equal(0, r.Balance); // sem saldo de ninguém na resposta (SEC-T8-08 b)
            Assert.Equal(ErrorCodes.InvalidAmount, (await Wallet.FindTopUpAsync(other))!.Code);
            Assert.False((await Wallet.RevertTopUpAsync(other, ErrorCodes.WrongPhase)).Ok); // não desfaz o débito de outro conteúdo
        }

        Assert.Equal(before, (await SnapshotAsync(), await Wallet.GetBalanceAsync(U("a")), await Wallet.GetBalanceAsync(U("b"))));
        Assert.Equal(500, (await Escrow.GetAsync("t1", 0))!.Stack);
    }

    [Fact]
    public async Task Top_up_key_is_bound_to_the_account_that_used_it()
    {
        // SEC-T8-08 a: a de "a" sai do assento 0, "b" senta no mesmo assento e repete a chave de "a" com o mesmo conteúdo.
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        Assert.True((await Wallet.TopUpAsync(topUp)).Ok);
        Assert.True((await Wallet.CashOutAsync(new CashOutRequest("t1", 0, 500, "c1"))).Ok);
        Assert.True((await Wallet.BuyInAsync(BuyIn("b", 0, 300, "k2"))).Ok);
        var before = (await SnapshotAsync(), await Wallet.GetBalanceAsync(U("b")));

        var r = await Wallet.TopUpAsync(topUp);
        Assert.Equal((false, ErrorCodes.InvalidAmount, true, 0L), (r.Ok, r.Code, r.Replayed, r.Balance));
        Assert.Equal(ErrorCodes.InvalidAmount, (await Wallet.FindTopUpAsync(topUp))!.Code);
        Assert.False((await Wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok); // não estorna o assento de "b"
        Assert.Equal(before, (await SnapshotAsync(), await Wallet.GetBalanceAsync(U("b"))));
        Assert.Equal(300, (await Escrow.GetAsync("t1", 0))!.Stack);
    }

    [Fact]
    public async Task Revert_turns_the_original_key_into_the_table_refusal()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        await Wallet.TopUpAsync(topUp);
        Assert.True((await Wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok);
        var before = (await SnapshotAsync(), await Wallet.GetBalanceAsync(U("a")));

        // Antes: a chave continuava "Ok" e a repetição era tratada como débito feito (crédito sem débito na mesa).
        var again = await Wallet.TopUpAsync(topUp);
        Assert.Equal((false, ErrorCodes.WrongPhase, true), (again.Ok, again.Code, again.Replayed));
        Assert.Equal(ErrorCodes.WrongPhase, (await Wallet.FindTopUpAsync(topUp))!.Code);
        Assert.Equal(before, (await SnapshotAsync(), await Wallet.GetBalanceAsync(U("a"))));
        Assert.Equal(300, (await Escrow.GetAsync("t1", 0))!.Stack);
    }

    [Fact]
    public async Task Failed_operations_record_nothing_so_the_key_can_be_retried()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 800, "r1");
        Assert.Equal(ErrorCodes.InsufficientBalance, (await Wallet.TopUpAsync(topUp)).Code);
        Assert.Null(await Wallet.FindTopUpAsync(topUp));

        await SetBalanceAsync("a", 800);
        Assert.True((await Wallet.TopUpAsync(topUp)).Ok);
        Assert.True((await Wallet.FindTopUpAsync(topUp))!.Ok);
        Assert.Equal(0, await Wallet.GetBalanceAsync(U("a")));
    }

    [Fact]
    public async Task Table_net_follows_the_ledger_entries_of_the_table()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 1, "rookie", EscrowOwner.Bot, 400, "b1"));
        await Wallet.BuyInAsync(BuyIn("b", 0, 500, "k2", "t2"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        await Wallet.TopUpAsync(topUp);
        Assert.Equal(900, await Wallet.GetTableNetAsync("t1"));

        await Wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase);
        await Wallet.CashOutAsync(new CashOutRequest("t1", 1, 250, "c1"));
        Assert.Equal(300 + 400 - 250, await Wallet.GetTableNetAsync("t1"));
        Assert.Equal(500, await Wallet.GetTableNetAsync("t2"));
        Assert.Equal(0, await Wallet.GetTableNetAsync("t3"));
    }

    [Fact]
    public async Task Audit_reads_the_table_net_and_the_escrow_of_the_table_together()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 1, "rookie", EscrowOwner.Bot, 400, "b1"));
        await Wallet.BuyInAsync(BuyIn("b", 0, 500, "k2", "t2"));
        Assert.Equal(new TableLedgerAudit(700, 700), await Wallet.AuditTableAsync("t1"));

        // Fim de mão: o escrow muda de mãos dentro da mesa, o ledger não.
        await Escrow.PersistHandAsync("t1", 1, [new EscrowStack(0, 650), new EscrowStack(1, 50)]);
        Assert.Equal(new TableLedgerAudit(700, 700), await Wallet.AuditTableAsync("t1"));

        // Saída com forfeit (cash-out abaixo do stack): os dois lados descem diferente até a próxima mão gravada.
        await Wallet.CashOutAsync(new CashOutRequest("t1", 1, 20, "c1"));
        Assert.Equal(new TableLedgerAudit(680, 650), await Wallet.AuditTableAsync("t1"));
        Assert.Equal(new TableLedgerAudit(500, 500), await Wallet.AuditTableAsync("t2"));
        Assert.Equal(new TableLedgerAudit(0, 0), await Wallet.AuditTableAsync("t3"));
    }

    [Fact]
    public async Task Persist_hand_only_applies_newer_hands()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 500, "k1"));
        Assert.Equal(1, await Escrow.PersistHandAsync("t1", 2, [new EscrowStack(0, 650), new EscrowStack(4, 10)]));
        Assert.Equal(0, await Escrow.PersistHandAsync("t1", 2, [new EscrowStack(0, 1)]));
        Assert.Equal(0, await Escrow.PersistHandAsync("t1", 1, [new EscrowStack(0, 1)]));
        Assert.Equal((650L, 2L), ((await Escrow.GetAsync("t1", 0))!.Stack, (await Escrow.GetAsync("t1", 0))!.HandNumber));
        Assert.Equal(EscrowOwner.User(U("a")), (await Escrow.FindByUserAsync(U("a")))!.Owner);
        Assert.Null(await Escrow.FindByUserAsync(U("b")));
    }

    /// <summary>
    /// P-146: linha delta (assento retido) soma ao stack gravado só onde o escrow está na mão-base dela, numa operação com as
    /// linhas absolutas; com duas mãos-base candidatas, só a do banco casa; o débito que o escrow tinha continua lá;
    /// repetir a mesma mão não soma de novo; delta que deixaria o escrow negativo recusa a mão inteira.
    /// </summary>
    [Fact]
    public async Task Persist_hand_delta_rows_add_to_the_stack_only_on_their_base_hand()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 400, "k1"));
        await Wallet.BuyInAsync(BuyIn("b", 1, 1000, "k2"));
        Assert.True((await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 100, "up1"))).Ok); // débito "incerto": escrow 500

        // Mão 1: "b" absoluto; "a" perdeu 10 na mesa (400 → 390), por delta a partir da mão 0.
        Assert.Equal(2, await Escrow.PersistHandAsync("t1", 1, [new EscrowStack(1, 1010), new EscrowStack(0, -10, BaseHand: 0)]));
        Assert.Equal((490L, 1L), ((await Escrow.GetAsync("t1", 0))!.Stack, (await Escrow.GetAsync("t1", 0))!.HandNumber));
        Assert.Equal(0, await Escrow.PersistHandAsync("t1", 1, [new EscrowStack(1, 1010), new EscrowStack(0, -10, BaseHand: 0)]));

        // Mão 2 com duas candidatas (a gravação da 1 poderia não ter aplicado): só a da mão 1 casa.
        Assert.Equal(2, await Escrow.PersistHandAsync("t1", 2,
            [new EscrowStack(1, 1030), new EscrowStack(0, 370 - 400, BaseHand: 0), new EscrowStack(0, 370 - 390, BaseHand: 1)]));
        Assert.Equal((470L, 2L), ((await Escrow.GetAsync("t1", 0))!.Stack, (await Escrow.GetAsync("t1", 0))!.HandNumber));

        // O estorno do débito comuta com o delta: escrow = stack da mesa.
        Assert.True((await Wallet.RevertTopUpAsync(new TopUpRequest("t1", 0, 100, "up1"), "SERVER_DRAINING")).Ok);
        Assert.Equal(370, (await Escrow.GetAsync("t1", 0))!.Stack);

        // Delta que deixaria o escrow negativo: nada grava (nem a linha absoluta).
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await Escrow.PersistHandAsync("t1", 3, [new EscrowStack(1, 1), new EscrowStack(0, -371, BaseHand: 2)]));
        Assert.Equal((1030L, 2L), ((await Escrow.GetAsync("t1", 1))!.Stack, (await Escrow.GetAsync("t1", 1))!.HandNumber));
        Assert.Equal((370L, 2L), ((await Escrow.GetAsync("t1", 0))!.Stack, (await Escrow.GetAsync("t1", 0))!.HandNumber));
    }

    [Fact]
    public async Task Concurrent_buy_ins_never_overdraw_a_wallet()
    {
        // 50 tentativas paralelas de 300 numa conta de 1.000, em mesas diferentes: no máximo 1 escrow por usuário.
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
            Task.Run(async () => await Wallet.BuyInAsync(BuyIn("a", 0, 300, $"k{i}", $"t{i}")))));
        Assert.Single(results, r => r.Ok);
        Assert.Equal(700, await Wallet.GetBalanceAsync(U("a")));
        Assert.Equal(2 * Start, await TotalAsync());
    }

    [Fact]
    public async Task LED_01_simultaneous_debits_with_balance_for_one_debit_once()
    {
        // LED-01 (04 B2) no ledger de mesa: 10 recompras de 500 ao mesmo tempo, com 700 na carteira → 1 sucesso.
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            Task.Run(async () => await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 500, $"r{i}")))));

        Assert.Single(results, r => r.Ok);
        Assert.All(results.Where(r => !r.Ok), r => Assert.Equal(ErrorCodes.InsufficientBalance, r.Code));
        Assert.Equal(200, await Wallet.GetBalanceAsync(U("a")));
        Assert.Equal(800, (await Escrow.GetAsync("t1", 0))!.Stack);
        Assert.Equal(2 * Start, await TotalAsync());
    }

    [Fact]
    public async Task Same_key_at_the_same_time_applies_once_and_replays_the_rest()
    {
        await Wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 100, "r1");
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () => await Wallet.TopUpAsync(topUp))));

        Assert.All(results, r => Assert.True(r.Ok));
        Assert.Single(results, r => !r.Replayed);
        Assert.Equal(600, await Wallet.GetBalanceAsync(U("a")));
        Assert.Equal(400, (await Escrow.GetAsync("t1", 0))!.Stack);
        Assert.Equal(2, (await LedgerAsync()).Count);
    }

    // ------------------------------------------------ P-137 (SEC-FX-02): estorno do buy-in

    private async Task AssertNothingAtTheTableAsync()
    {
        Assert.Empty(await Escrow.ListAsync());
        Assert.Equal(new TableLedgerAudit(0, 0), await Wallet.AuditTableAsync("t1"));
        Assert.Equal(Start, await Wallet.GetBalanceAsync(U("a")));
    }

    [Fact]
    public async Task P_137_reverting_a_buy_in_pays_its_escrow_back_once_and_the_key_never_debits_again()
    {
        var buyIn = BuyIn("a", 2, 600, "k1");
        var total = await TotalAsync();
        Assert.True((await Wallet.BuyInAsync(buyIn)).Ok);

        var first = await Wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn));
        var again = await Wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn));

        Assert.Equal(WalletResult.Success(Start), first);
        Assert.Equal(first with { Replayed = true }, again);
        Assert.True((await Wallet.BuyInAsync(buyIn)).Replayed); // repetição: marcada, sem débito
        await AssertNothingAtTheTableAsync();
        Assert.Equal([("k1", -600L), ("revert:k1", 600L)], (await LedgerAsync()).Select(e => (e.IdempotencyKey, e.Delta)));
        Assert.Equal(total, await TotalAsync());
    }

    [Fact]
    public async Task P_137_a_buy_in_arriving_after_its_revert_is_refused_without_debit_or_escrow()
    {
        var human = BuyIn("a", 2, 600, "k1");
        var bot = new BuyInRequest("t1", 3, "mid", EscrowOwner.Bot, 700, "b1");
        var total = await TotalAsync();
        foreach (var buyIn in new[] { human, bot })
        {
            for (var i = 0; i < 2; i++) // a repetição da quarentena dá o mesmo desfecho
                Assert.Equal(WalletResult.Fail(ErrorCodes.NotSeated, 0), await Wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn)));

            var late = await Wallet.BuyInAsync(buyIn);
            Assert.Equal((false, ErrorCodes.ServerDraining, true), (late.Ok, late.Code, late.Replayed));
            Assert.Equal(ErrorCodes.NotSeated, (await Wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn))).Code);
        }

        await AssertNothingAtTheTableAsync();
        Assert.Empty(await LedgerAsync());
        Assert.Equal(0, await Wallet.GetHouseBalanceAsync("mid"));
        Assert.Equal(total, await TotalAsync());
        Assert.True((await Wallet.BuyInAsync(human with { IdempotencyKey = "k2" })).Ok); // só a chave estornada fica recusada
    }

    [Fact]
    public async Task P_137_a_revert_never_pays_an_escrow_that_is_not_of_its_buy_in()
    {
        Assert.True((await Wallet.BuyInAsync(BuyIn("b", 2, 600, "kb"))).Ok);
        // O buy-in de "a" não gravou nada; a chave de "b" com o conteúdo de "a"; e o de "a" já pago antes de "b" sentar.
        Assert.Equal(ErrorCodes.NotSeated, (await Wallet.CashOutAsync(CashOutRequest.RevertOf(BuyIn("a", 2, 600, "ka")))).Code);
        Assert.Equal(ErrorCodes.NotSeated, (await Wallet.CashOutAsync(CashOutRequest.RevertOf(BuyIn("a", 2, 600, "kb")))).Code);
        Assert.True((await Wallet.BuyInAsync(BuyIn("a", 4, 600, "ka4"))).Ok);
        Assert.True((await Wallet.CashOutAsync(new CashOutRequest("t1", 4, 600, "c4"))).Ok);
        Assert.Equal(ErrorCodes.NotSeated, (await Wallet.CashOutAsync(CashOutRequest.RevertOf(BuyIn("a", 4, 600, "ka4")))).Code);

        // Escrow com mais do que o buy-in (só por bug): recusa, em vez de pagar 600 e sumir com o resto.
        Assert.True((await Wallet.TopUpAsync(new TopUpRequest("t1", 2, 100, "r1"))).Ok);
        Assert.Equal(ErrorCodes.InvalidAmount, (await Wallet.CashOutAsync(CashOutRequest.RevertOf(BuyIn("b", 2, 600, "kb")))).Code);

        Assert.Equal((700L, EscrowOwner.User(U("b"))), ((await Escrow.GetAsync("t1", 2))!.Stack, (await Escrow.GetAsync("t1", 2))!.Owner));
        Assert.Equal((Start, Start - 700), (await Wallet.GetBalanceAsync(U("a")), await Wallet.GetBalanceAsync(U("b"))));
    }

    [Fact]
    public async Task P_137_a_revert_that_does_not_match_its_buy_in_is_a_caller_error()
    {
        var revert = CashOutRequest.RevertOf(BuyIn("a", 2, 600, "k1"));
        foreach (var wrong in new[] { revert with { Amount = 601 }, revert with { Seat = 3 }, revert with { IdempotencyKey = "revert:k2" } })
            await Assert.ThrowsAsync<ArgumentException>(async () => await Wallet.CashOutAsync(wrong));
    }

    [Fact]
    public async Task P_137_buy_in_racing_its_revert_ends_the_same_in_either_order()
    {
        for (var round = 0; round < 40; round++)
        {
            var buyIn = BuyIn("a", 2, 600, $"race{round}");
            var debit = Task.Run(async () => await Wallet.BuyInAsync(buyIn));
            var revert = Task.Run(async () => await Wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn)));
            await Task.WhenAll(debit, revert);

            Assert.Equal((await debit).Ok, (await revert).Ok);
            if (!(await debit).Ok)
                Assert.Equal((ErrorCodes.ServerDraining, ErrorCodes.NotSeated), ((await debit).Code, (await revert).Code));
            await AssertNothingAtTheTableAsync();
        }
    }
}
