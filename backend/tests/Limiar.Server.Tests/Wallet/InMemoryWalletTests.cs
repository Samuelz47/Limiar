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
        Assert.Equal(r1, r2);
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

        Assert.True((await _wallet.RevertTopUpAsync(topUp)).Ok);
        Assert.True((await _wallet.RevertTopUpAsync(topUp)).Ok); // idempotente
        Assert.Equal((300L, 700L), ((await _escrow.GetAsync("t1", 0))!.Stack, await _wallet.GetBalanceAsync("a")));
        Assert.Equal(ErrorCodes.InsufficientBalance, (await _wallet.TopUpAsync(new TopUpRequest("t1", 0, 701, "r2"))).Code);
        Assert.False((await _wallet.RevertTopUpAsync(new TopUpRequest("t1", 0, 50, "nunca"))).Ok);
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
