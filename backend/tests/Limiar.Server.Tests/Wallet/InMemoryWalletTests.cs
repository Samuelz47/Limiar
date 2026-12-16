using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Wallet;

/// <summary>M2-T7: carteira e escrow em memória (regra de ouro 5, 03 §5). O contrato está em <see cref="WalletContractTests"/>.</summary>
public sealed class InMemoryWalletTests : WalletContractTests
{
    private readonly InMemoryEscrowStore _escrow = new();
    private InMemoryWalletService _wallet = null!;

    protected override Task InitializeBackendAsync()
    {
        _wallet = new InMemoryWalletService(_escrow, new InMemoryWalletOptions { InitialBalance = Start });
        Wallet = _wallet;
        Escrow = _escrow;
        _wallet.SetBalance("a", Start);
        _wallet.SetBalance("b", Start);
        return Task.CompletedTask;
    }

    protected override string U(string alias) => alias;

    protected override Task SetBalanceAsync(string alias, long balance)
    {
        _wallet.SetBalance(alias, balance);
        return Task.CompletedTask;
    }

    protected override Task<long> TotalAsync() =>
        Task.FromResult(_wallet.TotalUserBalance + _escrow.TotalStack + _wallet.TotalHouseBalance);

    protected override Task<IReadOnlyList<LedgerEntry>> LedgerAsync() => Task.FromResult(_wallet.Ledger);

    [Fact]
    public async Task New_account_starts_with_the_configured_dev_balance()
    {
        Assert.Equal(Start, await Wallet.GetBalanceAsync("nova"));
        Assert.Equal(0, await Wallet.GetHouseBalanceAsync("rookie"));
    }
}
