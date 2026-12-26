using Limiar.Contracts;
using Limiar.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Wallet;

/// <summary>
/// M4-T2: a mesma suíte de contrato de <see cref="WalletContractTests"/> contra o <see cref="PgWalletService"/> (PostgreSQL
/// real, Testcontainers, banco novo por teste), mais o que só existe no banco: append-only (P-71), limites da chave,
/// usuário sem conta, crash recovery (LED-05).
/// </summary>
[Collection("pg")]
public sealed class PgWalletTests(PgContainerFixture pg) : WalletContractTests
{
    private readonly Dictionary<string, string> _users = new(StringComparer.Ordinal);
    private PgDatabase _db = null!;

    protected override async Task InitializeBackendAsync()
    {
        _db = await pg.CreateAsync();
        Wallet = _db.Wallet;
        Escrow = _db.Escrow;
        _users["a"] = await _db.NewUserAsync(Start);
        _users["b"] = await _db.NewUserAsync(Start);
    }

    public override async Task DisposeAsync() => await _db.DisposeAsync();


    protected override string U(string alias) => _users[alias];

    protected override Task SetBalanceAsync(string alias, long balance) => _db.SetBalanceAsync(U(alias), balance);

    protected override Task<long> TotalAsync() => _db.ChipsInSystemAsync();

    protected override Task<IReadOnlyList<LedgerEntry>> LedgerAsync() => _db.TableLedgerAsync();

    // ------------------------------------------------ só no banco

    [Fact]
    public async Task Ledger_tables_are_append_only_in_the_database()
    {
        await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(U("a")), 300, "k1"));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 1, "rookie", EscrowOwner.Bot, 300, "b1"));

        foreach (var sql in new[]
                 {
                     "UPDATE chip_ledger SET delta = delta - 1",
                     "DELETE FROM chip_ledger",
                     "TRUNCATE chip_ledger",
                     "UPDATE house_ledger SET delta = delta - 1",
                     "DELETE FROM house_ledger",
                     "TRUNCATE house_ledger",
                     "UPDATE wallet_operations SET amount = amount + 1",
                     "UPDATE wallet_operations SET user_id = NULL, owner_type = 'bot'",
                     "DELETE FROM wallet_operations",
                     "TRUNCATE wallet_operations CASCADE",
                 })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync(sql));
            Assert.Equal(PostgresErrorCodes.RestrictViolation, ex.SqlState);
        }

        // O único UPDATE aceito em wallet_operations é o do estorno (desfecho da chave).
        Assert.Equal(1, await _db.ExecAsync("UPDATE wallet_operations SET outcome = 'WRONG_PHASE', updated_at = now() WHERE idempotency_key = 'k1'"));
        Assert.Equal(2, await _db.ScalarAsync("SELECT count(*) FROM chip_ledger WHERE reason <> 'signup_grant'") + await _db.ScalarAsync("SELECT count(*) FROM house_ledger"));
    }

    [Fact]
    public async Task Keys_longer_than_the_column_are_refused_before_touching_the_database()
    {
        await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(U("a")), 300, "k1"));
        await Assert.ThrowsAsync<ArgumentException>(async () => await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 1, new string('x', 101))));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Wallet.RevertTopUpAsync(new TopUpRequest("t1", 0, 1, new string('x', 94)), ErrorCodes.WrongPhase)); // revert: + 94 > 100
        Assert.True((await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 1, new string('x', 93)))).Ok);
        Assert.True((await Wallet.RevertTopUpAsync(new TopUpRequest("t1", 0, 1, new string('x', 93)), ErrorCodes.WrongPhase)).Ok);
    }

    [Fact]
    public async Task Key_already_used_by_another_kind_of_ledger_entry_is_a_conflict_without_effect()
    {
        // O cadastro de "a" lançou signup:{id} no chip_ledger (fora de wallet_operations).
        var before = (await TotalAsync(), await Wallet.GetBalanceAsync(U("a")));
        var r = await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(U("a")), 300, "signup:" + U("a")));
        Assert.Equal((false, ErrorCodes.InvalidAmount, true), (r.Ok, r.Code, r.Replayed));
        Assert.Equal(before, (await TotalAsync(), await Wallet.GetBalanceAsync(U("a"))));
        Assert.Empty(await Escrow.ListAsync());
    }

    [Fact]
    public async Task User_without_an_account_has_no_wallet()
    {
        Assert.Equal(0, await Wallet.GetBalanceAsync("tester_alguem")); // sub de token sem conta no banco
        Assert.Equal(0, await Wallet.GetBalanceAsync(Guid.NewGuid().ToString()));
        Assert.Equal(ErrorCodes.InsufficientBalance,
            (await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User("tester_alguem"), 300, "k1"))).Code);
        Assert.Equal(ErrorCodes.InsufficientBalance,
            (await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(Guid.NewGuid().ToString()), 300, "k2"))).Code);
        Assert.Null(await Escrow.FindByUserAsync("tester_alguem"));
        Assert.Empty(await Escrow.ListAsync());
    }

    /// <summary>
    /// SEC-M4L-06: mesas e hub comparam o <c>userId</c> como texto. Outra escrita do uuid de uma conta sentada e com saldo não vê a
    /// carteira nem o escrow dela, e não movimenta ficha nenhuma.
    /// </summary>
    [Theory]
    [InlineData("ABCDEF01-2345-4789-ABCD-EF0123456789")]
    [InlineData("abcdef01-2345-4789-abcd-ef012345678A")] // uma letra só
    [InlineData("abcdef0123454789abcdef0123456789")]
    [InlineData("{abcdef01-2345-4789-abcd-ef0123456789}")]
    [InlineData("(abcdef01-2345-4789-abcd-ef0123456789)")]
    [InlineData(" abcdef01-2345-4789-abcd-ef0123456789")]
    [InlineData("abcdef01-2345-4789-abcd-ef0123456789\n")]
    public async Task SEC_M4L_06_only_the_canonical_id_reaches_the_account(string other)
    {
        var id = await _db.NewUserAsync(Start, Guid.Parse(other.EndsWith('A') ? "abcdef01-2345-4789-abcd-ef012345678a" : "abcdef01-2345-4789-abcd-ef0123456789"));
        var buyIn = new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(id), 300, "k1");
        Assert.True((await Wallet.BuyInAsync(buyIn)).Ok);
        Assert.Equal((id, 700L), ((await Escrow.FindByUserAsync(id))!.Owner.UserId, await Wallet.GetBalanceAsync(id)));
        var before = (await TotalAsync(), (await LedgerAsync()).Count, await _db.ScalarAsync("SELECT count(*) FROM wallet_operations"));

        Assert.Equal(0, await Wallet.GetBalanceAsync(other));
        Assert.False(_db.Wallet.TryGetCachedBalance(other, out _));
        Assert.Null(await Escrow.FindByUserAsync(other));
        var stranger = EscrowOwner.User(other);
        Assert.Equal(ErrorCodes.InsufficientBalance, (await Wallet.BuyInAsync(buyIn with { TableId = "t2", Owner = stranger, IdempotencyKey = "k2" })).Code);
        Assert.Equal(ErrorCodes.InsufficientBalance, (await Wallet.BuyInAsync(buyIn with { Owner = stranger })).Code); // nem o replay da chave
        // Estorno: o buy-in com esse dono nunca debitou, então não há ficha a devolver.
        Assert.Equal(ErrorCodes.NotSeated, (await Wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn with { Owner = stranger }))).Code);
        // Devolução do escrow: é crédito, falha alto.
        var refund = CashOutRequest.RefundOf((await Escrow.FindByUserAsync(id))!);
        await Assert.ThrowsAsync<ArgumentException>(async () => await Wallet.CashOutAsync(refund with { RefundsTo = stranger }));

        Assert.Equal(before, (await TotalAsync(), (await LedgerAsync()).Count, await _db.ScalarAsync("SELECT count(*) FROM wallet_operations")));
        Assert.Equal((300L, 700L), ((await Escrow.FindByUserAsync(id))!.Stack, await Wallet.GetBalanceAsync(id)));

        // O dono lido do escrow já vem canônico: a devolução de verdade paga tudo.
        Assert.Equal(WalletResult.Success(Start), await Wallet.CashOutAsync(refund));
        Assert.Empty(await Escrow.ListAsync());
    }

    [Fact]
    public async Task Balance_cache_follows_every_operation_without_io()
    {
        var a = U("a");
        Assert.False(_db.Wallet.TryGetCachedBalance(a, out _));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(a), 300, "k1"));
        Assert.True(_db.Wallet.TryGetCachedBalance(a, out var b1) && b1 == 700);
        await Wallet.TopUpAsync(new TopUpRequest("t1", 0, 200, "r1"));
        Assert.True(_db.Wallet.TryGetCachedBalance(a, out var b2) && b2 == 500);
        await Wallet.CashOutAsync(new CashOutRequest("t1", 0, 450, "c1"));
        Assert.True(_db.Wallet.TryGetCachedBalance(a, out var b3) && b3 == 950);
    }

    [Fact]
    public async Task LED_05_crash_recovery_returns_every_escrow_once()
    {
        var a = U("a");
        var b = U("b");
        await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(a), 300, "k1"));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 1, "rookie", EscrowOwner.User(b), 500, "k2"));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 2, "rookie", EscrowOwner.Bot, 400, "b1"));
        await Wallet.BuyInAsync(new BuyInRequest("t9", 3, "high", EscrowOwner.Bot, 5_000, "b2"));
        // Mão 1 gravada: "a" ganhou 200 do bot. A mão 2 estava em curso quando o processo caiu (anulada).
        await Escrow.PersistHandAsync("t1", 1, [new EscrowStack(0, 500), new EscrowStack(1, 500), new EscrowStack(2, 200)]);
        var granted = await _db.GrantedAsync();
        Assert.Equal(granted, await TotalAsync());

        var report = await _db.Ledger.RecoverEscrowAsync();

        Assert.Equal(new LedgerRecoveryReport(4, 1_000, 5_200, 0), report);
        Assert.Empty(await Escrow.ListAsync());
        Assert.Equal((1_200L, 1_000L), (await Wallet.GetBalanceAsync(a), await Wallet.GetBalanceAsync(b)));
        Assert.Equal((-200L, 0L), (await Wallet.GetHouseBalanceAsync("rookie"), await Wallet.GetHouseBalanceAsync("high")));
        Assert.Equal(granted, await TotalAsync()); // Σ carteiras + banca = antes da mão anulada
        Assert.Equal(0, await Wallet.GetTableNetAsync("t1"));
        Assert.Equal(4, await _db.ScalarAsync("SELECT count(*) FROM wallet_operations WHERE kind = 'crash'"));
        Assert.Equal(2, await _db.ScalarAsync("SELECT count(*) FROM chip_ledger WHERE reason = 'crash_refund'"));

        // Outro boot: nada a fazer, nada creditado de novo. O usuário pode voltar a sentar.
        Assert.Equal(new LedgerRecoveryReport(0, 0, 0, 0), await _db.Ledger.RecoverEscrowAsync());
        Assert.Equal(granted, await TotalAsync());
        Assert.True((await Wallet.BuyInAsync(new BuyInRequest("t2", 0, "rookie", EscrowOwner.User(a), 300, "k3"))).Ok);
    }

    [Fact]
    public async Task LED_05_concurrent_recoveries_credit_once()
    {
        await Wallet.BuyInAsync(new BuyInRequest("t1", 0, "rookie", EscrowOwner.User(U("a")), 300, "k1"));
        await Wallet.BuyInAsync(new BuyInRequest("t1", 1, "rookie", EscrowOwner.Bot, 400, "b1"));
        var granted = await _db.GrantedAsync();

        var reports = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _db.Ledger.RecoverEscrowAsync())));

        Assert.Equal(2, reports.Sum(r => r.Refunded));
        Assert.Equal(Start, await Wallet.GetBalanceAsync(U("a")));
        Assert.Equal(0, await Wallet.GetHouseBalanceAsync("rookie"));
        Assert.Equal(granted, await TotalAsync());
    }
}
