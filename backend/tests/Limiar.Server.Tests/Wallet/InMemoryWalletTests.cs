using Limiar.Contracts;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Wallet;

/// <summary>M2-T7: carteira e escrow em memória (regra de ouro 5, 03 §5).</summary>
public sealed class InMemoryWalletTests
{
    private readonly InMemoryEscrowStore _escrow = new();
    private readonly InMemoryWalletService _wallet;

    public InMemoryWalletTests() => _wallet = new InMemoryWalletService(_escrow, new InMemoryWalletOptions { InitialBalance = 1_000 });

    private static BuyInRequest BuyIn(string user, int seat, long amount, string key, string table = "t1") =>
        new(table, seat, "rookie", EscrowOwner.User(user), amount, key);

    private long Total => _wallet.TotalUserBalance + _escrow.TotalStack + _wallet.TotalHouseBalance;

    [Fact]
    public async Task New_account_starts_with_the_configured_dev_balance()
    {
        Assert.Equal(1_000, await _wallet.GetBalanceAsync("a"));
        Assert.Equal(0, await _wallet.GetHouseBalanceAsync("rookie"));
    }

    [Fact]
    public async Task Buy_in_debits_wallet_and_creates_escrow_atomically_and_is_idempotent()
    {
        var r1 = await _wallet.BuyInAsync(BuyIn("a", 2, 600, "k1"));
        var r2 = await _wallet.BuyInAsync(BuyIn("a", 2, 600, "k1"));

        Assert.True(r1.Ok);
        Assert.False(r1.Replayed);
        Assert.Equal(r1 with { Replayed = true }, r2);
        Assert.Equal(400, await _wallet.GetBalanceAsync("a"));
        Assert.Equal(600, (await _escrow.GetAsync("t1", 2))!.Stack);
        var entry = Assert.Single(_wallet.Ledger);
        Assert.Equal(("user:a", -600L, 400L, LedgerReasons.TableBuyIn, "k1"), (entry.Account, entry.Delta, entry.BalanceAfter, entry.Reason, entry.IdempotencyKey));
    }

    [Fact]
    public async Task Failed_buy_ins_change_nothing()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 500, "k1"));
        await _wallet.GetBalanceAsync("b"); // cria a conta de dev antes de medir
        var before = (_wallet.Ledger.Count, Total);

        Assert.Equal(ErrorCodes.InsufficientBalance, (await _wallet.BuyInAsync(BuyIn("b", 1, 1_001, "k2"))).Code);
        Assert.Equal(ErrorCodes.AlreadySeated, (await _wallet.BuyInAsync(BuyIn("b", 0, 100, "k3"))).Code); // assento com escrow
        Assert.Equal(ErrorCodes.AlreadySeated, (await _wallet.BuyInAsync(BuyIn("a", 1, 100, "k4", "t2"))).Code); // 1 assento por usuário
        Assert.Equal(ErrorCodes.InvalidAmount, (await _wallet.BuyInAsync(BuyIn("b", 1, 0, "k5"))).Code);

        Assert.Equal(1_000, await _wallet.GetBalanceAsync("b"));
        Assert.Equal(before, (_wallet.Ledger.Count, Total));
        Assert.Single(await _escrow.ListAsync());
    }

    [Fact]
    public async Task Cash_out_never_exceeds_the_escrow_and_zero_writes_no_ledger_entry()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 500, "k1"));
        await _wallet.BuyInAsync(BuyIn("b", 1, 500, "k2"));

        Assert.Equal(ErrorCodes.InvalidAmount, (await _wallet.CashOutAsync(new CashOutRequest("t1", 0, 501, "c1"))).Code);
        Assert.True((await _wallet.CashOutAsync(new CashOutRequest("t1", 0, 300, "c1"))).Ok);
        Assert.True((await _wallet.CashOutAsync(new CashOutRequest("t1", 0, 300, "c1"))).Ok); // repetição: sem efeito
        Assert.Equal(800, await _wallet.GetBalanceAsync("a"));
        Assert.Equal(ErrorCodes.NotSeated, (await _wallet.CashOutAsync(new CashOutRequest("t1", 0, 1, "c2"))).Code);

        var count = _wallet.Ledger.Count;
        Assert.True((await _wallet.CashOutAsync(new CashOutRequest("t1", 1, 0, "c3"))).Ok);
        Assert.Equal(count, _wallet.Ledger.Count);
        Assert.Empty(await _escrow.ListAsync());
    }

    [Fact]
    public async Task Bots_buy_from_the_house_which_may_go_negative()
    {
        Assert.True((await _wallet.BuyInAsync(new BuyInRequest("t1", 3, "rookie", EscrowOwner.Bot, 700, "b1"))).Ok);
        Assert.Equal(-700, await _wallet.GetHouseBalanceAsync("rookie"));
        await _escrow.PersistHandAsync("t1", 1, [new EscrowStack(3, 900)]);
        Assert.True((await _wallet.CashOutAsync(new CashOutRequest("t1", 3, 900, "b2"))).Ok);
        Assert.Equal(200, await _wallet.GetHouseBalanceAsync("rookie"));
    }

    [Fact]
    public async Task Top_up_and_revert_move_between_wallet_and_escrow()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        Assert.True((await _wallet.TopUpAsync(topUp)).Ok);
        Assert.Equal((500L, 500L), ((await _escrow.GetAsync("t1", 0))!.Stack, await _wallet.GetBalanceAsync("a")));

        Assert.True((await _wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok);
        Assert.True((await _wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok); // idempotente
        Assert.Equal((300L, 700L), ((await _escrow.GetAsync("t1", 0))!.Stack, await _wallet.GetBalanceAsync("a")));
        Assert.Equal(ErrorCodes.InsufficientBalance, (await _wallet.TopUpAsync(new TopUpRequest("t1", 0, 701, "r2"))).Code);
        Assert.False((await _wallet.RevertTopUpAsync(new TopUpRequest("t1", 0, 50, "nunca"), ErrorCodes.WrongPhase)).Ok);
    }

    // ------------------------------------------------ SEC-T8-01: idempotência da recompra (LED-01)

    [Fact]
    public async Task Repeated_top_up_key_is_a_marked_replay_without_a_second_debit()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        Assert.Null(await _wallet.FindTopUpAsync(topUp));

        var first = await _wallet.TopUpAsync(topUp);
        var again = await _wallet.TopUpAsync(topUp);

        Assert.Equal((true, false), (first.Ok, first.Replayed));
        Assert.Equal(first with { Replayed = true }, again);
        Assert.Equal(first with { Replayed = true }, await _wallet.FindTopUpAsync(topUp));
        Assert.Equal((500L, 500L), ((await _escrow.GetAsync("t1", 0))!.Stack, await _wallet.GetBalanceAsync("a")));
        Assert.Equal(2, _wallet.Ledger.Count);
    }

    [Fact]
    public async Task Top_up_key_is_bound_to_its_content()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        await _wallet.BuyInAsync(BuyIn("b", 1, 300, "k2"));
        Assert.True((await _wallet.TopUpAsync(new TopUpRequest("t1", 0, 200, "r1"))).Ok);
        var before = (_wallet.Ledger.Count, Total, await _wallet.GetBalanceAsync("a"), await _wallet.GetBalanceAsync("b"));

        foreach (var other in new[] { new TopUpRequest("t1", 0, 100, "r1"), new TopUpRequest("t1", 1, 200, "r1"), new TopUpRequest("t2", 0, 200, "r1") })
        {
            var r = await _wallet.TopUpAsync(other);
            Assert.Equal((false, ErrorCodes.InvalidAmount, true), (r.Ok, r.Code, r.Replayed));
            Assert.Equal(ErrorCodes.InvalidAmount, (await _wallet.FindTopUpAsync(other))!.Code);
            Assert.False((await _wallet.RevertTopUpAsync(other, ErrorCodes.WrongPhase)).Ok); // não desfaz o débito de outro conteúdo
        }

        Assert.Equal(before, (_wallet.Ledger.Count, Total, await _wallet.GetBalanceAsync("a"), await _wallet.GetBalanceAsync("b")));
        Assert.Equal(500, (await _escrow.GetAsync("t1", 0))!.Stack);
    }

    [Fact]
    public async Task Revert_turns_the_original_key_into_the_table_refusal()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        await _wallet.TopUpAsync(topUp);
        Assert.True((await _wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok);
        var before = (_wallet.Ledger.Count, Total, await _wallet.GetBalanceAsync("a"));

        // Antes: a chave continuava "Ok" e a repetição era tratada como débito feito (crédito sem débito na mesa).
        var again = await _wallet.TopUpAsync(topUp);
        Assert.Equal((false, ErrorCodes.WrongPhase, true), (again.Ok, again.Code, again.Replayed));
        Assert.Equal(ErrorCodes.WrongPhase, (await _wallet.FindTopUpAsync(topUp))!.Code);
        Assert.Equal(before, (_wallet.Ledger.Count, Total, await _wallet.GetBalanceAsync("a")));
        Assert.Equal(300, (await _escrow.GetAsync("t1", 0))!.Stack);
    }

    [Fact]
    public async Task Failed_operations_record_nothing_so_the_key_can_be_retried()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        var topUp = new TopUpRequest("t1", 0, 800, "r1");
        Assert.Equal(ErrorCodes.InsufficientBalance, (await _wallet.TopUpAsync(topUp)).Code);
        Assert.Null(await _wallet.FindTopUpAsync(topUp));

        _wallet.SetBalance("a", 800);
        Assert.True((await _wallet.TopUpAsync(topUp)).Ok);
        Assert.True((await _wallet.FindTopUpAsync(topUp))!.Ok);
        Assert.Equal(0, await _wallet.GetBalanceAsync("a"));
    }

    [Fact]
    public async Task Table_net_follows_the_ledger_entries_of_the_table()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 300, "k1"));
        await _wallet.BuyInAsync(new BuyInRequest("t1", 1, "rookie", EscrowOwner.Bot, 400, "b1"));
        await _wallet.BuyInAsync(BuyIn("b", 0, 500, "k2", "t2"));
        var topUp = new TopUpRequest("t1", 0, 200, "r1");
        await _wallet.TopUpAsync(topUp);
        Assert.Equal(900, await _wallet.GetTableNetAsync("t1"));

        await _wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase);
        await _wallet.CashOutAsync(new CashOutRequest("t1", 1, 250, "c1"));
        Assert.Equal(300 + 400 - 250, await _wallet.GetTableNetAsync("t1"));
        Assert.Equal(500, await _wallet.GetTableNetAsync("t2"));
        Assert.Equal(0, await _wallet.GetTableNetAsync("t3"));
    }

    [Fact]
    public async Task Persist_hand_only_applies_newer_hands()
    {
        await _wallet.BuyInAsync(BuyIn("a", 0, 500, "k1"));
        Assert.Equal(1, await _escrow.PersistHandAsync("t1", 2, [new EscrowStack(0, 650), new EscrowStack(4, 10)]));
        Assert.Equal(0, await _escrow.PersistHandAsync("t1", 2, [new EscrowStack(0, 1)]));
        Assert.Equal(0, await _escrow.PersistHandAsync("t1", 1, [new EscrowStack(0, 1)]));
        Assert.Equal((650L, 2L), ((await _escrow.GetAsync("t1", 0))!.Stack, (await _escrow.GetAsync("t1", 0))!.HandNumber));
    }

    [Fact]
    public async Task Concurrent_buy_ins_never_overdraw_a_wallet()
    {
        // 50 tentativas paralelas de 300 numa conta de 1.000, em mesas diferentes: no máximo 1 escrow por usuário.
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
            Task.Run(async () => await _wallet.BuyInAsync(BuyIn("a", 0, 300, $"k{i}", $"t{i}")))));
        Assert.Single(results, r => r.Ok);
        Assert.Equal(700, await _wallet.GetBalanceAsync("a"));
        Assert.Equal(1_000, Total);
    }
}
