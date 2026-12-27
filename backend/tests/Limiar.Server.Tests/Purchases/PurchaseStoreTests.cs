using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Purchases;
using Limiar.Server.Tests.Persistence;
using Npgsql;

namespace Limiar.Server.Tests.Purchases;

/// <summary>
/// Entrega, reembolso, dívida e travas (03 §3.9.15) no PostgreSQL real, com o papel <c>limiar_app</c> e o relógio do teste. Cada passo
/// confere a carteira contra o ledger e a compra contra os lançamentos dela.
/// </summary>
public sealed class PurchaseStoreTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>, IAsyncLifetime
{
    private static readonly PurchaseLimits Limits = PurchaseService.LimitsOf(EconomyConfig.Load(Path.Combine(AppContext.BaseDirectory, "config", "economy.json")));
    private static readonly PurchaseOperator Po = new("po-teste", "pedido do jogador por e-mail");
    private readonly PgDatabase _db = new(fx.AppConnectionString);
    private PgPurchaseStore Store => new(_db.DataSource);
    private DateTimeOffset _now = new(2026, 12, 7, 13, 0, 0, TimeSpan.Zero); // segunda, 10h em Brasília

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _db.DisposeAsync();

    private sealed record Buyer(string Id, byte[] Device)
    {
        public Guid User => Guid.Parse(Id);
    }

    private async Task<Buyer> BuyerAsync(long balance = 0, byte[]? device = null)
    {
        var id = await _db.NewUserAsync(balance);
        return new Buyer(id, device ?? Guid.Parse(id).ToByteArray());
    }

    private Task<OpenResult> OpenAsync(Buyer b, string store = "google", string sku = "chips_5k") => Store.OpenAsync(b.User, b.Device, b.Device, store, sku, _now, Limits);

    private async Task<Guid> IntentAsync(Buyer b, string store = "google", string sku = "chips_5k")
    {
        var r = await OpenAsync(b, store, sku);
        Assert.Equal(OpenStatus.Opened, r.Status);
        return r.IntentId;
    }

    private StorePurchase Sale(Guid? intent, string store = "google", string sku = "chips_5k", StoreMoney money = StoreMoney.Paid, bool test = false)
    {
        var n = Guid.NewGuid().ToString("N");
        return store == "google"
            ? new StorePurchase(store, "GPA." + n, "tok" + n, sku, money, _now) { IntentId = intent, PaidAt = _now, IsTest = test }
            : new StorePurchase(store, Random.Shared.NextInt64(1, long.MaxValue).ToString(), null, sku, money, _now) { IntentId = intent, PaidAt = _now, IsTest = test };
    }

    private Task<ChipPurchaseResult> ApplyAsync(StorePurchase p) => Store.ApplyAsync(p, _now, Limits);

    private async Task<(StorePurchase Sale, long Id)> BuyAsync(Buyer b, string store = "google", string sku = "chips_5k")
    {
        var sale = Sale(await IntentAsync(b, store, sku), store, sku);
        var r = await ApplyAsync(sale);
        Assert.Equal(ChipPurchaseOutcome.Credited, r.Outcome);
        return (sale, r.Id!.Value);
    }

    private Task<ChipPurchaseResult> RefundAsync(StorePurchase p) => ApplyAsync(p with { Money = StoreMoney.Refunded, CheckedAt = _now });
    private Task<long> BalanceAsync(Buyer b) => _db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{b.Id}'");
    private Task<long> DebtAsync(Buyer b) => Store.GetDebtAsync(b.User);
    private Task<long> DueAsync(long id, PurchaseAlerts a) => _db.ScalarAsync($"SELECT (alerts_due & ~alerts_sent & {(int)a}) FROM purchases WHERE id = {id}");
    private Task<long> FlagsAsync(Buyer b, string kind) => _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE user_id = '{b.Id}' AND kind = '{kind}'");
    private Task<long> LoginAsync(Buyer b, DateOnly day) => new PgRewardsStore(_db.DataSource).ClaimAsync(b.User, day, [200, 250, 300]).ContinueWith(t => t.Result.Balance);

    /// <summary>Carteira = Σ do ledger; cada compra com conta = os lançamentos com o ref dela; dívida &gt; 0 ⇒ saldo 0 (03 §3.9.15, auditoria).</summary>
    private async Task AuditAsync(Buyer b, long balance, long debt)
    {
        Assert.Equal((balance, debt), (await BalanceAsync(b), await DebtAsync(b)));
        Assert.Equal(balance, await _db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE user_id = '{b.Id}'"));
        Assert.Equal(0, await _db.ScalarAsync($"""
            SELECT count(*) FROM purchases p WHERE user_id = '{b.Id}' AND
              (CASE WHEN credited_at IS NULL THEN 0 ELSE chips END) - refund_debited <>
              (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = 'iap:' || p.id AND user_id = p.user_id)
            """));
        Assert.Equal(0, await _db.ScalarAsync($"""
            SELECT count(*) FROM purchases p WHERE swapped_from = '{b.Id}' AND
              swap_debt <> (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = 'iap:' || p.id AND user_id = p.swapped_from)
            """));
        if (debt > 0) Assert.Equal(0, balance);
    }

    // ------------------------------------------------------------------ entrega

    [Theory, InlineData("google"), InlineData("apple")]
    public async Task IAP_09_five_simultaneous_confirmations_credit_once(string store)
    {
        var b = await BuyerAsync(100);
        var sale = Sale(await IntentAsync(b, store), store);
        var all = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ApplyAsync(sale)));
        Assert.Single(all, r => r.Outcome == ChipPurchaseOutcome.Credited);
        Assert.Equal(4, all.Count(r => r.Outcome == ChipPurchaseOutcome.AlreadyCredited));
        Assert.Equal(ChipPurchaseOutcome.AlreadyCredited, (await ApplyAsync(sale)).Outcome); // resposta perdida e repetida
        await AuditAsync(b, 5_100, 0);
    }

    [Fact]
    public async Task IAP_12_no_account_or_a_leaving_one_is_never_credited()
    {
        var orphan = await ApplyAsync(Sale(Guid.NewGuid()));
        Assert.Equal((ChipPurchaseOutcome.Rejected, "no_account"), (orphan.Outcome, orphan.Reason));
        Assert.Equal((int)PurchaseAlerts.NotCredited, await DueAsync(orphan.Id!.Value, PurchaseAlerts.NotCredited));
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE id = {orphan.Id} AND (purchase_token IS NOT NULL OR country IS NOT NULL)"));

        var b = await BuyerAsync(300);
        var sale = Sale(await IntentAsync(b));
        await _db.ExecAsync($"SELECT limiar_request_deletion('{b.Id}', 'app', NULL, NULL)");
        var r = await ApplyAsync(sale);
        Assert.Equal((ChipPurchaseOutcome.Rejected, "no_account"), (r.Outcome, r.Reason));
        Assert.Equal(300, await BalanceAsync(b));
    }

    /// <summary>O sandbox venceu entre a consulta e a gravação: não há dinheiro, então pode finalizar. Pendente e creditada não são recusa.</summary>
    [Fact]
    public async Task IAP_49_only_a_recorded_refusal_is_final()
    {
        var b = await BuyerAsync();
        var test = await ApplyAsync(Sale(await IntentAsync(b, "apple"), "apple", test: true));
        Assert.Equal((ChipPurchaseOutcome.Rejected, "test"), (test.Outcome, test.Reason));
        Assert.True(await Store.IsRefusalFinalAsync(test.Id!.Value, b.User));
        var (_, credited) = await BuyAsync(b, "apple");
        var pending = await ApplyAsync(Sale(await IntentAsync(b), money: StoreMoney.Pending));
        foreach (var id in new[] { credited, pending.Id!.Value, long.MaxValue }) Assert.False(await Store.IsRefusalFinalAsync(id, b.User));
        // Sem abertura conhecida e pedida por uma conta que não existe mais: na dúvida, não finaliza.
        var orphan = await ApplyAsync(Sale(null, "apple") with { PaidAt = _now.AddYears(-1) });
        Assert.False(await Store.IsRefusalFinalAsync(orphan.Id!.Value, Guid.NewGuid()));
    }

    [Fact]
    public async Task IAP_13_a_banned_account_receives_what_was_paid_and_a_pending_one_credits_once_when_it_settles()
    {
        var b = await BuyerAsync();
        var sale = Sale(await IntentAsync(b), money: StoreMoney.Pending) with { TransactionId = null };
        Assert.Equal(ChipPurchaseOutcome.Pending, (await ApplyAsync(sale)).Outcome);
        await AuditAsync(b, 0, 0);
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.Id}'");
        _now += TimeSpan.FromDays(2);
        var paid = sale with { Money = StoreMoney.Paid, TransactionId = "GPA.pendente-" + b.Id[..8], CheckedAt = _now, PaidAt = _now };
        Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(paid)).Outcome);
        Assert.Equal(ChipPurchaseOutcome.AlreadyCredited, (await ApplyAsync(paid)).Outcome);
        await AuditAsync(b, 5_000, 0);
    }

    [Fact]
    public async Task IAP_14_seated_credits_the_wallet_and_not_the_stack()
    {
        var b = await BuyerAsync(1_000);
        var sale = Sale(await IntentAsync(b));
        await _db.Ledger.BuyInAsync("I14", 0, RoomTier.Mid, LedgerOwner.User(b.User), 1_000, "buyin:I14:0:" + b.Id);
        Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(sale)).Outcome);
        await AuditAsync(b, 5_000, 0);
        Assert.Equal(1_000, (await _db.Ledger.FindEscrowByUserAsync(b.User))!.Stack);
        await _db.Ledger.CashOutAsync("I14", 0, 1_000, "cashout:I14:0:" + b.Id);
    }

    [Fact]
    public async Task IAP_01_and_SEC_R244_13_the_table_matters_only_for_a_new_purchase()
    {
        var b = await BuyerAsync();
        var intent = await IntentAsync(b);
        Assert.Equal(ChipPurchaseOutcome.UnknownSku, (await ApplyAsync(Sale(intent, sku: "chips_999"))).Outcome);
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE intent_id = '{intent}'"));
        // Vale o SKU da loja, mesmo diferente do da abertura.
        var other = Sale(intent, sku: "chips_15k");
        var credited = await ApplyAsync(other);
        await AuditAsync(b, 15_000, 0);
        // O SKU sai da tabela: o reembolso da compra gravada continua funcionando.
        var without = Limits with { Packs = new Dictionary<string, long> { ["chips_5k"] = 5_000 } };
        Assert.Equal(ChipPurchaseOutcome.Refunded, (await Store.ApplyAsync(other with { Money = StoreMoney.Refunded }, _now, without)).Outcome);
        await AuditAsync(b, 0, 0);
        Assert.Equal(1, await _db.ScalarAsync($"SELECT refund_count FROM purchases WHERE id = {credited.Id}"));
    }

    [Fact]
    public async Task IAP_27_quantity_and_unpaid_items_are_refused()
    {
        var b = await BuyerAsync();
        var intent = await IntentAsync(b);
        Assert.Equal("quantity", (await ApplyAsync(Sale(intent) with { Quantity = 2 })).Reason);
        Assert.Equal("not_paid", (await ApplyAsync(Sale(intent) with { Free = true })).Reason);
        Assert.Equal("not_paid", (await ApplyAsync(Sale(null) with { TransactionId = null, Free = true })).Reason); // sem número e sem conta: nem linha
        await AuditAsync(b, 0, 0);
    }

    [Fact]
    public async Task IAP_26_test_purchases_need_the_switch_and_respect_the_daily_cap()
    {
        var b = await BuyerAsync();
        _now = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(40).AddHours(12), TimeSpan.Zero); // um dia só deste teste
        Assert.Equal("test", (await ApplyAsync(Sale(await IntentAsync(b), test: true))).Reason);
        Assert.True(await Store.SetSandboxAsync(_now.AddDays(14), Po, true, _now));
        // 190.000 já creditadas: cabe 5.000 e 15.000 não.
        foreach (var sku in new[] { "chips_80k", "chips_80k", "chips_15k", "chips_15k" })
            Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(Sale(await IntentAsync(await BuyerAsync(), sku: sku), sku: sku, test: true))).Outcome);
        Assert.Equal("test_cap", (await ApplyAsync(Sale(await IntentAsync(b, sku: "chips_15k"), sku: "chips_15k", test: true))).Reason);
        var ok = await ApplyAsync(Sale(await IntentAsync(b, "apple"), "apple", test: true));
        Assert.Equal(ChipPurchaseOutcome.Credited, ok.Outcome);
        await AuditAsync(b, 5_000, 0);
        // Vence sozinha.
        _now += TimeSpan.FromDays(15);
        Assert.Equal("test", (await ApplyAsync(Sale(await IntentAsync(b, "apple"), "apple", test: true))).Reason);
        await Assert.ThrowsAsync<PostgresException>(() => Store.SetSandboxAsync(_now.AddDays(15), Po, true, _now));
        await Store.SetSandboxAsync(null, Po, true, _now);
    }

    // ------------------------------------------------------------------ reembolso e dívida

    [Fact]
    public async Task IAP_15_the_full_example_wallet_table_video_and_login()
    {
        var b = await BuyerAsync();
        var (sale, id) = await BuyAsync(b);
        await _db.SetBalanceAsync(b.Id, 4_000);
        await _db.Ledger.BuyInAsync("I15", 0, RoomTier.Mid, LedgerOwner.User(b.User), 3_000, "buyin:I15:0:" + b.Id);
        await RefundAsync(sale);
        await AuditAsync(b, 0, 4_000);
        // A mesa não é tocada; a cobrança é no cash-out (3.500: os outros 500 vieram de um bot).
        await _db.ExecAsync("UPDATE table_escrow SET stack = 3500 WHERE table_id = 'I15'");
        var cash = await _db.Ledger.CashOutAsync("I15", 0, 3_500, "cashout:I15:0:1");
        Assert.Equal((LedgerStatus.Ok, 0L), (cash.Status, cash.Balance));
        await AuditAsync(b, 0, 500);
        Assert.Equal(3_500, -(await _db.Ledger.GetTableNetAsync("I15")) + 3_000); // o abate não leva o id da mesa: a INV-02-LEDGER só vê buy-in e cash-out

        var ads = new PgAdsStore(_db.DataSource);
        var limits = new AdLimits(3, 300, TimeSpan.Zero, TimeSpan.FromMinutes(30));
        var session = await ads.CreateSessionAsync(b.User, _now, limits);
        Assert.Equal(0, (await ads.CreditAsync(new AdCreditClaim("i15-" + b.Id, b.User, session.Nonce), _now, limits)).Balance);
        await AuditAsync(b, 0, 200);
        Assert.Equal(0, await LoginAsync(b, new DateOnly(2026, 12, 7)));       // dia 1: 200
        await AuditAsync(b, 0, 0);
        Assert.Equal(250, await LoginAsync(b, new DateOnly(2026, 12, 8)));
        Assert.Equal(5_000, await _db.ScalarAsync($"SELECT refund_debited FROM purchases WHERE id = {id}"));
    }

    [Fact]
    public async Task IAP_16_17_the_balance_covers_it_and_a_repeated_notice_has_one_effect_even_with_zero_balance()
    {
        var rich = await BuyerAsync(2_000);
        var (sale, _) = await BuyAsync(rich);
        await RefundAsync(sale);
        await AuditAsync(rich, 2_000, 0);

        var broke = await BuyerAsync();
        (sale, var id) = await BuyAsync(broke);
        await _db.SetBalanceAsync(broke.Id, 0);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => RefundAsync(sale)));
        await AuditAsync(broke, 0, 5_000);
        Assert.Equal(1, await _db.ScalarAsync($"SELECT refund_count FROM purchases WHERE id = {id}"));
        Assert.Equal(OpenStatus.Debt, (await OpenAsync(broke)).Status);
    }

    [Fact]
    public async Task IAP_18_24_a_refund_before_the_credit_voids_it_and_only_apple_can_bring_it_back()
    {
        foreach (var store in new[] { "google", "apple" })
        {
            var b = await BuyerAsync();
            var sale = Sale(await IntentAsync(b, store), store);
            Assert.Equal(ChipPurchaseOutcome.Refunded, (await RefundAsync(sale)).Outcome);
            var again = await ApplyAsync(sale);
            Assert.Equal(store == "apple" ? ChipPurchaseOutcome.Credited : ChipPurchaseOutcome.Refunded, again.Outcome);
            await AuditAsync(b, store == "apple" ? 5_000 : 0, 0);
        }
    }

    [Fact]
    public async Task IAP_19_24_a_reversed_refund_gives_back_only_what_was_debited_and_each_turn_counts_once()
    {
        var b = await BuyerAsync();
        var (sale, id) = await BuyAsync(b, "apple");
        await _db.SetBalanceAsync(b.Id, 1_000);
        await RefundAsync(sale);
        await AuditAsync(b, 0, 4_000);
        await _db.SetBalanceAsync(b.Id, 0);
        await _db.ExecAsync($"UPDATE wallets SET balance = 500 WHERE user_id = '{b.Id}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) VALUES ('{b.Id}', 500, 500, 'admin_adjust', 'x:{b.Id}'); SELECT limiar_settle_chip_debt('{b.Id}', 'x:{b.Id}')");
        await AuditAsync(b, 0, 3_500);
        await ApplyAsync(sale); // REFUND_REVERSED, consultado: "paga"
        await AuditAsync(b, 1_500, 0);
        Assert.Equal(0, await _db.ScalarAsync($"SELECT refund_strike::int FROM purchases WHERE id = {id}"));

        await _db.SetBalanceAsync(b.Id, 5_000);
        foreach (var expected in new long[] { 0, 5_000, 0, 5_000 })
        {
            if (expected == 0) { await RefundAsync(sale); await RefundAsync(sale); } else { await ApplyAsync(sale); await ApplyAsync(sale); }
            await AuditAsync(b, expected, 0);
        }
    }

    [Fact]
    public async Task IAP_24_45_an_older_answer_never_undoes_a_newer_one()
    {
        var b = await BuyerAsync();
        var (sale, _) = await BuyAsync(b, "apple");
        var older = sale with { Money = StoreMoney.Refunded, CheckedAt = _now.AddMinutes(1) };
        await ApplyAsync(sale with { CheckedAt = _now.AddMinutes(2) });
        Assert.Equal(ChipPurchaseOutcome.AlreadyCredited, (await ApplyAsync(older)).Outcome);
        await AuditAsync(b, 5_000, 0);
    }

    [Fact]
    public async Task IAP_20_two_refunds_pay_the_oldest_first()
    {
        var b = await BuyerAsync();
        var (first, id1) = await BuyAsync(b);
        var (second, id2) = await BuyAsync(b, sku: "chips_15k");
        await _db.SetBalanceAsync(b.Id, 0);
        await RefundAsync(second);
        await RefundAsync(first);
        await AuditAsync(b, 0, 20_000);
        await _db.ExecAsync($"UPDATE wallets SET balance = 6000 WHERE user_id = '{b.Id}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) VALUES ('{b.Id}', 6000, 6000, 'admin_adjust', 'y:{b.Id}'); SELECT limiar_settle_chip_debt('{b.Id}', 'y:{b.Id}')");
        await AuditAsync(b, 0, 14_000);
        Assert.Equal((0L, 14_000L), (await _db.ScalarAsync($"SELECT debt FROM purchases WHERE id = {id1}"), await _db.ScalarAsync($"SELECT debt FROM purchases WHERE id = {id2}")));
    }

    [Fact]
    public async Task IAP_44_a_partial_refund_moves_nothing_and_warns_once()
    {
        var b = await BuyerAsync();
        var (sale, id) = await BuyAsync(b, "apple");
        for (var i = 0; i < 2; i++) await ApplyAsync(sale with { PartialRefund = 40_000 });
        await AuditAsync(b, 5_000, 0);
        Assert.Equal((int)PurchaseAlerts.PartialRefund, await DueAsync(id, PurchaseAlerts.PartialRefund));
    }

    [Fact]
    public async Task IAP_38_every_credit_of_a_user_settles_and_a_new_reason_needs_a_decision()
    {
        // Todo motivo do ledger está aqui. Motivo novo: decida se credita usuário e, se sim, chame o abate e ponha na 1ª lista.
        string[] settles = ["DailyLogin", "AdReward", "TableCashout", "CrashRefund", "AdminAdjust", "ChipPurchase", "PurchaseRefundReversed"];
        string[] doesNot = ["SignupGrant", "TableBuyin", "ShopPurchase", "AccountDeleted", "PurchaseRefund"];
        Assert.Equal(Enum.GetNames<LedgerReason>().Order(), settles.Concat(doesNot).Order());

        // Login, vídeo e cash-out: IAP-15. Aqui, estornos, crash recovery, compra e volta de reembolso.
        async Task<Buyer> InDebtAsync()
        {
            var b = await BuyerAsync(3_000);
            var (sale, _) = await BuyAsync(b);
            await _db.Ledger.BuyInAsync("S" + b.Id[..8], 0, RoomTier.Mid, LedgerOwner.User(b.User), 1_000, "buyin:s:" + b.Id);
            await _db.Ledger.TopUpAsync("S" + b.Id[..8], 0, 1_000, $"rebuy:{b.Id}:{b.Id}");
            await _db.SetBalanceAsync(b.Id, 0);
            await RefundAsync(sale);
            await AuditAsync(b, 0, 5_000);
            return b;
        }
        var revert = await InDebtAsync();
        Assert.Equal(0, (await _db.Ledger.RevertTopUpAsync("S" + revert.Id[..8], 0, 1_000, $"rebuy:{revert.Id}:{revert.Id}", "TABLE_REFUSED")).Balance);
        await AuditAsync(revert, 0, 4_000);
        await _db.Ledger.CashOutAsync("S" + revert.Id[..8], 0, 1_000, "cashout:s:" + revert.Id);
        await AuditAsync(revert, 0, 3_000);

        var crash = await InDebtAsync();
        await _db.Ledger.RecoverEscrowAsync();
        await AuditAsync(crash, 0, 3_000);

        // Pagamento antigo que cai com dívida: credita e abate.
        var late = Sale(null) with { IntentId = await _db.DataSource.CreateCommand($"INSERT INTO purchase_intents (user_id, store, sku, device_mark, created_at) VALUES ('{crash.Id}', 'google', 'chips_5k', sha256('x'), '{_now:O}') RETURNING id").ExecuteScalarAsync() as Guid? };
        var r = await ApplyAsync(late);
        Assert.Equal((ChipPurchaseOutcome.Credited, 3_000L, 2_000L), (r.Outcome, r.DebtPaid, r.Balance!.Value));
        await AuditAsync(crash, 2_000, 0);
    }

    [Fact]
    public async Task IAP_38_the_longest_credit_key_still_fits_with_a_nine_digit_purchase()
    {
        var b = await BuyerAsync();
        await fx.SuperuserAsync($"""
            INSERT INTO purchases (id, user_id, store, store_transaction_id, sku, chips, state, refund_via, debt, credited_at, store_checked_at)
            VALUES (999999999, '{b.Id}', 'google', 'GPA.grande', 'chips_5k', 5000, 'refunded', 'store', 5000, now(), now())
            """);
        var key = $"revert:rebuy:{b.Id}:{b.Id}";
        Assert.Equal(86, key.Length);
        foreach (var k in new[] { key, key[..^1] + "z" }) // dois créditos com o mesmo começo não colidem
            await _db.ExecAsync($"UPDATE wallets SET balance = 100 WHERE user_id = '{b.Id}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) VALUES ('{b.Id}', 100, 100, 'admin_adjust', '{k}'); SELECT limiar_settle_chip_debt('{b.Id}', '{k}')");
        Assert.Equal((0L, 4_800L), (await BalanceAsync(b), await DebtAsync(b)));
        Assert.Equal(2, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{b.Id}' AND idempotency_key LIKE 'debt:h:%:999999999' AND length(idempotency_key) <= 100"));
        await fx.SuperuserAsync("UPDATE purchases SET debt = 0, refund_debited = 5000 WHERE id = 999999999");
    }

    // ------------------------------------------------------------------ travas

    [Fact]
    public async Task IAP_31_new_buyers_get_three_in_24_hours_counting_the_device_until_168_hours()
    {
        var b = await BuyerAsync();
        var monday10 = _now;
        await BuyAsync(b);
        _now = monday10.AddHours(1); await BuyAsync(b);
        _now = monday10.AddHours(2); var (third, _) = await BuyAsync(b);
        _now = monday10.AddHours(5);
        await RefundAsync(third); // reembolsada continua contando
        var r = await OpenAsync(b);
        Assert.Equal((OpenStatus.Limit, monday10.AddHours(24)), (r.Status, r.NextAvailableAt!.Value));
        var sibling = await BuyerAsync(device: b.Device);
        Assert.Equal(OpenStatus.Limit, (await OpenAsync(sibling)).Status);
        _now = monday10.AddHours(24);
        Assert.Equal(OpenStatus.Opened, (await OpenAsync(b)).Status);
        // Na segunda seguinte, às 10h, a trava da conta acaba, mesmo com 4 no dia.
        _now = monday10.AddDays(7).AddMinutes(-1);
        for (var i = 0; i < 3; i++) await BuyAsync(b);
        Assert.Equal(OpenStatus.Limit, (await OpenAsync(b)).Status);
        _now = monday10.AddDays(7);
        await BuyAsync(b);
    }

    [Fact]
    public async Task IAP_31_open_intents_count_for_30_minutes_are_reused_and_do_not_pass_together()
    {
        var a = await BuyerAsync();
        var same = await IntentAsync(a);
        _now += TimeSpan.FromMinutes(14);
        Assert.Equal(same, await IntentAsync(a)); // cancelou e tentou de novo
        _now += TimeSpan.FromMinutes(2);
        Assert.NotEqual(same, await IntentAsync(a));

        var device = Guid.NewGuid().ToByteArray();
        var buyers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => BuyerAsync(device: device)));
        var opened = await Task.WhenAll(buyers.Select(x => OpenAsync(x)));
        Assert.Equal(3, opened.Count(o => o.Status == OpenStatus.Opened));
        Assert.All(opened.Where(o => o.Status == OpenStatus.Limit), o => Assert.Equal(_now.AddMinutes(30), o.NextAvailableAt));
        _now += TimeSpan.FromMinutes(31);
        Assert.Equal(OpenStatus.Opened, (await OpenAsync(buyers[0])).Status);
    }

    [Fact]
    public async Task IAP_22_the_third_refund_with_debt_suspends_account_and_device_until_the_review()
    {
        var b = await BuyerAsync();
        async Task RefundedAsync(DateTimeOffset when, bool spent)
        {
            _now = when;
            var (sale, _) = await BuyAsync(b);
            if (spent) await _db.SetBalanceAsync(b.Id, 0);
            await RefundAsync(sale);
            if (spent) await _db.ExecAsync($"UPDATE wallets SET balance = 5000 WHERE user_id = '{b.Id}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) VALUES ('{b.Id}', 5000, 5000, 'admin_adjust', 'q:{Guid.NewGuid():N}'); SELECT limiar_settle_chip_debt('{b.Id}', 'q:{Guid.NewGuid():N}')");
        }
        await RefundedAsync(new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero), true);
        await RefundedAsync(new(2027, 1, 20, 12, 0, 0, TimeSpan.Zero), false); // pacote inteiro na hora: não conta
        await RefundedAsync(new(2027, 2, 10, 12, 0, 0, TimeSpan.Zero), true);
        Assert.Equal(OpenStatus.Opened, (await OpenAsync(b)).Status);
        await RefundedAsync(new(2027, 3, 5, 12, 0, 0, TimeSpan.Zero), true);
        Assert.Equal(OpenStatus.Suspended, (await OpenAsync(b)).Status);
        Assert.Equal(1, await FlagsAsync(b, "refund_abuse"));
        Assert.Equal(OpenStatus.Suspended, (await OpenAsync(await BuyerAsync(device: b.Device))).Status);
        _now += TimeSpan.FromDays(400); // o tempo não libera; só a revisão
        Assert.Equal(OpenStatus.Suspended, (await OpenAsync(b)).Status);
        Assert.Equal(3, await Store.ClearStrikesAsync(b.User, Po, false, _now)); // ensaio
        Assert.Equal(OpenStatus.Suspended, (await OpenAsync(b)).Status);
        Assert.Equal(3, await Store.ClearStrikesAsync(b.User, Po, true, _now));
        Assert.Equal(OpenStatus.Opened, (await OpenAsync(b)).Status);
        Assert.Equal(1, await FlagsAsync(b, "flag_review"));
    }

    [Fact]
    public async Task IAP_28_the_large_debt_alert_fires_once_when_it_crosses_the_line()
    {
        var b = await BuyerAsync();
        var small = await BuyAsync(b);
        var big = new[] { await BuyAsync(b, sku: "chips_35k"), await BuyAsync(b, sku: "chips_80k") };
        await _db.SetBalanceAsync(b.Id, 0);
        await RefundAsync(small.Sale);
        Assert.Equal(0, await DueAsync(small.Id, PurchaseAlerts.LargeDebt));
        foreach (var x in big) await RefundAsync(x.Sale);
        Assert.Equal((int)PurchaseAlerts.LargeDebt, await DueAsync(big[0].Id, PurchaseAlerts.LargeDebt));
        Assert.Equal(0, await DueAsync(big[1].Id, PurchaseAlerts.LargeDebt));
    }

    [Fact]
    public async Task IAP_46_paying_around_a_closed_gate_credits_and_accuses()
    {
        // Apple: a mesma abertura paga duas vezes, com a trava do comprador novo já fechada.
        var a = await BuyerAsync();
        var intent = await IntentAsync(a, "apple");
        await BuyAsync(a); await BuyAsync(a);
        Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(Sale(intent, "apple"))).Outcome);
        Assert.Equal(0, await FlagsAsync(a, "purchase_guard_bypass"));
        var again = await ApplyAsync(Sale(intent, "apple"));
        Assert.Equal(ChipPurchaseOutcome.Credited, again.Outcome);
        Assert.Equal(1, await FlagsAsync(a, "purchase_guard_bypass"));
        Assert.Equal((int)PurchaseAlerts.GuardBypass, await DueAsync(again.Id!.Value, PurchaseAlerts.GuardBypass));

        // Google: abriu antes da dívida e pagou muito depois. A pendência vista a tempo não acusa.
        foreach (var pendingSeen in new[] { false, true })
        {
            var g = await BuyerAsync();
            var early = Sale(await IntentAsync(g));
            if (pendingSeen) await ApplyAsync(early with { Money = StoreMoney.Pending, TransactionId = null });
            _now += TimeSpan.FromMinutes(20);
            var (sale, _) = await BuyAsync(g, sku: "chips_15k");
            await _db.SetBalanceAsync(g.Id, 0);
            await RefundAsync(sale);
            _now += TimeSpan.FromMinutes(20);
            Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(early with { PaidAt = _now, CheckedAt = _now })).Outcome);
            Assert.Equal(pendingSeen ? 0 : 1, await FlagsAsync(g, "purchase_guard_bypass"));
        }

        // Pagar tarde com as travas abertas não acusa ninguém.
        var honest = await BuyerAsync();
        var slow = Sale(await IntentAsync(honest));
        _now += TimeSpan.FromHours(2);
        await ApplyAsync(slow with { PaidAt = _now, CheckedAt = _now });
        Assert.Equal(0, await FlagsAsync(honest, "purchase_guard_bypass"));
    }

    [Fact]
    public async Task IAP_48_google_credits_one_payment_per_intent_and_never_refuses_the_good_one()
    {
        var b = await BuyerAsync();
        var intent = await IntentAsync(b);
        var sales = Enumerable.Range(0, 3).Select(_ => Sale(intent)).ToArray();
        var r = await Task.WhenAll(sales.Select(ApplyAsync));
        var winner = Assert.Single(r, x => x.Outcome == ChipPurchaseOutcome.Credited);
        Assert.All(r.Where(x => x != winner), x => Assert.Equal((ChipPurchaseOutcome.Rejected, "intent_used", false), (x.Outcome, x.Reason, x.NeedsConsume)));
        foreach (var x in r.Where(x => x != winner)) Assert.Equal((int)PurchaseAlerts.NotCredited, await DueAsync(x.Id!.Value, PurchaseAlerts.NotCredited));
        await AuditAsync(b, 5_000, 0);
        Assert.Equal(ChipPurchaseOutcome.AlreadyCredited, (await ApplyAsync(sales[Array.IndexOf(r, winner)])).Outcome); // o mesmo pagamento repetido

        // Reembolsada a 1ª, a abertura continua gasta.
        await RefundAsync(sales[Array.IndexOf(r, winner)]);
        Assert.Equal("intent_used", (await ApplyAsync(Sale(intent))).Reason);

        // Uma 1ª transação que nunca creditou não atrapalha.
        foreach (var first in new Func<StorePurchase, StorePurchase>[]
        {
            s => s with { Money = StoreMoney.Pending, TransactionId = null }, s => s with { Money = StoreMoney.Refunded }, s => s with { Quantity = 2 },
        })
        {
            var c = await BuyerAsync();
            var i = await IntentAsync(c);
            var one = Sale(i);
            await ApplyAsync(first(one));
            Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(Sale(i))).Outcome);
            await AuditAsync(c, 5_000, 0);
            var late = await ApplyAsync(one); // a pendente paga depois da 2ª é a recusada; as outras seguem como estavam
            Assert.NotEqual(ChipPurchaseOutcome.Credited, late.Outcome);
            await AuditAsync(c, 5_000, 0);
        }
        var canceled = await BuyerAsync();
        var ci = await IntentAsync(canceled);
        var p = Sale(ci) with { Money = StoreMoney.Pending, TransactionId = null };
        await ApplyAsync(p);
        await ApplyAsync(p with { Money = StoreMoney.Canceled });
        Assert.Equal(ChipPurchaseOutcome.Credited, (await ApplyAsync(Sale(ci))).Outcome);
    }

    // ------------------------------------------------------------------ comandos do PO

    [Fact]
    public async Task IAP_29_unspent_chips_after_seven_days_the_seven_cases()
    {
        async Task<RefundResult> AskAsync(long id)
        {
            _now += TimeSpan.FromDays(10);
            return await Store.StartRefundAsync(id, _now, Po, true, _now, Limits);
        }
        async Task ShopAsync(Buyer x, long price) => await _db.ExecAsync($"UPDATE wallets SET balance = balance - {price} WHERE user_id = '{x.Id}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) SELECT user_id, -{price}, balance, 'shop_purchase', 'shop:{Guid.NewGuid():N}' FROM wallets WHERE user_id = '{x.Id}'");
        async Task TableAsync(Buyer x, long amount, long back, string table)
        {
            Assert.Equal(LedgerStatus.Ok, (await _db.Ledger.BuyInAsync(table, 0, RoomTier.Mid, LedgerOwner.User(x.User), amount, $"buyin:{table}:0:{x.Id}")).Status);
            await _db.ExecAsync($"UPDATE table_escrow SET stack = {back} WHERE table_id = '{table}'");
            Assert.Equal(LedgerStatus.Ok, (await _db.Ledger.CashOutAsync(table, 0, back, $"cashout:{table}:0:{x.Id}")).Status);
        }

        var nothing = await BuyerAsync();
        Assert.Equal((RefundStatus.Ok, 0L), ((await AskAsync((await BuyAsync(nothing)).Id)).Status, await BalanceAsync(nothing)));

        var item = await BuyerAsync(3_000);
        var bought = await BuyAsync(item);
        await ShopAsync(item, 2_500);
        var r = await AskAsync(bought.Id);
        Assert.Equal((RefundStatus.Ok, 5_500L, 500L), (r.Status, r.Lowest, await BalanceAsync(item)));

        var spent = await BuyerAsync(2_000);
        bought = await BuyAsync(spent);
        await ShopAsync(spent, 2_500);
        r = await AskAsync(bought.Id);
        Assert.Equal((RefundStatus.Spent, 4_500L), (r.Status, r.Lowest));

        var even = await BuyerAsync();
        bought = await BuyAsync(even);
        await TableAsync(even, 1_000, 1_000, "I29a");
        Assert.Equal(RefundStatus.Ok, (await AskAsync(bought.Id)).Status);

        var lost = await BuyerAsync();
        bought = await BuyAsync(lost);
        await TableAsync(lost, 1_000, 800, "I29b");
        await LoginAsync(lost, new DateOnly(2026, 12, 7)); await LoginAsync(lost, new DateOnly(2026, 12, 8));
        r = await AskAsync(bought.Id);
        Assert.Equal((RefundStatus.Spent, 4_800L, 5_250L), (r.Status, r.Lowest, await BalanceAsync(lost)));

        var bust = await BuyerAsync(); // saiu da mesa sem nada: não há lançamento, só a operação
        bought = await BuyAsync(bust);
        await TableAsync(bust, 1_000, 0, "I29c");
        await LoginAsync(bust, new DateOnly(2026, 12, 7));
        await _db.SetBalanceAsync(bust.Id, 9_000);
        r = await AskAsync(bought.Id);
        Assert.Equal((RefundStatus.Spent, 4_000L), (r.Status, r.Lowest));

        var seated = await BuyerAsync();
        bought = await BuyAsync(seated);
        await _db.Ledger.BuyInAsync("I29d", 0, RoomTier.Mid, LedgerOwner.User(seated.User), 1_000, "buyin:I29d:" + seated.Id);
        Assert.Equal(RefundStatus.Seated, (await AskAsync(bought.Id)).Status);
        await _db.Ledger.CashOutAsync("I29d", 0, 1_000, "cashout:I29d:" + seated.Id);

        var two = await BuyerAsync();
        var first = await BuyAsync(two);
        var second = await BuyAsync(two);
        await _db.SetBalanceAsync(two.Id, 7_000);
        Assert.Equal((RefundStatus.Ok, 2_000L), ((await AskAsync(first.Id)).Status, await BalanceAsync(two)));
        Assert.Equal(RefundStatus.Spent, (await Store.StartRefundAsync(second.Id, _now, Po, true, _now, Limits)).Status);
    }

    /// <summary>SEC-R246-04: vale a ordem do ledger, não a hora em que cada transação começou, e a saída zerada fica na sessão dela.</summary>
    [Fact]
    public async Task IAP_29_the_order_is_the_one_of_the_ledger_and_an_empty_exit_belongs_to_its_own_session()
    {
        async Task SitAsync(Buyer x, string table, int n) =>
            Assert.Equal(LedgerStatus.Ok, (await _db.Ledger.BuyInAsync(table, 0, RoomTier.Mid, LedgerOwner.User(x.User), 1_000, $"buyin:{table}:{n}:{x.Id}")).Status);
        async Task LeaveAsync(Buyer x, string table, long back, int n)
        {
            await _db.ExecAsync($"UPDATE table_escrow SET stack = {back} WHERE table_id = '{table}'");
            Assert.Equal(LedgerStatus.Ok, (await _db.Ledger.CashOutAsync(table, 0, back, $"cashout:{table}:{n}:{x.Id}")).Status);
        }
        async Task<(RefundStatus, long)> AskAsync(long id)
        {
            var r = await Store.StartRefundAsync(id, _now.AddDays(10), Po, true, _now.AddDays(10), Limits);
            return (r.Status, r.Lowest);
        }

        // O cash-out começa antes e espera uma trava; o login começa depois e grava primeiro.
        var waited = await BuyerAsync();
        var bought = await BuyAsync(waited);
        await SitAsync(waited, "I29w", 1);
        await using (var other = await _db.DataSource.OpenConnectionAsync())
        await using (var tx = await other.BeginTransactionAsync())
        {
            await using (var hold = new NpgsqlCommand("SELECT 1 FROM table_escrow WHERE table_id = 'I29w' FOR UPDATE", other, tx)) await hold.ExecuteScalarAsync();
            var leaving = _db.Ledger.CashOutAsync("I29w", 0, 1_000, "cashout:I29w:1");
            for (var i = 0; i < 200 && await _db.ScalarAsync($"SELECT count(*) FROM pg_stat_activity WHERE {(int)other.ProcessID} = ANY(pg_blocking_pids(pid))") == 0; i++) await Task.Delay(20);
            Assert.Equal(4_200, await LoginAsync(waited, new DateOnly(2026, 12, 7)));
            await tx.CommitAsync();
            Assert.Equal(LedgerStatus.Ok, (await leaving).Status);
        }
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger a JOIN chip_ledger b ON b.user_id = a.user_id AND b.id > a.id AND b.created_at < a.created_at WHERE a.user_id = '{waited.Id}'"));
        Assert.Equal((RefundStatus.Ok, 5_000L), await AskAsync(bought.Id));

        // Login em mesa, saída sem nada e volta à mesma mesa: o menor valor é o da saída, 4.800 + 200.
        var again = await BuyerAsync(800);
        bought = await BuyAsync(again);
        await SitAsync(again, "I29x", 1);
        await LoginAsync(again, new DateOnly(2026, 12, 7));
        await LeaveAsync(again, "I29x", 0, 1);
        await SitAsync(again, "I29x", 2);
        await LeaveAsync(again, "I29x", 1_000, 2);
        Assert.Equal((RefundStatus.Ok, 5_000L), await AskAsync(bought.Id));

        // Saiu sem nada antes de comprar: não conta contra a compra. E, zerado depois dela, o ganho seguinte não apaga a perda.
        var before = await BuyerAsync(1_000);
        await SitAsync(before, "I29y", 1);
        await LeaveAsync(before, "I29y", 0, 1);
        bought = await BuyAsync(before);
        await SitAsync(before, "I29y", 2);
        await LeaveAsync(before, "I29y", 0, 2);
        await _db.SetBalanceAsync(before.Id, 9_000);
        Assert.Equal((RefundStatus.Spent, 4_000L), await AskAsync(bought.Id));
    }

    [Fact]
    public async Task IAP_30_the_seven_days_end_at_midnight_in_brasilia_and_ignore_spent_chips_and_the_table()
    {
        _now = new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.FromHours(-3)).ToUniversalTime();
        var b = await BuyerAsync();
        var (_, id) = await BuyAsync(b);
        await _db.SetBalanceAsync(b.Id, 1_200);
        var lastSecond = new DateTimeOffset(2027, 3, 8, 23, 59, 59, TimeSpan.FromHours(-3)).ToUniversalTime();
        _now = new DateTimeOffset(2027, 3, 10, 9, 0, 0, TimeSpan.FromHours(-3)).ToUniversalTime(); // lido depois; vale a data do pedido
        Assert.Equal(RefundStatus.Spent, (await Store.StartRefundAsync(id, lastSecond.AddSeconds(1), Po, true, _now, Limits)).Status);
        await _db.Ledger.BuyInAsync("I30", 0, RoomTier.Rookie, LedgerOwner.User(b.User), 200, "buyin:I30:" + b.Id);
        var rehearsal = await Store.StartRefundAsync(id, lastSecond, Po, false, _now, Limits);
        Assert.Equal((RefundStatus.Ok, true, 4_000L), (rehearsal.Status, rehearsal.WithinNoQuestions, rehearsal.Purchase!.Debt));
        await AuditAsync(b, 1_000, 0); // ensaio não grava
        await Store.StartRefundAsync(id, lastSecond, Po, true, _now, Limits);
        await AuditAsync(b, 0, 4_000);
        await _db.Ledger.CashOutAsync("I30", 0, 200, "cashout:I30:" + b.Id);
        await AuditAsync(b, 0, 3_800);
    }

    [Fact]
    public async Task IAP_32_our_refund_debits_first_ignores_the_store_and_can_be_undone()
    {
        var b = await BuyerAsync();
        var (sale, id) = await BuyAsync(b, "apple");
        await Store.StartRefundAsync(id, _now, Po, true, _now, Limits);
        await AuditAsync(b, 0, 0);
        await ApplyAsync(sale);                      // "paga": não devolve
        await AuditAsync(b, 0, 0);
        _now += TimeSpan.FromHours(47); await Store.MarkOverdueAsync(_now);
        Assert.Equal(0, await DueAsync(id, PurchaseAlerts.RefundStuck));
        _now += TimeSpan.FromHours(1); await Store.MarkOverdueAsync(_now); await Store.MarkOverdueAsync(_now);
        Assert.Equal((int)PurchaseAlerts.RefundStuck, await DueAsync(id, PurchaseAlerts.RefundStuck));
        await RefundAsync(sale);                     // a loja confirma: sem 2º débito
        await AuditAsync(b, 0, 0);
        Assert.Equal(RefundStatus.StoreRefunded, (await Store.UndoRefundAsync(id, Po, true, _now)).Status);

        var pix = await BuyerAsync();
        (sale, id) = await BuyAsync(pix, "apple");
        await Store.StartRefundAsync(id, _now, Po, true, _now, Limits);
        Assert.Equal(RefundStatus.Ok, (await Store.ConcludeExternalAsync(id, Po, true, _now)).Status);
        await ApplyAsync(sale);
        await AuditAsync(pix, 0, 0);
        await RefundAsync(sale); await RefundAsync(sale); // a loja também devolveu: avisa uma vez, não debita
        await AuditAsync(pix, 0, 0);
        Assert.Equal((int)PurchaseAlerts.RefundedTwice, await DueAsync(id, PurchaseAlerts.RefundedTwice));

        var undo = await BuyerAsync();
        (_, id) = await BuyAsync(undo, "apple");
        await _db.SetBalanceAsync(undo.Id, 2_000);
        await Store.StartRefundAsync(id, _now, Po, true, _now, Limits);
        await AuditAsync(undo, 0, 3_000);
        await Store.ConcludeExternalAsync(id, Po, true, _now);
        Assert.Equal(RefundStatus.Ok, (await Store.UndoRefundAsync(id, Po, true, _now)).Status);
        await AuditAsync(undo, 2_000, 0);
        Assert.Equal(3, await FlagsAsync(undo, "purchase_admin"));
    }

    // ------------------------------------------------------------------ compra em dúvida (P-659, D-218)

    /// <summary>Uma recusa em dúvida: sem abertura conhecida ou, com <paramref name="owner"/>, oferta paga na conta dele.</summary>
    private async Task<(StorePurchase Sale, long Id)> DoubtAsync(Buyer? owner = null)
    {
        var sale = Sale(owner is null ? null : await IntentAsync(owner, "apple"), "apple") with { PriceMicros = 4_900_000, Currency = "BRL", Free = owner is not null };
        var r = await ApplyAsync(sale);
        Assert.Equal((ChipPurchaseOutcome.Rejected, owner is null ? "no_account" : "not_paid"), (r.Outcome, r.Reason));
        return (sale, r.Id!.Value);
    }

    private async Task<RefundStatus> CreditAsync(long id, Guid account, bool confirm = true) => (await Store.CreditDoubtfulAsync(id, account, Po, confirm, _now, Limits)).Status;
    private async Task<RefundStatus> ReleaseAsync(long id) => (await Store.ReleaseDoubtfulAsync(id, Po, true, _now)).Status;

    [Theory, InlineData(true), InlineData(false)]
    public async Task IAP_50_a_doubtful_purchase_is_credited_once_and_then_is_like_any_other(bool unknown)
    {
        var (b, other) = (await BuyerAsync(), await BuyerAsync(100));
        var (debt, _) = await BuyAsync(b, "apple");
        await _db.SetBalanceAsync(b.Id, 3_000);
        await RefundAsync(debt);
        await AuditAsync(b, 0, 2_000);
        // Com dívida não se abre compra: a oferta paga foi aberta antes, por isso a linha dela nasce à mão, como o ApplyAsync a deixaria.
        var (sale, id) = await DoubtAsync();
        if (!unknown) await fx.SuperuserAsync($"ALTER TABLE purchases DISABLE TRIGGER purchases_guard; UPDATE purchases SET user_id = '{b.Id}', reject_reason = 'not_paid' WHERE id = {id}; ALTER TABLE purchases ENABLE TRIGGER purchases_guard");

        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User, confirm: false)); // ensaio
        await AuditAsync(b, 0, 2_000);
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE id = {id} AND state = 'rejected'"));
        Assert.Equal(0, await FlagsAsync(b, "purchase_admin"));

        if (!unknown) Assert.Equal(RefundStatus.OtherAccount, await CreditAsync(id, other.User));
        var r = await Store.CreditDoubtfulAsync(id, b.User, Po, true, _now, Limits);
        Assert.Equal((RefundStatus.Ok, 2_000, 3_000), (r.Status, r.DebtPaid, r.Balance));
        await AuditAsync(b, 3_000, 0);
        Assert.Equal(5_000, await _db.ScalarAsync($"SELECT delta FROM chip_ledger WHERE idempotency_key = 'iap:{id}' AND reason = 'chip_purchase' AND user_id = '{b.Id}'"));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE user_id = '{b.Id}' AND kind = 'purchase_admin' AND created_at = '{_now:O}' AND details->>'comando' = 'creditar' AND details->>'compra' = '{id}' AND details->>'operador' = 'po-teste' AND details->>'motivo' = '{Po.Reason}' AND details->'extra'->>'recusa' = '{(unknown ? "no_account" : "not_paid")}'"));

        foreach (var account in new[] { b.User, other.User }) Assert.Equal(RefundStatus.WrongState, await CreditAsync(id, account));
        Assert.Equal(RefundStatus.WrongState, await ReleaseAsync(id));
        Assert.Equal(ChipPurchaseOutcome.AlreadyCredited, (await ApplyAsync(sale)).Outcome); // o app ou a varredura
        await AuditAsync(b, 3_000, 0);
        await AuditAsync(other, 100, 0);

        for (var i = 0; i < 2; i++) await RefundAsync(sale); // a regra normal: retira o que há, o resto vira dívida
        await AuditAsync(b, 0, 2_000);
        await ApplyAsync(sale with { CheckedAt = _now }); // e o desfeito devolve
        await AuditAsync(b, 3_000, 0);
    }

    [Fact]
    public async Task IAP_50_only_a_doubt_of_apple_with_the_money_here_goes_to_an_account_that_can_receive()
    {
        var b = await BuyerAsync();
        var (sale, id) = await DoubtAsync();
        Assert.Equal(RefundStatus.NotFound, await CreditAsync(long.MaxValue, b.User));
        Assert.Equal(RefundStatus.AccountClosed, await CreditAsync(id, Guid.NewGuid()));
        var leaving = await BuyerAsync();
        await _db.ExecAsync($"SELECT limiar_request_deletion('{leaving.Id}', 'app', NULL, NULL)");
        Assert.Equal(RefundStatus.AccountClosed, await CreditAsync(id, leaving.User));
        await _db.ExecAsync($"SELECT limiar_finalize_deletion('{leaving.Id}')");
        Assert.Equal(RefundStatus.AccountClosed, await CreditAsync(id, leaving.User));

        await RefundAsync(sale);
        Assert.Equal((RefundStatus.StoreRefunded, RefundStatus.AlreadyReleased), (await CreditAsync(id, b.User), await ReleaseAsync(id)));
        await ApplyAsync(sale with { CheckedAt = _now }); // a Apple desfez: o dinheiro está aqui de novo
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.Id}'");
        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User)); // suspensa recebe o que pagou
        await AuditAsync(b, 5_000, 0);

        // Compra de quem excluiu a conta: a marca do aparelho diz que ela existiu.
        var gone = await BuyerAsync();
        var (_, lost) = await DoubtAsync(gone);
        await _db.ExecAsync($"SELECT limiar_request_deletion('{gone.Id}', 'app', NULL, NULL)");
        await _db.ExecAsync($"SELECT limiar_finalize_deletion('{gone.Id}')");
        Assert.Equal(RefundStatus.OtherAccount, await CreditAsync(lost, b.User));

        var google = await ApplyAsync(Sale(null));
        var quantity = await ApplyAsync(Sale(null, "apple") with { Quantity = 2, PriceMicros = 9_800_000 });
        var free = await ApplyAsync(Sale(null, "apple") with { Free = true, PriceMicros = 0 });
        foreach (var (refused, expected) in new[] { (google, RefundStatus.GoogleReturnsIt), (quantity, RefundStatus.FinalRefusal), (free, RefundStatus.FinalRefusal) })
            Assert.Equal((expected, expected), (await CreditAsync(refused.Id!.Value, b.User), await ReleaseAsync(refused.Id!.Value)));
        await Store.SetSandboxAsync(_now.AddDays(1), Po, true, _now);
        var test = await ApplyAsync(Sale(null, "apple", test: true));
        await Store.SetSandboxAsync(null, Po, true, _now);
        Assert.Equal("no_account", test.Reason);
        Assert.Equal((RefundStatus.TestPurchase, RefundStatus.Ok), (await CreditAsync(test.Id!.Value, b.User), await ReleaseAsync(test.Id!.Value)));
        await AuditAsync(b, 5_000, 0);
    }

    [Fact]
    public async Task IAP_51_releasing_moves_no_chips_and_the_purchase_can_still_be_credited()
    {
        var b = await BuyerAsync();
        var asker = Guid.NewGuid(); // o relógio do teste é anterior à criação das contas; sem conta conhecida, vale a dúvida
        var (sale, id) = await DoubtAsync();
        var rows = await _db.ScalarAsync("SELECT count(*) FROM chip_ledger");
        Assert.False(await Store.IsRefusalFinalAsync(id, asker));
        Assert.Equal(RefundStatus.Ok, (await Store.ReleaseDoubtfulAsync(id, Po, false, _now)).Status); // ensaio
        Assert.False(await Store.IsRefusalFinalAsync(id, asker));
        Assert.Equal((RefundStatus.Ok, RefundStatus.AlreadyReleased), (await ReleaseAsync(id), await ReleaseAsync(id)));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE user_id IS NULL AND kind = 'purchase_admin' AND details->>'comando' = 'liberar' AND details->>'compra' = '{id}'"));
        await RefundAsync(sale);
        await ApplyAsync(sale with { CheckedAt = _now });
        Assert.True(await Store.IsRefusalFinalAsync(id, asker)); // desfeito: continua liberada
        Assert.Equal(rows, await _db.ScalarAsync("SELECT count(*) FROM chip_ledger"));
        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User));
        await AuditAsync(b, 5_000, 0);
    }

    [Fact]
    public async Task IAP_52_racing_the_command_with_everything_else_credits_at_most_once()
    {
        var credits = 0;
        for (var round = 0; round < 12; round++)
        {
            var (a, b) = (await BuyerAsync(1_000), await BuyerAsync(1_000));
            var (sale, id) = await DoubtAsync();
            _now += TimeSpan.FromMinutes(1);
            var (refund, leave) = (round % 3 == 1, round % 3 == 2);
            Func<Task>[] work =
            [
                () => CreditAsync(id, a.User), () => CreditAsync(id, a.User), () => CreditAsync(id, b.User), () => ReleaseAsync(id),
                () => ApplyAsync(sale), () => ApplyAsync(sale), () => ApplyAsync(sale),
                () => LoginAsync(a, new DateOnly(2026, 12, 7)),
                () => refund ? RefundAsync(sale) : Task.CompletedTask, () => refund ? RefundAsync(sale) : Task.CompletedTask,
                async () =>
                {
                    if (!leave) return;
                    await _db.ExecAsync($"SELECT limiar_request_deletion('{a.Id}', 'app', NULL, NULL)");
                    await _db.ExecAsync($"SELECT limiar_finalize_deletion('{a.Id}')");
                },
            ];
            await Task.WhenAll(work.OrderBy(_ => Random.Shared.Next()).Select(w => Task.Run(w)));
            if (refund) await RefundAsync(sale);
            var credited = await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = 'iap:{id}' AND reason = 'chip_purchase'");
            Assert.InRange(credited, refund ? 0 : 1, 1); // sem devolução, ou A ou B sempre recebe
            Assert.Equal(credited, await _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'purchase_admin' AND details->>'comando' = 'creditar' AND details->>'compra' = '{id}'"));
            credits += (int)credited;
            await AuditAsync(b, await BalanceAsync(b), await DebtAsync(b));
            if (leave) Assert.Equal(0, await _db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE user_id = '{a.Id}'"));
            else await AuditAsync(a, await BalanceAsync(a), await DebtAsync(a));
            if (refund) Assert.Equal(0, await _db.ScalarAsync($"SELECT COALESCE(sum(chips - refund_debited - debt), 0) FROM purchases WHERE id = {id} AND credited_at IS NOT NULL"));
        }
        Assert.InRange(credits, 8, 12);
        await AssertNoDeadlocksAsync();
    }

    /// <summary>O aviso de reembolso que passou entre a consulta e a gravação está na linha quando o comando a trava.</summary>
    [Fact]
    public async Task IAP_52_the_command_waits_for_the_notice_that_holds_the_transaction()
    {
        var b = await BuyerAsync();
        var (sale, id) = await DoubtAsync();
        await using var other = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await other.BeginTransactionAsync();
        async Task InOtherAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, other, tx);
            await cmd.ExecuteNonQueryAsync();
        }
        await InOtherAsync($"SELECT pg_advisory_xact_lock(hashtextextended('iaptx:apple:{sale.TransactionId}', 0))");
        var credit = CreditAsync(id, b.User);
        for (var i = 0; await _db.ScalarAsync($"SELECT count(*) FROM pg_stat_activity WHERE {(int)other.ProcessID} = ANY(pg_blocking_pids(pid))") == 0; i++)
        {
            Assert.True(i < 200, "o comando não esperou pela transação da loja");
            await Task.Delay(50);
        }
        await InOtherAsync($"UPDATE purchases SET store_refunded_at = now() WHERE id = {id}");
        await tx.CommitAsync();
        Assert.Equal(RefundStatus.StoreRefunded, await credit);
        await AuditAsync(b, 0, 0);
    }

    /// <summary>A api não dá uma compra a uma conta por fora da função, e a função só aceita a dúvida.</summary>
    [Fact]
    public async Task IAP_52_the_database_itself_only_assigns_a_doubtful_purchase()
    {
        var b = await BuyerAsync();
        var (_, id) = await DoubtAsync();
        var set = $"UPDATE purchases SET user_id = '{b.Id}'";
        async Task RefusedAsync(string sql) => Assert.Contains("não muda", (await Assert.ThrowsAnyAsync<Exception>(() => fx.SuperuserAsync(sql))).ToString());
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync($"{set}, state = 'credited' WHERE id = {id}"))).SqlState);
        await RefusedAsync($"{set} WHERE id = {id}"); // conta sem crédito
        var (_, credited) = await BuyAsync(await BuyerAsync(), "apple");
        var quantity = (await ApplyAsync(Sale(null, "apple") with { Quantity = 2, PriceMicros = 1 })).Id!.Value;
        var google = (await ApplyAsync(Sale(null))).Id!.Value;
        foreach (var bad in new[] { credited, quantity, google })
        {
            Assert.Equal(0, await _db.ScalarAsync($"SELECT limiar_credit_doubtful_purchase({bad}, '{b.Id}', now())::int"));
            await RefusedAsync($"{set}, state = 'credited', reject_reason = NULL, credited_at = COALESCE(credited_at, now()) WHERE id = {bad}");
        }
    }

    // ------------------------------------------------------------------ devolvida que voltou a valer (P-661, D-255)

    /// <summary>Reembolsada antes do crédito, sem conta conhecida: <c>voided</c>.</summary>
    private async Task<(StorePurchase Sale, long Id)> VoidedAsync(Func<StorePurchase, StorePurchase>? edit = null)
    {
        var sale = Sale(null, "apple") with { PriceMicros = 4_900_000, Currency = "BRL" };
        sale = edit?.Invoke(sale) ?? sale;
        var id = (await RefundAsync(sale)).Id!.Value;
        Assert.Equal(1, await RowsAsync(id, "state = 'voided' AND user_id IS NULL AND store_refunded_at IS NOT NULL"));
        return (sale, id);
    }

    private Task<long> RowsAsync(long id, string where) => _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE id = {id} AND {where}");

    [Fact]
    public async Task IAP_54_a_voided_purchase_without_account_that_is_paid_again_becomes_a_doubt_and_is_credited_once()
    {
        var (b, asker) = (await BuyerAsync(300), Guid.NewGuid());
        var (sale, id) = await VoidedAsync();
        Assert.Equal((RefundStatus.StoreRefunded, RefundStatus.StoreRefunded), (await CreditAsync(id, b.User), await ReleaseAsync(id)));

        for (var i = 0; i < 2; i++)
        {
            var r = await ApplyAsync(sale);
            Assert.Equal((ChipPurchaseOutcome.Rejected, "no_account"), (r.Outcome, r.Reason));
        }
        Assert.Equal(1, await RowsAsync(id, "state = 'rejected' AND store_refunded_at IS NULL AND refunded_at IS NULL AND credited_at IS NULL"));
        Assert.False(await Store.IsRefusalFinalAsync(id, asker));
        Assert.True((await InfoAsync(sale)).InDoubt);
        Assert.Equal((int)PurchaseAlerts.NotCredited, await DueAsync(id, PurchaseAlerts.NotCredited));
        await Store.MarkAlertsAsync(id, PurchaseAlerts.NotCredited);

        await RefundAsync(sale); // devolvida de novo: nada a creditar, e o app pode finalizar
        Assert.Equal(RefundStatus.StoreRefunded, await CreditAsync(id, b.User));
        Assert.True(await Store.IsRefusalFinalAsync(id, asker));
        await ApplyAsync(sale);
        Assert.Equal(0, await DueAsync(id, PurchaseAlerts.NotCredited)); // avisou uma vez

        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User, confirm: false)); // ensaio
        await AuditAsync(b, 300, 0);
        Assert.Equal(1, await RowsAsync(id, "state = 'rejected' AND user_id IS NULL"));
        Assert.Equal(0, await FlagsAsync(b, "purchase_admin"));
        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User));
        Assert.Equal(RefundStatus.WrongState, await CreditAsync(id, b.User));
        await AuditAsync(b, 5_300, 0);
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key = 'iap:{id}' AND delta = 5000 AND reason = 'chip_purchase'"));
        await RefundAsync(sale);
        await AuditAsync(b, 300, 0);
    }

    [Fact]
    public async Task IAP_54_every_other_voided_purchase_is_refused()
    {
        var b = await BuyerAsync();
        var (sale, id) = await VoidedAsync();
        // Parada desde antes desta versão, com o alerta já escrito: a próxima consulta a resolve, sem avisar de novo.
        await fx.SuperuserAsync($"UPDATE purchases SET alerts_due = 1, alerts_sent = 1 WHERE id = {id}");
        await ApplyAsync(sale);
        Assert.Equal(1, await RowsAsync(id, "state = 'rejected' AND alerts_due = alerts_sent"));
        Assert.Equal(RefundStatus.AccountClosed, await CreditAsync(id, Guid.NewGuid()));
        var leaving = await BuyerAsync();
        await LeaveAsync(leaving);
        Assert.Equal(RefundStatus.AccountClosed, await CreditAsync(id, leaving.User));
        await FinishAsync(leaving);
        Assert.Equal(RefundStatus.AccountClosed, await CreditAsync(id, leaving.User));

        // De teste: ninguém pagou, e o estado nem muda.
        var (test, testId) = await VoidedAsync(s => s with { IsTest = true });
        await ApplyAsync(test);
        Assert.Equal(1, await RowsAsync(testId, "state = 'voided' AND alerts_due = 0"));
        Assert.Equal(RefundStatus.TestPurchase, await CreditAsync(testId, b.User));

        // Recusa definitiva.
        foreach (var edit in new Func<StorePurchase, StorePurchase>[] { s => s with { Quantity = 2 }, s => s with { Free = true, PriceMicros = 0 } })
        {
            var (bad, badId) = await VoidedAsync(edit);
            await ApplyAsync(bad);
            Assert.Equal(RefundStatus.FinalRefusal, await CreditAsync(badId, b.User));
        }

        // De conta que saiu: a marca do aparelho diz que ela existiu.
        var gone = await BuyerAsync();
        var lost = Sale(await IntentAsync(gone, "apple"), "apple") with { PriceMicros = 4_900_000 };
        var lostId = (await RefundAsync(lost)).Id!.Value;
        await LeaveAsync(gone);
        await FinishAsync(gone);
        await ApplyAsync(lost);
        Assert.Equal(RefundStatus.OtherAccount, await CreditAsync(lostId, b.User));

        // No Google a devolvida nunca volta a valer.
        var google = Sale(null);
        var googleId = (await RefundAsync(google)).Id!.Value;
        await ApplyAsync(google);
        Assert.Equal(1, await RowsAsync(googleId, "state = 'voided'"));
        Assert.Equal(RefundStatus.GoogleReturnsIt, await CreditAsync(googleId, b.User));
        await AuditAsync(b, 0, 0);
    }

    /// <summary>SEC-R300-02 e 03: o app encerra a anulada e não a reenvia; e quem já recebeu não vira alerta de não creditada.</summary>
    [Fact]
    public async Task IAP_54_the_presenter_of_a_voided_purchase_is_kept_and_a_late_4802_is_dropped()
    {
        var (b, other) = (await BuyerAsync(), await BuyerAsync());
        var (sale, id) = await VoidedAsync();
        var refunded = sale with { Money = StoreMoney.Refunded };
        Assert.Equal(ChipPurchaseOutcome.Refunded, (await PresentAsync(refunded, b.User)).Outcome);
        await PresentAsync(refunded, other.User);
        await ApplyAsync(sale);
        var info = await InfoAsync(sale);
        Assert.Equal((true, b.User, true), (info.InDoubt, info.PresentedBy, info.PresentedByOthers));

        Assert.Equal((int)PurchaseAlerts.NotCredited, await DueAsync(id, PurchaseAlerts.NotCredited));
        await CreditAsync(id, b.User, confirm: false); // ensaio não cala o alerta
        Assert.Equal((int)PurchaseAlerts.NotCredited, await DueAsync(id, PurchaseAlerts.NotCredited));
        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User));
        Assert.Equal(0, await DueAsync(id, PurchaseAlerts.NotCredited));

        // Fora: a de teste, a de conta conhecida e a de conta que saiu.
        var (test, testId) = await VoidedAsync(s => s with { IsTest = true });
        var owner = await BuyerAsync();
        var known = Sale(await IntentAsync(owner, "apple"), "apple", money: StoreMoney.Refunded);
        var knownId = (await ApplyAsync(known)).Id!.Value;
        await PresentAsync(test with { Money = StoreMoney.Refunded }, b.User);
        await PresentAsync(known, b.User);
        await LeaveAsync(owner);
        await FinishAsync(owner);
        await PresentAsync(known, b.User);
        foreach (var n in new[] { testId, knownId }) Assert.Equal(1, await RowsAsync(n, "state = 'voided' AND presented_at IS NULL AND presented_by IS NULL"));
    }

    [Fact]
    public async Task IAP_54_racing_a_reversed_purchase_credits_at_most_once()
    {
        for (var round = 0; round < 8; round++)
        {
            var (a, b) = (await BuyerAsync(1_000), await BuyerAsync(1_000));
            var (sale, id) = await VoidedAsync();
            _now += TimeSpan.FromMinutes(1);
            var refund = round % 2 == 1;
            Func<Task>[] work =
            [
                () => ApplyAsync(sale with { CheckedAt = _now }), () => ApplyAsync(sale with { CheckedAt = _now }), () => ApplyAsync(sale with { CheckedAt = _now }),
                () => CreditAsync(id, a.User), () => CreditAsync(id, a.User), () => CreditAsync(id, b.User), () => ReleaseAsync(id),
                () => LoginAsync(a, new DateOnly(2026, 12, 7)), () => refund ? RefundAsync(sale) : Task.CompletedTask,
            ];
            await Task.WhenAll(work.OrderBy(_ => Random.Shared.Next()).Select(w => Task.Run(w)));
            if (!refund) await CreditAsync(id, b.User); // se nenhum achou a dúvida pronta
            var credited = await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = 'iap:{id}' AND reason = 'chip_purchase'");
            Assert.InRange(credited, refund ? 0 : 1, 1);
            foreach (var x in new[] { a, b }) await AuditAsync(x, await BalanceAsync(x), await DebtAsync(x));
        }
        await AssertNoDeadlocksAsync();
    }

    // ------------------------------------------------------------------ crédito na conta errada (P-662, D-255)

    private async Task<RefundStatus> SwapAsync(long id, Buyer from, Buyer to, bool confirm = true) =>
        (await Store.SwapManualCreditAsync(id, from.User, to.User, Po, confirm, _now, Limits)).Status;

    /// <summary>Uma compra em dúvida que o PO creditou em <paramref name="wrong"/>, que ficou com <paramref name="left"/> na carteira.</summary>
    private async Task<(StorePurchase Sale, long Id)> ManualAsync(Buyer wrong, long? left = null)
    {
        var (sale, id) = await DoubtAsync();
        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, wrong.User));
        if (left is { } l) await _db.SetBalanceAsync(wrong.Id, l);
        return (sale, id);
    }

    private Task<long> EntryAsync(string key, Buyer b, string reason) =>
        _db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE idempotency_key = '{key}' AND user_id = '{b.Id}' AND reason = '{reason}'");

    [Fact]
    public async Task IAP_55_the_example_of_the_spec_line_by_line()
    {
        var (a, b) = (await BuyerAsync(), await BuyerAsync(300));
        var (_, id) = await ManualAsync(a, 1_200);
        var rows = await _db.ScalarAsync("SELECT count(*) FROM chip_ledger");

        var rehearsal = await Store.SwapManualCreditAsync(id, a.User, b.User, Po, false, _now, Limits);
        Assert.Equal((RefundStatus.Ok, new AccountSwap(a.User, 1_200, 3_800, false), 5_300L), (rehearsal.Status, rehearsal.Swap, rehearsal.Balance));
        Assert.Equal(b.User, rehearsal.Purchase!.UserId);
        await AuditAsync(a, 1_200, 0); // ensaio não grava
        await AuditAsync(b, 300, 0);
        Assert.Equal((rows, 0L, 1L), (await _db.ScalarAsync("SELECT count(*) FROM chip_ledger"), await FlagsAsync(b, "purchase_admin"), await RowsAsync(id, $"user_id = '{a.Id}' AND swap_count = 0")));

        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, a, b));
        await AuditAsync(a, 0, 3_800);
        await AuditAsync(b, 5_300, 0);
        Assert.Equal((-1_200L, 5_000L), (await EntryAsync($"iapswap:{id}:1:out", a, "purchase_refund"), await EntryAsync($"iapswap:{id}:1:in", b, "chip_purchase")));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE user_id = '{b.Id}' AND kind = 'purchase_admin' AND details->>'comando' = 'creditar' AND details->>'compra' = '{id}' AND details->>'operador' = 'po-teste' AND details->>'motivo' = '{Po.Reason}' AND details->'extra'->>'trocada_de' = '{a.Id}' AND details->'extra'->>'retiradas' = '1200' AND details->'extra'->>'divida' = '3800'"));
        Assert.Equal(1, await RowsAsync(id, "NOT refund_strike AND refund_count = 0 AND debt = 0 AND alerts_due & 4 = 0"));

        Assert.Equal(OpenStatus.Debt, (await OpenAsync(a)).Status); // como em toda dívida
        Assert.Equal(OpenStatus.Opened, (await OpenAsync(b)).Status);
        Assert.Equal(0, await LoginAsync(a, new DateOnly(2026, 12, 7))); // 200 do dia 1
        await AuditAsync(a, 0, 3_600);
        Assert.Equal(RefundStatus.OtherAccount, await SwapAsync(id, a, b)); // repetido
        Assert.Equal(RefundStatus.OtherAccount, await SwapAsync(id, a, await BuyerAsync()));
        await AuditAsync(a, 0, 3_600);
        await AuditAsync(b, 5_300, 0);
    }

    [Fact]
    public async Task IAP_55_the_wrong_account_pays_what_it_has_and_the_table_is_not_touched()
    {
        // Tem tudo, com outra dívida zerada: sai o pacote inteiro. B, com dívida e suspensa, recebe e abate.
        var (rich, b) = (await BuyerAsync(700), await BuyerAsync());
        var (_, id) = await ManualAsync(rich);
        var (old, _) = await BuyAsync(b, "apple");
        await _db.SetBalanceAsync(b.Id, 3_000);
        await RefundAsync(old);
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id IN ('{b.Id}', '{rich.Id}')");
        var r = await Store.SwapManualCreditAsync(id, rich.User, b.User, Po, true, _now, Limits);
        Assert.Equal((RefundStatus.Ok, 2_000L, 2_000L, 3_000L, true), (r.Status, r.DebtBefore, r.DebtPaid, r.Balance, r.AccountBanned));
        await AuditAsync(rich, 700, 0);
        await AuditAsync(b, 3_000, 0);

        // Gastou tudo e está em mesa; a certa também. Saldo 0 não gera lançamento, e a saída paga.
        var (broke, seated) = (await BuyerAsync(), await BuyerAsync(1_000));
        (_, id) = await ManualAsync(broke);
        var table = "S" + broke.Id[..8];
        await _db.Ledger.BuyInAsync(table, 0, RoomTier.Mid, LedgerOwner.User(broke.User), 1_000, "buyin:s0:" + broke.Id);
        await _db.Ledger.BuyInAsync(table, 1, RoomTier.Mid, LedgerOwner.User(seated.User), 1_000, "buyin:s1:" + broke.Id);
        await _db.SetBalanceAsync(broke.Id, 0);
        r = await Store.SwapManualCreditAsync(id, broke.User, seated.User, Po, true, _now, Limits);
        Assert.Equal((RefundStatus.Ok, new AccountSwap(broke.User, 0, 5_000, true)), (r.Status, r.Swap));
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key = 'iapswap:{id}:1:out'"));
        Assert.Equal(2, await _db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{table}' AND stack = 1000"));
        await AuditAsync(broke, 0, 5_000);
        await AuditAsync(seated, 5_000, 0);
        await _db.Ledger.CashOutAsync(table, 0, 1_000, "cashout:s0:" + broke.Id);
        await AuditAsync(broke, 0, 4_000);
        var ads = new PgAdsStore(_db.DataSource);
        var limits = new AdLimits(3, 300, TimeSpan.Zero, TimeSpan.FromMinutes(30));
        var session = await ads.CreateSessionAsync(broke.User, _now, limits);
        await ads.CreditAsync(new AdCreditClaim("i55-" + broke.Id, broke.User, session.Nonce), _now, limits);
        await AuditAsync(broke, 0, 3_700);
        await _db.Ledger.CashOutAsync(table, 1, 1_000, "cashout:s1:" + broke.Id);

        // Duas dívidas na mesma conta, de reembolso e de troca, saem da mais antiga para a mais nova.
        var both = await BuyerAsync();
        var (refunded, refundedId) = await BuyAsync(both, "apple");
        (_, id) = await ManualAsync(both, 0);
        await RefundAsync(refunded);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, both, seated));
        await AuditAsync(both, 0, 10_000);
        await _db.ExecAsync($"UPDATE wallets SET balance = 6000 WHERE user_id = '{both.Id}'; INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key) VALUES ('{both.Id}', 6000, 6000, 'admin_adjust', 'i55:{both.Id}'); SELECT limiar_settle_chip_debt('{both.Id}', 'i55:{both.Id}')");
        await AuditAsync(both, 0, 4_000);
        Assert.Equal((1L, 1L), (await RowsAsync(refundedId, "debt = 0"), await RowsAsync(id, "swap_debt = 4000")));
    }

    [Fact]
    public async Task IAP_55_only_a_credited_purchase_whose_account_the_operator_chose_can_change_hands()
    {
        var (a, b) = (await BuyerAsync(), await BuyerAsync());
        Assert.Equal(RefundStatus.NotFound, await SwapAsync(long.MaxValue, a, b));

        // Ficha de quem comprou no app não muda de conta, nas duas lojas, nem a oferta paga que o comando creditou na conta da abertura.
        foreach (var store in new[] { "google", "apple" })
        {
            var buyer = await BuyerAsync();
            var (_, bought) = await BuyAsync(buyer, store);
            Assert.Equal(RefundStatus.NotManual, await SwapAsync(bought, buyer, b));
            await AuditAsync(buyer, 5_000, 0);
        }
        var offer = await BuyerAsync();
        var (_, offerId) = await DoubtAsync(offer);
        Assert.Equal(RefundStatus.Ok, await CreditAsync(offerId, offer.User));
        Assert.Equal(RefundStatus.NotManual, await SwapAsync(offerId, offer, b));

        var (sale, id) = await DoubtAsync();
        Assert.Equal(RefundStatus.WrongState, await SwapAsync(id, a, b)); // ainda em dúvida
        await CreditAsync(id, a.User);
        Assert.Equal((RefundStatus.OtherAccount, RefundStatus.OtherAccount), (await SwapAsync(id, b, a), await SwapAsync(id, a, a)));
        Assert.Equal(RefundStatus.AccountClosed, (await Store.SwapManualCreditAsync(id, a.User, Guid.NewGuid(), Po, true, _now, Limits)).Status);
        var leaving = await BuyerAsync();
        await LeaveAsync(leaving);
        Assert.Equal(RefundStatus.AccountClosed, await SwapAsync(id, a, leaving));
        await FinishAsync(leaving);
        Assert.Equal(RefundStatus.AccountClosed, await SwapAsync(id, a, leaving));
        await AuditAsync(a, 5_000, 0); // recusado: a conta errada não perde nada

        await RefundAsync(sale); // devolvida pela loja
        Assert.Equal(RefundStatus.StoreRefunded, await SwapAsync(id, a, b));
        await ApplyAsync(sale with { CheckedAt = _now }); // desfeito: está creditada de novo
        await Store.StartRefundAsync(id, _now, Po, true, _now, Limits);
        Assert.Equal(RefundStatus.WrongState, await SwapAsync(id, a, b)); // em curso
        await Store.ConcludeExternalAsync(id, Po, true, _now);
        Assert.Equal(RefundStatus.WrongState, await SwapAsync(id, a, b));
        await Store.UndoRefundAsync(id, Po, true, _now);
        await AuditAsync(b, 0, 0);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, a, b));
        await AuditAsync(a, 0, 0);
        await AuditAsync(b, 5_000, 0);

        // De teste nunca tem crédito manual; a linha à mão prova a recusa.
        var test = await _db.ScalarAsync($"INSERT INTO purchases (user_id, store, store_transaction_id, sku, chips, is_test, state, store_checked_at, credited_at) VALUES ('{a.Id}', 'apple', 'T55{a.Id[..8]}', 'chips_5k', 5000, true, 'credited', now(), now()) RETURNING id");
        Assert.Equal(RefundStatus.TestPurchase, await SwapAsync(test, a, b));
        Assert.Equal(0, await _db.ScalarAsync($"SELECT limiar_swap_manual_credit({test}, '{a.Id}', '{b.Id}', 0, now())::int"));
        await fx.SuperuserAsync($"DELETE FROM purchases WHERE id = {test}");
    }

    [Fact]
    public async Task IAP_55_swapping_again_needs_the_previous_debt_paid()
    {
        var (a, b, c) = (await BuyerAsync(), await BuyerAsync(), await BuyerAsync());
        var (_, id) = await ManualAsync(a);
        Assert.Equal((RefundStatus.Ok, RefundStatus.Ok), (await SwapAsync(id, a, b), await SwapAsync(id, b, a))); // desfaz a troca
        await AuditAsync(a, 5_000, 0);
        await AuditAsync(b, 0, 0);
        await _db.SetBalanceAsync(a.Id, 4_900);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, a, b));
        Assert.Equal(-4_900, await EntryAsync($"iapswap:{id}:3:out", a, "purchase_refund"));
        Assert.Equal(RefundStatus.SwapPending, await SwapAsync(id, b, c));
        await LoginAsync(a, new DateOnly(2026, 12, 7));
        await AuditAsync(a, 100, 0);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, b, c));
        foreach (var (who, balance) in new[] { (a, 100L), (b, 0L), (c, 5_000L) }) await AuditAsync(who, balance, 0);
    }

    [Fact]
    public async Task IAP_55_after_the_swap_the_purchase_belongs_to_the_right_account()
    {
        // Reembolso: B devolve o que recebeu; a dívida de A continua, e o desfeito volta para B.
        var (a, b) = (await BuyerAsync(), await BuyerAsync());
        var (sale, id) = await ManualAsync(a, 1_000);
        await SwapAsync(id, a, b);
        Assert.Equal((ChipPurchaseOutcome.AlreadyCredited, b.User), ((await ApplyAsync(sale)).Outcome, (await ApplyAsync(sale)).UserId!.Value));
        for (var i = 0; i < 2; i++) await RefundAsync(sale);
        await AuditAsync(a, 0, 4_000);
        await AuditAsync(b, 0, 0);
        await ApplyAsync(sale with { CheckedAt = _now });
        await AuditAsync(b, 5_000, 0);
        await AuditAsync(a, 0, 4_000);

        // Os 7 dias e as fichas não gastas contam da troca.
        var (wrong, right) = (await BuyerAsync(), await BuyerAsync(8_000));
        (_, id) = await ManualAsync(wrong);
        await _db.SetBalanceAsync(right.Id, 100); // antes da troca: não gasta o pacote
        _now += TimeSpan.FromDays(6);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, wrong, right));
        _now += TimeSpan.FromDays(6);
        var early = await Store.StartRefundAsync(id, _now, Po, false, _now, Limits);
        Assert.Equal((RefundStatus.Ok, true, 5_100L), (early.Status, early.WithinNoQuestions, early.Lowest));
        _now += TimeSpan.FromDays(3);
        var late = await Store.StartRefundAsync(id, _now, Po, false, _now, Limits);
        Assert.Equal((RefundStatus.Ok, false), (late.Status, late.WithinNoQuestions));
        await _db.SetBalanceAsync(right.Id, 4_999);
        await _db.SetBalanceAsync(right.Id, 9_000);
        Assert.Equal((RefundStatus.Spent, 4_999L), ((await Store.StartRefundAsync(id, _now, Po, true, _now, Limits)).Status, (await Store.StartRefundAsync(id, _now, Po, true, _now, Limits)).Lowest));
        Assert.Contains(await Store.ListBuyersAsync(_now.AddDays(-10), id), x => x.UserId == right.User && x.Bought == 5_000 && x.Since == _now.AddDays(-9));

        // A saindo ainda paga; excluída, a dívida acaba e B não muda.
        var (gone, keeps) = (await BuyerAsync(), await BuyerAsync());
        (_, id) = await ManualAsync(gone, 1_000);
        await LeaveAsync(gone);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, gone, keeps));
        await AuditAsync(gone, 0, 4_000);
        Assert.Equal(1, await RowsAsync(id, $"swapped_from = '{gone.Id}'"));
        await FinishAsync(gone);
        Assert.Equal(1, await RowsAsync(id, $"user_id = '{keeps.Id}' AND swapped_from IS NULL AND swap_debt = 0 AND state = 'credited'"));
        await AuditAsync(keeps, 5_000, 0);
        // B excluída: a compra fica sem conta e não vai para mais ninguém; a dívida de A continua.
        (_, id) = await ManualAsync(a = await BuyerAsync(), 1_000);
        await SwapAsync(id, a, keeps);
        await LeaveAsync(keeps);
        await FinishAsync(keeps);
        Assert.Equal((RefundStatus.NoAccount, RefundStatus.WrongState), (await SwapAsync(id, keeps, b), await CreditAsync(id, b.User)));
        await AuditAsync(a, 0, 4_000);
        await LoginAsync(a, new DateOnly(2026, 12, 7));
        await AuditAsync(a, 0, 3_800);
        // A conta errada excluída antes da troca: recusado.
        var (_, orphan) = await ManualAsync(a = await BuyerAsync());
        await LeaveAsync(a);
        await FinishAsync(a);
        Assert.Equal(RefundStatus.NoAccount, await SwapAsync(orphan, a, b));
    }

    [Fact]
    public async Task IAP_56_racing_swaps_with_everything_else_leaves_at_most_one_net_credit()
    {
        for (var round = 0; round < 12; round++)
        {
            var (a, b, d) = (await BuyerAsync(), await BuyerAsync(1_000), await BuyerAsync(1_000));
            var (sale, id) = await ManualAsync(a, round % 2 == 0 ? 5_000 : 1_200);
            var (other, otherId) = await ManualAsync(b, 3_000); // troca cruzada: as mesmas duas carteiras, ao contrário
            _now += TimeSpan.FromMinutes(1);
            var kind = round % 4;
            var leaver = round % 8 < 4 ? a : b;
            Func<Task>[] work =
            [
                () => SwapAsync(id, a, b), () => SwapAsync(id, a, b), () => SwapAsync(id, a, d), () => SwapAsync(id, a, b, confirm: false),
                () => SwapAsync(otherId, b, a), () => SwapAsync(otherId, b, d),
                () => CreditAsync(id, d.User),
                () => ApplyAsync(sale with { CheckedAt = _now }), () => ApplyAsync(other with { CheckedAt = _now }),
                () => LoginAsync(a, new DateOnly(2026, 12, 7)), () => LoginAsync(b, new DateOnly(2026, 12, 7)),
                () => kind == 1 ? RefundAsync(sale) : Task.CompletedTask, () => kind == 1 ? RefundAsync(sale) : Task.CompletedTask,
                () => kind == 2 ? Store.StartRefundAsync(id, _now, Po, true, _now, Limits) : Task.CompletedTask,
                async () =>
                {
                    if (kind != 3) return;
                    await LeaveAsync(leaver);
                    await FinishAsync(leaver);
                },
                () => _db.ExecAsync("SELECT * FROM limiar_purge_purchases(500)"),
            ];
            await Task.WhenAll(work.OrderBy(_ => Random.Shared.Next()).Select(w => Task.Run(w)));
            foreach (var x in new[] { a, b, d })
            {
                if (kind == 3 && x == leaver) Assert.Equal(0, await _db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE user_id = '{x.Id}'"));
                else await AuditAsync(x, await BalanceAsync(x), await DebtAsync(x));
            }
            // Um crédito líquido: tudo o que a compra pôs, menos o que tirou e o que ainda se deve por ela, é um pacote, ou zero se devolvida.
            if (kind != 3)
                foreach (var n in new[] { id, otherId })
                    Assert.Equal(0, await _db.ScalarAsync($"""
                        SELECT (SELECT sum(delta) FROM chip_ledger WHERE ref_id = 'iap:' || p.id) - p.debt - p.swap_debt
                             - CASE WHEN p.state = 'credited' THEN p.chips ELSE 0 END FROM purchases p WHERE id = {n}
                        """));
            var swaps = await _db.ScalarAsync($"SELECT swap_count FROM purchases WHERE id = {id}");
            Assert.InRange(swaps, kind == 0 ? 1 : 0, 1);
            Assert.Equal(swaps + 1, await _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'purchase_admin' AND details->>'comando' = 'creditar' AND details->>'compra' = '{id}'"));
        }
        await AssertNoDeadlocksAsync();
    }

    /// <summary>
    /// O reembolso que esperava a chave da compra enquanto a troca passava retira da conta certa: a conta lida antes da chave já não vale.
    /// </summary>
    [Fact]
    public async Task IAP_56_a_command_that_waited_for_the_swap_acts_on_the_new_account()
    {
        var (a, b) = (await BuyerAsync(), await BuyerAsync());
        var (sale, id) = await ManualAsync(a);
        await using var other = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await other.BeginTransactionAsync();
        async Task HoldAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, other, tx);
            await cmd.ExecuteNonQueryAsync();
        }
        await HoldAsync($"SELECT pg_advisory_xact_lock(hashtextextended('iaptx:apple:{sale.TransactionId}', 0))");
        async Task WaitAsync(int waiting)
        {
            for (var i = 0; await _db.ScalarAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted") < waiting; i++)
            {
                Assert.True(i < 200, "o comando não esperou pela transação da loja");
                await Task.Delay(50);
            }
        }
        var swap = SwapAsync(id, a, b);
        await WaitAsync(1);
        var refund = Store.StartRefundAsync(id, _now, Po, true, _now, Limits); // na fila, atrás da troca
        await WaitAsync(2);
        await tx.CommitAsync();
        Assert.Equal((RefundStatus.Ok, RefundStatus.Ok), (await swap, (await refund).Status));
        await AuditAsync(a, 0, 0);
        await AuditAsync(b, 0, 0);
        Assert.Equal(1, await RowsAsync(id, $"user_id = '{b.Id}' AND state = 'refunding' AND refund_debited = 5000 AND debt = 0"));
        Assert.Equal(-5_000, await EntryAsync($"iapref:{id}:1", b, "purchase_refund"));
    }

    /// <summary>Duas trocas cruzadas travam as mesmas carteiras: se cada uma começasse pela sua, fechariam ciclo.</summary>
    [Fact]
    public async Task IAP_56_the_two_wallets_are_always_locked_in_the_same_order()
    {
        var two = new[] { await BuyerAsync(), await BuyerAsync() };
        var first = await _db.ScalarAsync($"SELECT CASE WHEN '{two[0].Id}'::uuid < '{two[1].Id}'::uuid THEN 0 ELSE 1 END");
        var (low, high) = (two[first], two[1 - first]);
        foreach (var (from, to) in new[] { (low, high), (high, low) })
        {
            var (_, id) = await ManualAsync(from);
            await using var other = await _db.DataSource.OpenConnectionAsync();
            await using var tx = await other.BeginTransactionAsync();
            async Task<object?> InOtherAsync(string sql)
            {
                await using var cmd = new NpgsqlCommand(sql, other, tx);
                return await cmd.ExecuteScalarAsync();
            }
            await InOtherAsync($"SELECT 1 FROM wallets WHERE user_id = '{low.Id}' FOR UPDATE");
            var swap = SwapAsync(id, from, to);
            for (var i = 0; await _db.ScalarAsync($"SELECT count(*) FROM pg_stat_activity WHERE {(int)other.ProcessID} = ANY(pg_blocking_pids(pid))") == 0; i++)
            {
                Assert.True(i < 200, "a troca não esperou pela carteira");
                await Task.Delay(50);
            }
            Assert.Equal(1, await InOtherAsync($"SELECT 1 FROM wallets WHERE user_id = '{high.Id}' FOR UPDATE SKIP LOCKED"));
            await tx.CommitAsync();
            Assert.Equal(RefundStatus.Ok, await swap);
        }
    }

    [Fact]
    public async Task IAP_57_the_database_itself_only_moves_a_manual_credit_and_never_raises_the_debt()
    {
        var (a, b) = (await BuyerAsync(), await BuyerAsync());
        var (_, id) = await ManualAsync(a, 1_000);
        async Task DeniedAsync(string set) => Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync($"UPDATE purchases SET {set} WHERE id = {id}"))).SqlState);
        async Task GuardedAsync(string set, long row) => Assert.Contains("não muda", (await Assert.ThrowsAnyAsync<Exception>(() => fx.SuperuserAsync($"UPDATE purchases SET {set} WHERE id = {row}"))).ToString());
        foreach (var set in new[] { $"user_id = '{b.Id}'", $"swapped_from = '{b.Id}'", "swap_count = 1", "swapped_at = now()" }) await DeniedAsync(set);
        var swap = $"user_id = '{b.Id}', swapped_from = '{a.Id}', swap_count = swap_count + 1, swapped_at = now()";
        await GuardedAsync($"user_id = '{b.Id}'", id);
        await GuardedAsync("swap_count = 1, swapped_at = now()", id);

        var buyer = await BuyerAsync();
        var (_, bought) = await BuyAsync(buyer, "apple");
        var google = await BuyerAsync();
        var (_, googleId) = await BuyAsync(google);
        var (_, doubt) = await DoubtAsync();
        foreach (var (row, owner) in new[] { (bought, buyer), (googleId, google), (doubt, a) })
        {
            Assert.Equal(0, await _db.ScalarAsync($"SELECT limiar_swap_manual_credit({row}, '{owner.Id}', '{b.Id}', 0, now())::int"));
            await GuardedAsync(swap.Replace(a.Id, owner.Id, StringComparison.Ordinal), row);
        }
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => _db.ScalarAsync($"SELECT limiar_swap_manual_credit({id}, '{a.Id}', '{b.Id}', 5001, now())::int"))).SqlState);
        Assert.Equal(0, await _db.ScalarAsync($"SELECT limiar_swap_manual_credit({id}, '{b.Id}', '{a.Id}', 0, now())::int"));

        Assert.Equal(RefundStatus.Ok, await SwapAsync(id, a, b));
        Assert.Equal("23001", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync($"UPDATE purchases SET swap_debt = swap_debt + 1 WHERE id = {id}"))).SqlState);
        await GuardedAsync($"swapped_from = '{buyer.Id}'", id);
        await AuditAsync(a, 0, 4_000);
    }

    private Task LeaveAsync(Buyer b) => _db.ExecAsync($"SELECT limiar_request_deletion('{b.Id}', 'app', NULL, NULL)");
    private Task FinishAsync(Buyer b) => _db.ExecAsync($"SELECT limiar_finalize_deletion('{b.Id}')");

    // ------------------------------------------------------------------ quem apresentou, e os avisos do ensaio (P-695, D-229)

    private Task<ChipPurchaseResult> PresentAsync(StorePurchase p, Guid account) => Store.ApplyAsync(p, _now, Limits, default, account);
    private async Task<PurchaseInfo> InfoAsync(StorePurchase p) => Assert.Single(await Store.FindAsync(p.Store, p.TransactionId!));

    [Fact]
    public async Task P_695_the_first_account_that_presents_a_doubtful_purchase_is_kept()
    {
        var (a, b) = (await BuyerAsync(), await BuyerAsync());
        var (sale, id) = await DoubtAsync(); // chegou pela varredura, ou é linha de antes da coluna
        var info = await InfoAsync(sale);
        Assert.Equal((null, null, false), (info.PresentedBy, info.PresentedAt, info.PresentedByOthers));
        var first = _now;
        for (var i = 0; i < 2; i++) await PresentAsync(sale, a.User);
        _now += TimeSpan.FromHours(1);
        await PresentAsync(sale, a.User);
        info = await InfoAsync(sale);
        Assert.Equal((a.User, first, false), (info.PresentedBy, info.PresentedAt, info.PresentedByOthers));
        await PresentAsync(sale, b.User);
        await ApplyAsync(sale); // a varredura não apresenta
        info = await InfoAsync(sale);
        Assert.Equal((a.User, first, true, true), (info.PresentedBy, info.PresentedAt, info.PresentedByOthers, info.InDoubt));
        await AuditAsync(a, 0, 0); // apresentar não credita ninguém

        // Creditada, o registro fica, e apresentar de novo não o muda.
        Assert.Equal(RefundStatus.Ok, await CreditAsync(id, b.User));
        await PresentAsync(sale, b.User);
        Assert.Equal(a.User, (await InfoAsync(sale)).PresentedBy);
        await AuditAsync(b, 5_000, 0);
    }

    [Fact]
    public async Task P_695_only_an_open_doubt_of_apple_records_who_presented()
    {
        var (a, leaving) = (await BuyerAsync(), await BuyerAsync());
        await _db.ExecAsync($"SELECT limiar_request_deletion('{leaving.Id}', 'app', NULL, NULL)");
        var (refunded, _) = await DoubtAsync();
        await RefundAsync(refunded);
        var (released, id) = await DoubtAsync();
        await ReleaseAsync(id);
        var (open, _) = await DoubtAsync();
        var bought = Sale(await IntentAsync(a, "apple"), "apple");
        foreach (var (sale, who) in new[]
        {
            (Sale(null), a), (Sale(null, "apple") with { Quantity = 2, PriceMicros = 1 }, a), (bought, a), (released, a), (open, leaving),
            (refunded with { Money = StoreMoney.Refunded }, a),
        })
        {
            await PresentAsync(sale, who.User);
            Assert.Null((await InfoAsync(sale)).PresentedAt);
        }
        await AuditAsync(a, 5_000, 0);
    }

    [Fact]
    public async Task P_695_deletion_takes_the_presenter_out_and_nobody_takes_its_place()
    {
        var (gone, b) = (await BuyerAsync(), await BuyerAsync());
        var (sale, _) = await DoubtAsync();
        await PresentAsync(sale, gone.User);
        await _db.ExecAsync($"SELECT limiar_request_deletion('{gone.Id}', 'app', NULL, NULL)");
        await _db.ExecAsync($"SELECT limiar_finalize_deletion('{gone.Id}')");
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE presented_by = '{gone.Id}'"));
        await PresentAsync(sale, b.User);
        var info = await InfoAsync(sale);
        Assert.Equal((null, _now, true), (info.PresentedBy, info.PresentedAt, info.PresentedByOthers));
    }

    [Fact]
    public async Task P_695_the_trigger_keeps_who_presented_first()
    {
        var (a, b) = (await BuyerAsync(), await BuyerAsync());
        var (sale, id) = await DoubtAsync();
        await PresentAsync(sale, a.User);
        foreach (var set in new[] { $"presented_by = '{b.Id}'", "presented_at = now()", "presented_by = NULL, presented_at = NULL" })
            Assert.Equal("23001", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync($"UPDATE purchases SET {set} WHERE id = {id}"))).SqlState);
    }

    [Fact]
    public async Task P_695_presenting_deleting_and_crediting_together_never_deadlock_or_leave_a_deleted_presenter()
    {
        for (var round = 0; round < 12; round++)
        {
            var (a, b) = (await BuyerAsync(), await BuyerAsync());
            var (first, id) = await DoubtAsync();
            var (second, _) = await DoubtAsync();
            Func<Task>[] work =
            [
                () => PresentAsync(first, a.User), () => PresentAsync(second, a.User), () => PresentAsync(first, b.User), () => PresentAsync(second, b.User),
                () => ApplyAsync(first), () => CreditAsync(id, b.User), () => CreditAsync(id, a.User),
                async () =>
                {
                    await _db.ExecAsync($"SELECT limiar_request_deletion('{a.Id}', 'app', NULL, NULL)");
                    await _db.ExecAsync($"SELECT limiar_finalize_deletion('{a.Id}')");
                },
            ];
            await Task.WhenAll(work.OrderBy(_ => Random.Shared.Next()).Select(w => Task.Run(w)));
            Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE presented_by = '{a.Id}' OR user_id = '{a.Id}'"));
            Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = 'iap:{id}' AND reason = 'chip_purchase'"));
            await AuditAsync(b, await BalanceAsync(b), 0);
        }
        await AssertNoDeadlocksAsync();
    }

    [Fact]
    public async Task P_695_the_rehearsal_tells_debt_suspension_and_partial_refund_and_the_alert_goes_with_the_credit()
    {
        var b = await BuyerAsync();
        for (var i = 0; i < 3; i++) // três reembolsos com ficha gasta: dívida e compras suspensas
        {
            var (sale, _) = await BuyAsync(b, "apple");
            await _db.SetBalanceAsync(b.Id, 0);
            await RefundAsync(sale);
            if (i < 2) await fx.SuperuserAsync($"UPDATE purchases SET debt = 0, refund_debited = chips WHERE user_id = '{b.Id}'"); // quitada, para poder abrir a próxima
        }
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.Id}'");
        var (doubt, id) = await DoubtAsync();
        await ApplyAsync(doubt with { PartialRefund = 40_000 });
        Assert.Equal((40_000, true), ((await InfoAsync(doubt)).PartialRefund, (await InfoAsync(doubt)).InDoubt));
        Assert.Equal(0, await DueAsync(id, PurchaseAlerts.PartialRefund)); // ainda sem ficha entregue

        foreach (var confirm in new[] { false, true })
        {
            var r = await Store.CreditDoubtfulAsync(id, b.User, Po, confirm, _now, Limits);
            Assert.Equal((RefundStatus.Ok, 5_000, 5_000, 0), (r.Status, r.DebtBefore, r.DebtPaid, r.Balance));
            Assert.Equal((true, true, 40_000), (r.PurchasesSuspended, r.AccountBanned, r.Purchase!.PartialRefund));
        }
        Assert.Equal((int)PurchaseAlerts.PartialRefund, await DueAsync(id, PurchaseAlerts.PartialRefund));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key = 'iap:{id}'"));

        var clean = await BuyerAsync();
        var (other, otherId) = await DoubtAsync();
        await ApplyAsync(other with { PartialRefund = 40_000 });
        await ApplyAsync(other); // a Apple desfez a parte
        var c = await Store.CreditDoubtfulAsync(otherId, clean.User, Po, true, _now, Limits);
        Assert.Equal((RefundStatus.Ok, 0, false, false, null), (c.Status, c.DebtBefore, c.PurchasesSuspended, c.AccountBanned, c.Purchase!.PartialRefund));
        Assert.Equal(0, await DueAsync(otherId, PurchaseAlerts.PartialRefund));
    }

    // ------------------------------------------------------------------ exclusão, papéis, prazos, corrida

    [Fact]
    public async Task IAP_21_35_deletion_keeps_the_fiscal_record_without_the_account_and_the_suspension_on_the_device()
    {
        var b = await BuyerAsync();
        var (kept, id) = await BuyAsync(b);
        var (debt, debtId) = await BuyAsync(b);
        var pendingIntent = await IntentAsync(b, sku: "chips_15k");
        var pending = Sale(pendingIntent, sku: "chips_15k", money: StoreMoney.Pending) with { TransactionId = null };
        await ApplyAsync(pending);
        await _db.SetBalanceAsync(b.Id, 0);
        await RefundAsync(debt);
        await _db.ExecAsync($"SELECT limiar_request_deletion('{b.Id}', 'app', NULL, NULL)");
        await _db.ExecAsync($"SELECT limiar_finalize_deletion('{b.Id}')");
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchase_intents WHERE user_id = '{b.Id}'"));
        Assert.Equal(2, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE id IN ({id}, {debtId}) AND user_id IS NULL AND intent_id IS NULL AND purchase_token IS NULL AND token_hash IS NULL AND country IS NULL AND debt = 0 AND device_mark IS NOT NULL AND device_release_on = ((now() AT TIME ZONE 'UTC') + interval '180 days')::date AND chips = 5000 AND store_transaction_id IS NOT NULL"));

        var rows = await _db.ScalarAsync("SELECT count(*) FROM chip_ledger");
        // Reembolso depois da exclusão: só o estado, e conta para a suspensão do aparelho.
        Assert.Equal(ChipPurchaseOutcome.Refunded, (await RefundAsync(kept)).Outcome);
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE id = {id} AND state = 'refunded' AND refund_strike AND refund_debited = 0"));
        // A mesma transação não credita em outra conta, e o pagamento que chega tarde não tem a quem creditar.
        var other = await BuyerAsync();
        Assert.NotEqual(ChipPurchaseOutcome.Credited, (await ApplyAsync(kept with { IntentId = await IntentAsync(other) })).Outcome);
        Assert.Equal("no_account", (await ApplyAsync(pending with { Money = StoreMoney.Paid, TransactionId = "GPA.tarde-" + b.Id[..8] })).Reason);
        Assert.Equal(rows, await _db.ScalarAsync("SELECT count(*) FROM chip_ledger"));
        // O 3º, de uma conta nova no mesmo aparelho, suspende.
        var again = await BuyerAsync(device: b.Device);
        _now += TimeSpan.FromDays(2);
        var (third, _) = await BuyAsync(again);
        await _db.SetBalanceAsync(again.Id, 0);
        await RefundAsync(third);
        Assert.Equal(1, await FlagsAsync(again, "refund_abuse"));
    }

    [Fact]
    public async Task IAP_35_36_racing_everything_on_one_account_never_deadlocks_or_breaks_the_ledger()
    {
        for (var round = 0; round < 10; round++)
        {
            var b = await BuyerAsync(20_000);
            var sales = new List<StorePurchase>();
            for (var i = 0; i < 3; i++) sales.Add((await BuyAsync(b, "apple")).Sale);
            _now += TimeSpan.FromDays(1);
            var fresh = Sale(await IntentAsync(b, "apple", "chips_15k"), "apple", "chips_15k");
            var table = "R" + b.Id[..8];
            await _db.Ledger.BuyInAsync(table, 0, RoomTier.Mid, LedgerOwner.User(b.User), 1_000, "buyin:r:" + b.Id);
            Func<Task>[] work =
            [
                () => RefundAsync(sales[0]), () => RefundAsync(sales[1]), () => RefundAsync(sales[0]), () => RefundAsync(sales[2]), () => ApplyAsync(fresh), () => ApplyAsync(fresh),
                () => ApplyAsync(sales[0]),
                () => LoginAsync(b, new DateOnly(2026, 12, 7)),
                () => _db.Ledger.TopUpAsync(table, 0, 500, "rebuy:r:" + b.Id),
                () => _db.Ledger.PersistHandAsync(table, 1, [(0, 900)]),
                () => _db.Ledger.CashOutAsync(table, 0, 900, "cashout:r:" + b.Id),
                () => Store.ClearStrikesAsync(b.User, Po, true, _now),
                () => _db.ExecAsync("SELECT * FROM limiar_purge_purchases(500)"),
                () => round % 2 == 0 ? OpenAsync(b) : _db.ExecAsync($"SELECT limiar_request_deletion('{b.Id}', 'app', NULL, NULL)"),
                () => round % 2 == 0 ? OpenAsync(b, "apple") : Task.Delay(5).ContinueWith(_ => _db.ExecAsync($"SELECT limiar_finalize_deletion('{b.Id}')")).Unwrap(),
            ];
            await Task.WhenAll(work.OrderBy(_ => Random.Shared.Next()).Select(w => Task.Run(w))); // deadlock lançaria 40P01 nos caminhos sem repetição
            if (round % 2 == 0)
            {
                await AuditAsync(b, await BalanceAsync(b), await DebtAsync(b));
                continue;
            }
            // Exclusão no meio: termina, e nada nasce depois dela.
            await _db.Ledger.RecoverEscrowAsync();
            await _db.ExecAsync($"SELECT limiar_finalize_deletion('{b.Id}')");
            await ApplyAsync(fresh);
            Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM wallets WHERE user_id = '{b.Id}'"));
            Assert.Equal(0, await _db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE user_id = '{b.Id}'"));
            Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE user_id = '{b.Id}'"));
        }
        await AssertNoDeadlocksAsync();
    }

    /// <summary>
    /// A volta de um reembolso abate a dívida de uma compra mais antiga. Enquanto espera por ela, não pode segurar a compra nova: quem trava
    /// várias em ordem de id (prazos, <c>revisar</c>) fecharia o ciclo.
    /// </summary>
    [Fact]
    public async Task IAP_36_giving_back_a_refund_waits_for_the_older_debt_without_holding_the_newer_purchase()
    {
        var b = await BuyerAsync();
        var (older, olderId) = await BuyAsync(b, "apple");
        var (_, id) = await BuyAsync(b, "apple");
        Assert.Equal(RefundStatus.Ok, (await Store.StartRefundAsync(id, _now, Po, true, _now, Limits)).Status);
        await _db.SetBalanceAsync(b.Id, 0);
        await RefundAsync(older);
        await AuditAsync(b, 0, 5_000);

        await using var other = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await other.BeginTransactionAsync();
        async Task<object?> InOtherAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, other, tx);
            return await cmd.ExecuteScalarAsync();
        }
        await InOtherAsync($"SELECT id FROM purchases WHERE id = {olderId} FOR UPDATE");
        var undo = Store.UndoRefundAsync(id, Po, true, _now);
        for (var i = 0; await _db.ScalarAsync($"SELECT count(*) FROM pg_stat_activity WHERE {(int)other.ProcessID} = ANY(pg_blocking_pids(pid))") == 0; i++)
        {
            Assert.True(i < 200, "a volta do reembolso não esperou pela dívida");
            await Task.Delay(50);
        }
        Assert.Equal(id, await InOtherAsync($"SELECT id FROM purchases WHERE id = {id} FOR UPDATE SKIP LOCKED"));
        await tx.CommitAsync();
        Assert.Equal(RefundStatus.Ok, (await undo).Status);
        await AuditAsync(b, 0, 0);
    }

    /// <summary>O mesmo com a dívida mais antiga vinda de uma troca de conta (SEC-R300-04): ela também é travada antes da compra nova.</summary>
    [Fact]
    public async Task IAP_56_giving_back_a_refund_waits_for_the_older_swap_debt_without_holding_the_newer_purchase()
    {
        var (b, right) = (await BuyerAsync(), await BuyerAsync());
        var (_, olderId) = await ManualAsync(b);
        var (_, id) = await BuyAsync(b, "apple");
        Assert.Equal(RefundStatus.Ok, (await Store.StartRefundAsync(id, _now, Po, true, _now, Limits)).Status);
        await _db.SetBalanceAsync(b.Id, 0);
        Assert.Equal(RefundStatus.Ok, await SwapAsync(olderId, b, right));
        await AuditAsync(b, 0, 5_000);

        await using var other = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await other.BeginTransactionAsync();
        async Task<object?> InOtherAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, other, tx);
            return await cmd.ExecuteScalarAsync();
        }
        await InOtherAsync($"SELECT id FROM purchases WHERE id = {olderId} FOR UPDATE");
        var undo = Store.UndoRefundAsync(id, Po, true, _now);
        for (var i = 0; await _db.ScalarAsync($"SELECT count(*) FROM pg_stat_activity WHERE {(int)other.ProcessID} = ANY(pg_blocking_pids(pid))") == 0; i++)
        {
            Assert.True(i < 200, "a volta do reembolso não esperou pela dívida da troca");
            await Task.Delay(50);
        }
        Assert.Equal(id, await InOtherAsync($"SELECT id FROM purchases WHERE id = {id} FOR UPDATE SKIP LOCKED"));
        await tx.CommitAsync();
        Assert.Equal(RefundStatus.Ok, (await undo).Status);
        await AuditAsync(b, 0, 0);
    }

    /// <summary>A repetição da transação esconderia um deadlock; o contador do banco, não.</summary>
    private async Task AssertNoDeadlocksAsync()
    {
        await Task.Delay(1_200); // o PostgreSQL publica as estatísticas de uma sessão ociosa em até 1 s
        Assert.Equal(0, await _db.ScalarAsync("SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()"));
    }

    [Theory]
    [InlineData("DELETE FROM purchases")]
    [InlineData("UPDATE purchases SET user_id = NULL")]
    [InlineData("UPDATE purchases SET sku = sku")]
    [InlineData("UPDATE purchases SET chips = chips")]
    [InlineData("UPDATE purchases SET store = store")]
    [InlineData("UPDATE purchases SET device_mark = NULL")]
    [InlineData("UPDATE purchases SET is_test = is_test")]
    [InlineData("DELETE FROM purchase_intents")]
    [InlineData("UPDATE purchase_intents SET user_id = user_id")]
    [InlineData("INSERT INTO purchase_settings DEFAULT VALUES")]
    [InlineData("DELETE FROM purchase_settings")]
    [InlineData("ALTER TABLE purchases DISABLE TRIGGER purchases_guard")]
    public async Task IAP_37_the_api_role_cannot_rewrite_what_a_purchase_is(string sql) =>
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync(sql))).SqlState);

    [Fact]
    public async Task IAP_37_the_trigger_keeps_number_and_first_credit()
    {
        var (_, id) = await BuyAsync(await BuyerAsync());
        foreach (var set in new[] { "store_transaction_id = 'GPA.outro'", "store_transaction_id = NULL", "credited_at = NULL", "credited_at = now()" })
            Assert.Equal("23001", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync($"UPDATE purchases SET {set} WHERE id = {id}"))).SqlState);
    }

    [Fact]
    public async Task IAP_39_the_daily_cleaning_respects_the_deadlines()
    {
        var b = await BuyerAsync();
        async Task<long> RowAsync(string number, string extra, string values) => await _db.ScalarAsync($"SELECT 1") + await InsertAsync(number, extra, values);
        async Task<long> InsertAsync(string number, string extra, string values)
        {
            await fx.SuperuserAsync($"INSERT INTO purchases (store, store_transaction_id, sku, chips, store_checked_at, {extra}) VALUES ('google', '{number}', 'chips_5k', 5000, now(), {values})");
            return 0;
        }
        var year = DateTime.UtcNow.Year;
        await RowAsync("P.velha", "state, credited_at, purchased_at", $"'credited', now(), '{year - 6}-12-31T23:59:59Z'");
        await RowAsync("P.nova", "state, credited_at, purchased_at", $"'credited', now(), '{year - 5}-01-01T00:00:00Z'");
        await RowAsync("P.troca", "user_id, state, credited_at, purchased_at, swapped_from, swapped_at, swap_count, swap_debt", $"'{b.Id}', 'credited', now(), '{year - 9}-05-05', '{(await BuyerAsync()).Id}', now(), 1, 1");
        await RowAsync("P.divida", "user_id, state, refund_via, debt, credited_at, purchased_at", $"'{b.Id}', 'refunded', 'store', 5000, now(), '{year - 9}-05-05'");
        await RowAsync("P.marca", "state, credited_at, purchased_at, device_mark, device_release_on", "'credited', now(), now(), sha256('a'), (now() AT TIME ZONE 'UTC')::date");
        await RowAsync("P.marca2", "state, credited_at, purchased_at, device_mark, device_release_on", "'credited', now(), now(), sha256('b'), (now() AT TIME ZONE 'UTC')::date + 1");
        await _db.ExecAsync($"INSERT INTO purchase_intents (user_id, store, sku, device_mark, created_at) VALUES ('{b.Id}', 'google', 'chips_5k', sha256('c'), now() - interval '181 days'), ('{b.Id}', 'google', 'chips_5k', sha256('c'), now() - interval '179 days')");
        Assert.True((await new PgAccountStore(_db.DataSource).PurgeAsync(500)).Purchases >= 1);
        Assert.Equal(0, await _db.ScalarAsync("SELECT count(*) FROM purchases WHERE store_transaction_id = 'P.velha'"));
        Assert.Equal(5, await _db.ScalarAsync("SELECT count(*) FROM purchases WHERE store_transaction_id IN ('P.troca', 'P.nova', 'P.divida', 'P.marca', 'P.marca2')"));
        Assert.Equal(1, await _db.ScalarAsync("SELECT count(*) FROM purchases WHERE store_transaction_id IN ('P.marca', 'P.marca2') AND device_mark IS NULL"));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM purchase_intents WHERE user_id = '{b.Id}'"));
    }
}
