using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Purchases;
using Limiar.Server.Tests.Persistence;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Purchases;

/// <summary>Os roteiros de <c>docs/qa</c> que conhecem a compra (P-570, P-573), rodados pelo <c>psql</c> como o PO os roda.</summary>
public sealed class PurchaseSqlTests(ManualAdjustFixture fx, ITestOutputHelper output) : IClassFixture<ManualAdjustFixture>
{
    private static readonly PurchaseLimits Limits = PurchaseService.LimitsOf(EconomyConfig.Load(Path.Combine(AppContext.BaseDirectory, "config", "economy.json")));

    private async Task<string> RunAsync(string script, params string[] vars)
    {
        var (exit, text) = await fx.RunAsync(script, vars);
        output.WriteLine(text);
        return exit == 0 ? text : "RECUSADO " + text;
    }

    private static async Task<StorePurchase> BuyAsync(PgDatabase db, string user, string number, string sku = "chips_5k", bool refund = false)
    {
        var store = new PgPurchaseStore(db.DataSource);
        var now = DateTimeOffset.UtcNow;
        var device = Guid.Parse(user).ToByteArray();
        var intent = await store.OpenAsync(Guid.Parse(user), device, device, "google", sku, now, Limits);
        var sale = new StorePurchase("google", number, "tok-" + number, sku, StoreMoney.Paid, now) { IntentId = intent.IntentId, PaidAt = now, PriceMicros = 4_900_000, Currency = "BRL" };
        Assert.Equal(ChipPurchaseOutcome.Credited, (await store.ApplyAsync(sale, now, Limits)).Outcome);
        if (refund) await store.ApplyAsync(sale with { Money = StoreMoney.Refunded }, now, Limits);
        return sale;
    }

    [Fact]
    public async Task Conservation_stays_closed_with_purchases_refunds_debt_and_a_manual_adjustment()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var (a, b) = (await db.NewUserAsync(5_000), await db.NewUserAsync(5_000));
        await BuyAsync(db, b, "GPA.sql-1", "chips_15k");

        // Mesa com 100 fichas perdidas, como no 4404 da recompra fora do escrow.
        foreach (var (user, seat) in new[] { (a, 0), (b, 1) })
            Assert.Equal(LedgerStatus.Ok, (await db.Ledger.BuyInAsync("mdiv", seat, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(user)), 400, $"buyin:mdiv:{seat}")).Status);
        await db.Ledger.TopUpAsync("mdiv", 0, 100, "rebuy:mdiv");
        await db.ExecAsync("UPDATE table_escrow SET stack = stack - 100 WHERE table_id = 'mdiv' AND seat = 0");
        await db.Ledger.RecoverEscrowAsync();

        // A gasta tudo e a loja reembolsa: dívida de 5.000.
        await db.SetBalanceAsync(a, 0);
        await BuyAsync(db, a, "GPA.sql-2");
        await db.SetBalanceAsync(a, 0);
        var sale = new StorePurchase("google", "GPA.sql-2", "tok-GPA.sql-2", "chips_5k", StoreMoney.Refunded, DateTimeOffset.UtcNow);
        await new PgPurchaseStore(db.DataSource).ApplyAsync(sale, DateTimeOffset.UtcNow, Limits);

        // O ajuste credita 100, e os 100 abatem a dívida na mesma transação.
        var adjust = await RunAsync("ajuste-manual.sql", "mesa=mdiv", $"conta={a}", "valor=100", "alerta=4404", "operador=po", "motivo=prova do abate da divida", "confirmar=SIM");
        Assert.Contains("100 fichas do credito abateram", adjust);
        Assert.Equal((0L, 4_900L), (await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{a}'"), await new PgPurchaseStore(db.DataSource).GetDebtAsync(Guid.Parse(a))));

        var queries = await RunAsync("economy-queries.sql");
        Assert.Matches(@"(?s)== A1 .*?\| +t\s", queries);
        Assert.Matches(@"(?s)== A4 .*?\(0 rows\)", queries);
        Assert.Matches(@"(?s)== M7 .*? \d \| +1 \| +\d+\.\d \| +\d+\.\d\d \| f", queries);
        Assert.Contains("ok=true", await RunAsync("conservation.sql"));
        Assert.Matches(@"(?s)== D9 .*?\| t", await RunAsync("ajuste-manual-diagnostico.sql"));

        // A auditoria acusa de verdade quando a compra e o ledger divergem.
        await fx.SuperuserAsync("UPDATE purchases SET state = 'credited', refund_via = NULL, debt = 0, refund_debited = 0 WHERE store_transaction_id = 'GPA.sql-2'");
        Assert.Matches(@"(?s)== A4 .*?lancamentos", await RunAsync("economy-queries.sql"));
    }

    /// <summary>P-662: com a dívida da troca aberta, os motivos de lançamento são os de sempre e as contas fecham.</summary>
    [Fact]
    public async Task Conservation_stays_closed_while_the_wrong_account_of_a_swap_still_owes()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var (wrong, right) = (await db.NewUserAsync(0), await db.NewUserAsync(300));
        var store = new PgPurchaseStore(db.DataSource);
        var (now, by) = (DateTimeOffset.UtcNow, new PurchaseOperator("po", "conta trocada no comando"));
        var sale = new StorePurchase("apple", "2000000662", null, "chips_5k", StoreMoney.Paid, now) { PaidAt = now, PriceMicros = 4_900_000, Currency = "BRL" };
        var id = (await store.ApplyAsync(sale, now, Limits)).Id!.Value;
        Assert.Equal(RefundStatus.Ok, (await store.CreditDoubtfulAsync(id, Guid.Parse(wrong), by, true, now, Limits)).Status);
        await db.SetBalanceAsync(wrong, 1_200);
        Assert.Equal(RefundStatus.Ok, (await store.SwapManualCreditAsync(id, Guid.Parse(wrong), Guid.Parse(right), by, true, now, Limits)).Status);
        Assert.Equal(3_800, await store.GetDebtAsync(Guid.Parse(wrong)));

        async Task CheckAsync()
        {
            var queries = await RunAsync("economy-queries.sql");
            Assert.Matches(@"(?s)== A1 .*?\| +t\s", queries);
            Assert.Matches(@"(?s)== A4 .*?\(0 rows\)", queries);
            Assert.Contains("ok=true", await RunAsync("conservation.sql"));
            Assert.Matches(@"(?s)== D9 .*?\| t", await RunAsync("ajuste-manual-diagnostico.sql"));
        }
        await CheckAsync();

        // E o quadro acusa de verdade: dívida que sumiu sem lançamento, crédito que não saiu de uma terceira conta, saldo de quem deve.
        async Task AccusesAsync(string problem, string breaks, string repairs)
        {
            await fx.SuperuserAsync(breaks);
            Assert.Matches($@"(?s)== A4 .*?\n +{problem} +\|", await RunAsync("economy-queries.sql"));
            await fx.SuperuserAsync(repairs);
        }
        await AccusesAsync("troca", $"UPDATE purchases SET swap_debt = 0 WHERE id = {id}",
            $"ALTER TABLE purchases DISABLE TRIGGER purchases_guard; UPDATE purchases SET swap_debt = 3800 WHERE id = {id}; ALTER TABLE purchases ENABLE TRIGGER purchases_guard");
        await AccusesAsync("outra conta", $"UPDATE purchases SET swapped_from = NULL, swap_debt = 0 WHERE id = {id}",
            $"ALTER TABLE purchases DISABLE TRIGGER purchases_guard; UPDATE purchases SET swapped_from = '{wrong}', swap_debt = 3800 WHERE id = {id}; ALTER TABLE purchases ENABLE TRIGGER purchases_guard");
        await AccusesAsync("divida", $"UPDATE wallets SET balance = 1 WHERE user_id = '{wrong}'", $"UPDATE wallets SET balance = 0 WHERE user_id = '{wrong}'");
        await CheckAsync();
        // Quitada: o banco é dos outros testes também.
        await db.ExecAsync($"UPDATE wallets SET balance = 3800 WHERE user_id = '{wrong}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) VALUES ('{wrong}', 3800, 3800, 'admin_adjust', 'troca:{wrong}'); SELECT limiar_settle_chip_debt('{wrong}', 'troca:{wrong}')");
        Assert.Equal(0, await store.GetDebtAsync(Guid.Parse(wrong)));
        await CheckAsync();
    }

    /// <summary>SEC-R300-01: lançamento da compra em conta alheia é erro também depois de essa conta ser excluída; compra de conta excluída, não.</summary>
    [Fact]
    public async Task The_purchase_audit_still_accuses_a_stray_entry_of_a_deleted_account()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var (buyer, stray, gone) = (await db.NewUserAsync(0), await db.NewUserAsync(0), await db.NewUserAsync(0));
        await BuyAsync(db, buyer, "GPA.r300-1");
        await BuyAsync(db, gone, "GPA.r300-2");
        async Task DeleteAsync(string user)
        {
            await db.ExecAsync($"SELECT limiar_request_deletion('{user}', 'app', NULL, NULL)");
            await db.ExecAsync($"SELECT limiar_finalize_deletion('{user}')");
        }
        await DeleteAsync(gone);
        Assert.Matches(@"(?s)== A4 .*?\(0 rows\)", await RunAsync("economy-queries.sql"));

        var id = await db.ScalarAsync("SELECT id FROM purchases WHERE store_transaction_id = 'GPA.r300-1'");
        await db.ExecAsync($"UPDATE wallets SET balance = 70 WHERE user_id = '{stray}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key) VALUES ('{stray}', 70, 70, 'chip_purchase', 'iap:{id}', 'r300:{stray}')");
        var accused = $@"(?s)== A4 .*?\n +outra conta +\| +{id} +\| {stray}";
        Assert.Matches(accused, await RunAsync("economy-queries.sql"));
        await DeleteAsync(stray);
        Assert.Matches(accused, await RunAsync("economy-queries.sql"));
        // O ledger não se edita: some a compra, para os outros testes do banco.
        await fx.SuperuserAsync($"DELETE FROM purchases WHERE id = {id}");
    }

    [Fact]
    public async Task IAP_41_the_receipt_is_a_fact_only_for_the_account_that_bought()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var (a, b) = (await db.NewUserAsync(0), await db.NewUserAsync(0));
        await fx.SuperuserAsync($"UPDATE users SET display_name = 'Raposa_Unica_1' WHERE id = '{a}'; UPDATE users SET display_name = 'Raposa_Unica_2' WHERE id = '{b}'");
        await BuyAsync(db, a, "GPA.fato-1");
        await BuyAsync(db, b, "GPA.fato-2");
        var month = "mes=" + DateTime.UtcNow.ToString("yyyy-MM");
        var found = await RunAsync("conta-excluir-achar.sql", "nome=Raposa_Unica_1", month, "recibo=GPA.fato-1");
        Assert.Contains(a, found);
        Assert.Contains("| recibo", found); // a prova que o agendamento recebe: 7 dias
        Assert.Contains("NENHUMA", await RunAsync("conta-excluir-achar.sql", "nome=Raposa_Unica_1", month, "recibo=GPA.fato-2")); // de outra conta
        Assert.Contains("RECUSADO", await RunAsync("conta-excluir-achar.sql", "nome=Raposa_Unica_1", "recibo=GPA.fato-1"));       // um fato só
        Assert.Contains("RECUSADO", await RunAsync("conta-excluir-achar.sql", "nome=Raposa_Unica_1", month, "recibo=x y"));
        await fx.SuperuserAsync($"""
            INSERT INTO purchases (user_id, store, store_transaction_id, sku, chips, state, reject_reason, store_checked_at) VALUES ('{a}', 'google', 'GPA.recusada', 'chips_5k', 5000, 'rejected', 'quantity', now());
            INSERT INTO purchases (user_id, store, store_transaction_id, sku, chips, state, is_test, credited_at, store_checked_at) VALUES ('{a}', 'google', 'GPA.teste', 'chips_5k', 5000, 'credited', true, now(), now())
            """);
        foreach (var number in new[] { "GPA.recusada", "GPA.teste" }) Assert.Contains("NENHUMA", await RunAsync("conta-excluir-achar.sql", "nome=Raposa_Unica_1", month, "recibo=" + number));
        Assert.Contains("AGENDADA", await RunAsync("conta-excluir-agendar.sql", $"conta={a}", "prova=recibo", "confirmar=SIM"));
        Assert.Equal(7, await db.ScalarAsync($"SELECT round(extract(epoch FROM deletion_scheduled_at - deletion_opened_at) / 86400) FROM users WHERE id = '{a}'"));
        // As duas linhas à mão não têm lançamento: fora, para a conservação dos outros testes.
        await fx.SuperuserAsync("DELETE FROM purchases WHERE store_transaction_id IN ('GPA.recusada', 'GPA.teste')");
    }
}
