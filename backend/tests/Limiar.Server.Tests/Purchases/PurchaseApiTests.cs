using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Purchases;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Purchases;

/// <summary>Rotas, lojas falsas, avisos, varredura e comandos (03 §3.9.15) com o <c>Program</c> inteiro e o papel <c>limiar_app</c>.</summary>
public sealed class PurchaseApiTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>, IAsyncLifetime
{
    private readonly PurchaseApp _app = new(fx.AppConnectionString);
    private readonly PgDatabase _db = new(fx.AppConnectionString);
    private PurchaseStores Stores => _app.Stores;
    private PurchaseSweepService Sweep => _app.Services.GetRequiredService<PurchaseSweepService>();

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await _db.ExecAsync("UPDATE purchase_settings SET sales_enabled = true, sandbox_until = NULL");
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    private Task<Phone> PlayerAsync() => _app.GuestAsync();
    private Task<long> BalanceAsync(Phone p) => _db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{p.UserId}'");
    private static Task<(HttpStatusCode Status, JsonElement Body)> OpenAsync(Phone p, string store = "google", string sku = "chips_5k", object? age = null) =>
        p.Http.PostAsync("/api/purchases/intents", new { store, sku, ageCleared = age ?? true }, p.Access);

    private static async Task<string> IntentAsync(Phone p, string store = "google", string sku = "chips_5k")
    {
        var r = await OpenAsync(p, store, sku);
        Assert.Equal("200", r.Code());
        return r.Body.GetProperty("intentId").GetString()!;
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> ConfirmAsync(Phone p, FakeSale s) => ConfirmAsync(p, s.Store, s.Proof);
    private static Task<(HttpStatusCode Status, JsonElement Body)> ConfirmAsync(Phone p, string store, string proof) =>
        p.Http.PostAsync("/api/purchases/confirm", store == "google" ? new { store, purchaseToken = proof } : (object)new { store, transactionId = proof }, p.Access);

    private static string Status((HttpStatusCode Status, JsonElement Body) r) => r.Status == HttpStatusCode.OK ? r.Body.GetProperty("status").GetString()! : r.Code();

    private async Task<HttpStatusCode> PushAsync(object body, string? token)
    {
        using var http = _app.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/stores/google/notifications") { Content = JsonContent.Create(body) };
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await http.SendAsync(req)).StatusCode;
    }

    private async Task<HttpStatusCode> AppleAsync(string signedPayload)
    {
        using var http = _app.CreateClient();
        return (await http.PostAsJsonAsync("/api/stores/apple/notifications", new { signedPayload })).StatusCode;
    }

    private async Task<(Phone Player, FakeSale Sale, long Id)> BoughtAsync(string store = "google")
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell(store, await IntentAsync(p, store));
        Assert.Equal("credited", Status(await ConfirmAsync(p, sale)));
        return (p, sale, await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'"));
    }

    // ------------------------------------------------------------------ abertura

    [Fact]
    public async Task The_offers_screen_and_IAP_01_06_the_age_and_the_sku()
    {
        var p = await PlayerAsync();
        var offers = (await p.Http.GetAsync("/api/purchases/offers", p.Access)).Body;
        Assert.True(offers.GetProperty("available").GetBoolean());
        Assert.Equal([("chips_5k", 5000), ("chips_15k", 15000), ("chips_35k", 35000), ("chips_80k", 80000)],
            offers.GetProperty("packs").EnumerateArray().Select(k => (k.GetProperty("sku").GetString()!, k.GetProperty("chips").GetInt32())));
        Assert.Equal("404 UNKNOWN_ITEM", (await OpenAsync(p, sku: "chips_1")).Code());
        Assert.Equal("403 AGE_NOT_CONFIRMED", (await OpenAsync(p, age: false)).Code());
        Assert.Equal("400 INVALID_REQUEST", (await OpenAsync(p, age: "18+")).Code()); // a faixa não é aceita nem por engano
        Assert.Equal("400 INVALID_REQUEST", (await OpenAsync(p, "steam")).Code());
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchase_intents WHERE user_id = '{p.UserId}'"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Http.PostAsync("/api/purchases/intents", new { })).Status);
        var wallet = (await p.Http.GetAsync("/api/wallet", p.Access)).Body;
        Assert.Equal(0, wallet.GetProperty("chipDebt").GetInt64());
    }

    [Fact]
    public async Task IAP_07_seated_cannot_open_and_an_orphan_seat_is_returned_first()
    {
        var p = await PlayerAsync();
        await _db.Ledger.BuyInAsync("morta1", 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(p.UserId)), 500, "buyin:morta1:" + p.UserId); // mesa de um processo que não existe mais
        Assert.Equal("200", (await OpenAsync(p)).Code());
        Assert.Equal(2_000, await BalanceAsync(p));

        var seated = await PlayerAsync();
        var store = _app.Services.GetRequiredService<PgPurchaseStore>();
        await _db.Ledger.BuyInAsync("viva1", 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(seated.UserId)), 500, "buyin:viva1:" + seated.UserId);
        var device = RandomNumberGenerator.GetBytes(32);
        Assert.Equal(OpenStatus.Seated, (await store.OpenAsync(Guid.Parse(seated.UserId), device, device, "google", "chips_5k", DateTimeOffset.UtcNow, _app.Services.GetRequiredService<PurchaseService>().Limits)).Status);
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchase_intents WHERE user_id = '{seated.UserId}'"));
    }

    [Fact]
    public async Task IAP_31_the_fourth_purchase_of_the_day_says_when()
    {
        var p = await PlayerAsync();
        for (var i = 0; i < 3; i++) Assert.Equal("credited", Status(await ConfirmAsync(p, Stores.Sell("google", await IntentAsync(p)))));
        var r = await OpenAsync(p);
        Assert.Equal("429 PURCHASE_LIMIT", r.Code());
        var next = DateTimeOffset.FromUnixTimeMilliseconds(r.Body.GetProperty("nextAvailableAt").GetInt64());
        Assert.InRange(next, DateTimeOffset.UtcNow.AddHours(23), DateTimeOffset.UtcNow.AddHours(24));
        Assert.Equal("PURCHASE_LIMIT", (await p.Http.GetAsync("/api/purchases/offers", p.Access)).Body.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task IAP_33_the_switch_stops_new_purchases_and_nothing_else()
    {
        var p = await PlayerAsync();
        var pending = Stores.Sell("google", await IntentAsync(p), edit: s => s.State = "PENDING");
        Assert.Equal("pending", Status(await ConfirmAsync(p, pending)));
        var (other, sale, _) = await BoughtAsync();
        Assert.Equal(0, await CommandAsync("venda", "desligar", "--operador", "po", "--motivo", "teste da chave de desligar"));
        Assert.Equal("200", (await OpenAsync(p)).Code()); // ensaio não desliga
        Assert.Equal(0, await CommandAsync("venda", "desligar", "--operador", "po", "--motivo", "teste da chave de desligar", "--confirmar"));
        Assert.Equal("409 PURCHASES_DISABLED", (await OpenAsync(p)).Code());
        pending.State = "PURCHASED";
        Assert.Equal("credited", Status(await ConfirmAsync(p, pending)));
        sale.Order = "REFUNDED";
        Assert.Equal("refunded", Status(await ConfirmAsync(other, sale)));
        Assert.Equal((7_000, 2_000), (await BalanceAsync(p), await BalanceAsync(other)));
    }

    // ------------------------------------------------------------------ entrega

    [Theory, InlineData("google"), InlineData("apple")]
    public async Task IAP_09_delivery_app_notice_and_sweep_together_credit_once_and_consume(string store)
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell(store, await IntentAsync(p, store));
        Task Notice() => store == "google" ? PushAsync(PurchaseStores.PushBody(sale), PurchaseStores.PushToken()) : AppleAsync(PurchaseStores.Notification("ONE_TIME_CHARGE", sale));
        if (store == "apple") Stores.History.Enqueue("ONE_TIME_CHARGE " + PurchaseStores.Notification("ONE_TIME_CHARGE", sale));
        await Task.WhenAll(ConfirmAsync(p, sale), ConfirmAsync(p, sale), Notice(), Notice(), Sweep.RunOnceAsync(default));
        var again = await ConfirmAsync(p, sale);
        Assert.Equal(("already_credited", 7_000L, true), (Status(again), again.Body.GetProperty("balance").GetInt64(), again.Body.GetProperty("finish").GetBoolean()));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{p.UserId}' AND reason = 'chip_purchase' AND delta = 5000 AND idempotency_key = ref_id AND ref_id ~ '^iap:[0-9]+$'"));
        if (store == "google") Assert.True(sale.Consumed >= 1);
        Assert.Equal(store == "google" ? 1 : 0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{sale.Number}' AND consumed_at IS NOT NULL"));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{sale.Number}' AND price_micros = 4900000 AND currency = 'BRL' AND purchased_at IS NOT NULL"));
    }

    [Fact]
    public async Task IAP_10_forged_other_app_and_test_receipts_credit_nothing()
    {
        var p = await PlayerAsync();
        foreach (var (store, proof) in new[] { ("google", "token-inventado"), ("apple", "99999") }) Assert.Equal("400 INVALID_RECEIPT", (await ConfirmAsync(p, store, proof)).Code());
        var elsewhere = Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Bundle = "tech.outro.app");
        Assert.Equal("400 INVALID_RECEIPT", (await ConfirmAsync(p, elsewhere)).Code());
        Assert.Equal("rejected", Status(await ConfirmAsync(p, Stores.Sell("google", await IntentAsync(p), edit: s => s.Test = true))));
        Assert.Equal("400 INVALID_RECEIPT", (await ConfirmAsync(p, Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Test = true))).Code());
        Assert.DoesNotContain(Stores.Calls, c => c.Contains("sandbox", StringComparison.Ordinal)); // desligado, a Apple de teste nem é consultada
        Assert.Equal(2_000, await BalanceAsync(p));
        Assert.True(_app.Count(4803) >= 1);

        Assert.Equal(0, await CommandAsync("sandbox", "ligar", "--dias", "14", "--operador", "po", "--motivo", "revisão da loja em andamento", "--confirmar"));
        var test = Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Test = true);
        Assert.Equal("credited", Status(await ConfirmAsync(p, test)));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{test.Number}' AND is_test"));
    }

    [Theory, InlineData("google"), InlineData("apple")]
    public async Task IAP_11_the_receipt_of_A_sent_by_B_credits_A_and_tells_B_nothing(string store)
    {
        var (a, b) = (await PlayerAsync(), await PlayerAsync());
        var sale = Stores.Sell(store, await IntentAsync(a, store));
        for (var i = 0; i < 2; i++)
        {
            var r = await ConfirmAsync(b, sale);
            Assert.Equal("""{"status":"other_account","finish":true}""", r.Body.GetRawText());
        }
        Assert.Equal((7_000, 2_000), (await BalanceAsync(a), await BalanceAsync(b)));
    }

    [Fact]
    public async Task IAP_12_43_nobody_to_credit_is_never_consumed_and_a_failed_consume_is_retried()
    {
        var p = await PlayerAsync();
        var orphan = Stores.Sell("google", null);
        var r = await ConfirmAsync(p, orphan);
        Assert.Equal("""{"status":"rejected","finish":false}""", r.Body.GetRawText());
        var pending = Stores.Sell("google", await IntentAsync(p), edit: s => s.State = "PENDING");
        await ConfirmAsync(p, pending);

        Stores.ConsumeFails = true;
        var sale = Stores.Sell("google", await IntentAsync(p, sku: "chips_15k"), "chips_15k");
        Assert.Equal("credited", Status(await ConfirmAsync(p, sale)));
        await Sweep.RunOnceAsync(default);
        await fx.SuperuserAsync($"ALTER TABLE purchases DISABLE TRIGGER purchases_guard; UPDATE purchases SET credited_at = now() - interval '25 hours' WHERE store_transaction_id = '{sale.Number}'; ALTER TABLE purchases ENABLE TRIGGER purchases_guard");
        await Sweep.RunOnceAsync(default);
        await Sweep.RunOnceAsync(default);
        var id = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'");
        Assert.Equal(1, _app.Count(4808, id));
        Stores.ConsumeFails = false;
        await Sweep.RunOnceAsync(default);
        await Sweep.RunOnceAsync(default);
        Assert.Equal((1, 0, 0), (sale.Consumed, orphan.Consumed, pending.Consumed));
        Assert.Equal(17_000, await BalanceAsync(p));
        Assert.Equal(1, _app.Count(4802, await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{orphan.Number}'")));
    }

    private static string Raw((HttpStatusCode Status, JsonElement Body) r) => r.Body.GetRawText();
    private const string Final = """{"status":"rejected","finish":true}""", Held = """{"status":"rejected","finish":false}""";
    private static readonly DateTimeOffset BeforeAnyAccount = DateTimeOffset.UtcNow.AddDays(-1);

    private Task<long> RecordedAsync(FakeSale s, string where) =>
        _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{s.Number}' AND credited_at IS NULL AND {where}");

    [Fact]
    public async Task IAP_12_49_apple_finishes_what_a_former_account_left_and_holds_what_may_be_our_mistake()
    {
        var p = await PlayerAsync();
        foreach (var intent in new[] { null, Guid.NewGuid().ToString("D") })
        {
            var left = Stores.Sell("apple", intent, edit: s => s.PaidAt = BeforeAnyAccount);
            var lost = Stores.Sell("apple", intent); // a conta já existia: a abertura pode ter se perdido do nosso lado
            for (var i = 0; i < 2; i++) Assert.Equal((Final, Held), (Raw(await ConfirmAsync(p, left)), Raw(await ConfirmAsync(p, lost))));
            foreach (var s in new[] { left, lost })
            {
                Assert.Equal(1, await RecordedAsync(s, "state = 'rejected' AND reject_reason = 'no_account' AND alerts_due & 1 = 1"));
                Assert.Equal(1, _app.Count(4802, await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{s.Number}'")));
            }
            var google = Stores.Sell("google", intent, edit: s => s.PaidAt = BeforeAnyAccount);
            Assert.Equal((Held, 0), (Raw(await ConfirmAsync(p, google)), google.Consumed));
        }
        Assert.Equal(2_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task IAP_12_49_the_purchase_of_a_leaving_account_is_final_before_and_after_it_is_gone()
    {
        var (gone, other) = (await PlayerAsync(), await PlayerAsync());
        var apple = Stores.Sell("apple", await IntentAsync(gone, "apple"));
        var google = Stores.Sell("google", await IntentAsync(gone));
        await _db.ExecAsync($"SELECT limiar_request_deletion('{gone.UserId}', 'app', NULL, NULL)");
        Assert.Equal("""{"status":"other_account","finish":true}""", Raw(await ConfirmAsync(other, apple)));
        Assert.Equal("""{"status":"other_account","finish":false}""", Raw(await ConfirmAsync(other, google)));
        await _db.ExecAsync($"SELECT limiar_finalize_deletion('{gone.UserId}')");
        Assert.Equal(1, await RecordedAsync(apple, "state = 'rejected' AND user_id IS NULL"));
        Assert.Equal((Final, Held), (Raw(await ConfirmAsync(other, apple)), Raw(await ConfirmAsync(other, google))));
    }

    [Fact]
    public async Task IAP_49_each_refusal_of_apple_finishes_only_when_nobody_may_have_lost_paid_chips()
    {
        var p = await PlayerAsync();
        async Task CheckAsync(string expected, string reason, Action<FakeSale> edit)
        {
            var sale = Stores.Sell("apple", await IntentAsync(p, "apple"), edit: edit);
            for (var i = 0; i < 2; i++) Assert.Equal(expected, Raw(await ConfirmAsync(p, sale)));
            Assert.Equal(1, await RecordedAsync(sale, $"state = 'rejected' AND reject_reason = '{reason}' AND (is_test OR alerts_due & 1 = 1)"));
        }
        await CheckAsync(Final, "quantity", s => s.Quantity = 2);
        await CheckAsync(Final, "not_paid", s => s.Price = 0);
        await CheckAsync(Held, "not_paid", s => s.Body = b => b["offerType"] = 3);          // oferta paga
        p = await PlayerAsync(); // 10 confirmações por minuto
        await CheckAsync(Held, "not_paid", s => s.Body = b => b["type"] = "Non-Consumable"); // produto mal cadastrado

        Assert.Equal(0, await CommandAsync("sandbox", "ligar", "--dias", "1", "--operador", "po", "--motivo", "revisão da loja em andamento", "--confirmar"));
        p = await PlayerAsync();
        for (var i = 0; i < 2; i++) await _db.ExecAsync($"INSERT INTO purchases (store, store_transaction_id, sku, chips, is_test, state, store_checked_at, credited_at) VALUES ('apple', '{9_000 + i}', 'chips_80k', 100000, true, 'credited', now(), now())");
        try { await CheckAsync(Final, "test_cap", s => s.Test = true); }
        finally { await fx.SuperuserAsync("DELETE FROM purchases WHERE store_transaction_id IN ('9000', '9001')"); } // o teto do dia é de todos os testes
        Assert.Equal(2_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task IAP_49_a_purchase_voided_before_the_credit_finishes_also_for_another_account_and_also_an_unknown_sku_already_refunded()
    {
        var (a, b) = (await PlayerAsync(), await PlayerAsync());
        var voided = Stores.Sell("apple", await IntentAsync(a, "apple"), edit: s => s.Refunded = true);
        Assert.Equal("""{"status":"other_account","finish":true}""", Raw(await ConfirmAsync(b, voided)));
        Assert.Equal("""{"status":"refunded","finish":true}""", Raw(await ConfirmAsync(a, voided)));
        Assert.Equal(1, await RecordedAsync(voided, "state = 'voided'"));
        var unknown = Stores.Sell("apple", await IntentAsync(a, "apple"), "chips_1m", s => s.Refunded = true);
        Assert.Equal("""{"status":"refunded","finish":true}""", Raw(await ConfirmAsync(a, unknown)));
        Assert.Equal(0, await RecordedAsync(unknown, "true"));

        // Finalizada no aparelho, a Apple desfaz o reembolso: o aviso credita sem o app.
        voided.Refunded = false;
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND_REVERSED", voided)));
        Assert.Equal(7_000, await BalanceAsync(a));
        voided.Refunded = true;
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND", voided)));
        Assert.Equal(2_000, await BalanceAsync(a));
        // E o reembolso de uma recusada já finalizada não move ficha nem vira erro.
        var refused = Stores.Sell("apple", await IntentAsync(a, "apple"), edit: s => s.Quantity = 2);
        Assert.Equal(Final, Raw(await ConfirmAsync(a, refused)));
        refused.Refunded = true;
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND", refused)));
        Assert.Equal((Final, 2_000), (Raw(await ConfirmAsync(a, refused)), await BalanceAsync(a)));
    }

    [Theory, InlineData("no_account"), InlineData("not_paid")]
    public async Task SEC_R255_01_a_doubtful_refusal_is_settled_when_apple_returns_the_money(string reason)
    {
        var p = await PlayerAsync();
        var sale = reason == "no_account" ? Stores.Sell("apple", null)
            : Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Body = b => b["offerType"] = 3);
        var rows = await _db.ScalarAsync("SELECT count(*) FROM chip_ledger");
        Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
        for (var i = 0; i < 2; i++) // o desfeito volta à dúvida, e outro reembolso a encerra de novo
        {
            sale.Refunded = true;
            Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND", sale)));
            Assert.Equal(1, await RecordedAsync(sale, $"state = 'rejected' AND reject_reason = '{reason}' AND store_refunded_at IS NOT NULL"));
            Assert.Equal(Final, Raw(await ConfirmAsync(p, sale)));
            sale.Refunded = false;
            Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND_REVERSED", sale)));
            Assert.Equal(1, await RecordedAsync(sale, "state = 'rejected' AND store_refunded_at IS NULL"));
            Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
        }
        Assert.Equal((rows, 2_000), (await _db.ScalarAsync("SELECT count(*) FROM chip_ledger"), await BalanceAsync(p)));
        Assert.Equal(1, _app.Count(4802, await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'")));
    }

    [Fact]
    public async Task IAP_40_an_apple_transaction_without_its_price_is_not_refused_and_credits_when_it_comes()
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Body = b => b.Remove("price"));
        Assert.Equal("503 PROVIDER_UNAVAILABLE", (await ConfirmAsync(p, sale)).Code());
        Assert.Equal(0, await RecordedAsync(sale, "true"));
        sale.Body = null;
        Assert.Equal("credited", Status(await ConfirmAsync(p, sale)));
        (sale.Body, sale.Refunded) = (b => b.Remove("price"), true); // o reembolso vale mesmo sem o valor
        Assert.Equal("refunded", Status(await ConfirmAsync(p, sale)));
        Assert.Equal(2_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task IAP_49_a_refusal_that_the_database_did_not_keep_never_says_finish()
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Quantity = 2);
        await fx.SuperuserAsync($"""
            CREATE FUNCTION no_commit() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''disco cheio''; END';
            CREATE CONSTRAINT TRIGGER no_commit AFTER UPDATE ON purchases DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.store_transaction_id = '{sale.Number}') EXECUTE FUNCTION no_commit();
            """);
        try
        {
            string answer;
            try { answer = Raw(await ConfirmAsync(p, sale)); }
            catch (Exception ex) { answer = ex.GetType().Name; }
            Assert.DoesNotContain("finish", answer, StringComparison.Ordinal);
            Assert.Equal(0, await RecordedAsync(sale, "true"));
        }
        finally { await fx.SuperuserAsync("DROP TRIGGER no_commit ON purchases; DROP FUNCTION no_commit()"); }
        Assert.Equal(Final, Raw(await ConfirmAsync(p, sale)));
    }

    [Fact]
    public async Task IAP_13_a_pending_payment_credits_by_itself_with_the_app_closed()
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("google", await IntentAsync(p), edit: s => s.State = "PENDING");
        Assert.Equal("pending", Status(await ConfirmAsync(p, sale)));
        Assert.Equal("chips_5k", (await p.Http.GetAsync("/api/purchases/offers", p.Access)).Body.GetProperty("pending")[0].GetProperty("sku").GetString());
        sale.State = "PURCHASED";
        await Sweep.RunOnceAsync(default);
        Assert.Equal(7_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task IAP_01_an_unknown_sku_records_nothing_and_warns_at_most_once_an_hour()
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("google", await IntentAsync(p), "chips_1m");
        for (var i = 0; i < 3; i++) Assert.Equal("503 PROVIDER_UNAVAILABLE", (await ConfirmAsync(p, sale)).Code());
        Assert.Equal(1, _app.Logs.Count(l => l.Contains(" 4802 ", StringComparison.Ordinal) && l.Contains("economy.json", StringComparison.Ordinal)));
        Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{sale.Number}'"));
        Assert.Equal(0, sale.Consumed);
    }

    [Fact]
    public async Task IAP_40_a_store_that_fails_or_refuses_our_credential_changes_nothing()
    {
        var p = await PlayerAsync();
        foreach (var store in new[] { "google", "apple" })
        {
            var sale = Stores.Sell(store, await IntentAsync(p, store));
            foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError, HttpStatusCode.BadRequest })
            {
                Stores.Intercept = r => r.RequestUri!.Host is "oauth2.googleapis.com" ? null : new HttpResponseMessage(status) { Content = new StringContent("{}") };
                Assert.Equal("503 PROVIDER_UNAVAILABLE", (await ConfirmAsync(p with { Http = p.Http }, sale)).Code());
            }
            Stores.Intercept = r => r.RequestUri!.Host is "oauth2.googleapis.com" ? null : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") };
            await _app.Services.GetRequiredService<PurchaseService>().ProcessAsync(store, sale.Proof, false, default);
            Assert.Equal(0, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{sale.Number}'"));
            Stores.Intercept = null;
            Assert.Equal(StoreVerdict.Found, (await _app.Services.GetRequiredService<PurchaseService>().ProcessAsync(store, sale.Proof, false, default)).Verdict);
        }
        Assert.Equal(12_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task IAP_47_nothing_that_could_change_the_address_reaches_the_store()
    {
        var p = await PlayerAsync();
        foreach (var bad in new[] { "a/b", "a?b", "a#b", "a%2Fb", "a:consume", ".", "..", "../orders/x", "a b", "á" })
            Assert.Equal("400 INVALID_REQUEST", (await ConfirmAsync(await PlayerAsync(), "google", bad)).Code());
        foreach (var bad in new[] { "0123", "12a", "1/2", "-1", "" }) Assert.Equal("400 INVALID_REQUEST", (await ConfirmAsync(p, "apple", bad)).Code());
        Assert.Equal(2, await CommandAsync("achar", "--loja", "apple", "--recibo", "../x"));
        // Um orderId estranho vindo da própria loja também não entra na URL.
        var odd = Stores.Sell("google", await IntentAsync(p), edit: s => s.Number = "GPA/../x");
        var calls = Stores.Calls.Count;
        Assert.Equal("503 PROVIDER_UNAVAILABLE", (await ConfirmAsync(p, odd)).Code());
        Assert.DoesNotContain(Stores.Calls.Skip(calls), c => c.Contains("/orders/", StringComparison.Ordinal));
        Assert.All(Stores.Calls, c => Assert.DoesNotContain("..", c));
    }

    [Fact]
    public async Task IAP_09_a_number_different_from_the_asked_one_is_not_accepted()
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("apple", await IntentAsync(p, "apple"));
        sale.Number = "123456"; // a Apple responde outra transação
        Assert.Equal("400 INVALID_RECEIPT", (await ConfirmAsync(p, sale)).Code());
        Assert.Equal(2_000, await BalanceAsync(p));
    }

    // ------------------------------------------------------------------ avisos

    [Fact]
    public async Task IAP_25_34_only_the_store_itself_gets_past_the_door()
    {
        var (p, google, _) = await BoughtAsync();
        google.Order = "REFUNDED"; // se algum passasse, debitaria
        var body = PurchaseStores.PushBody(google, voided: true);
        using var otherKey = RSA.Create(2048);
        var calls = Stores.Calls.Count(c => !c.Contains("certs", StringComparison.Ordinal));
        foreach (var token in new[]
        {
            null, "x.y.z", PurchaseStores.PushToken(audience: "https://outro.test"), PurchaseStores.PushToken(email: "outro@exemplo.test"), PurchaseStores.PushToken(verified: false),
            PurchaseStores.PushToken(expires: DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds()), PurchaseStores.PushToken(kid: "desconhecido"), PurchaseStores.PushToken(key: otherKey),
        }) Assert.Equal(HttpStatusCode.Unauthorized, await PushAsync(body, token));
        Assert.Equal(HttpStatusCode.NoContent, await PushAsync(PurchaseStores.PushBody(google, true, package: "tech.outro.app"), PurchaseStores.PushToken()));

        var (q, apple, _) = await BoughtAsync("apple");
        apple.Refunded = true;
        calls += Stores.Calls.Count(c => !c.Contains("certs", StringComparison.Ordinal)) - calls;
        var notice = PurchaseStores.NotificationBody("REFUND", apple);
        var good = ApplePki.Good;
        foreach (var forged in new[]
        {
            "lixo", new ApplePki().Sign(notice), new ApplePki(leafOid: "1.2.3.4").Sign(notice), good.Sign(notice, [good.Chain[0], good.Chain[1]]),
            good.Sign(notice, [.. good.Chain, good.Chain[2]]), good.Sign(notice, alg: "none"), good.Sign(PurchaseStores.NotificationBody("REFUND", apple, bundle: "tech.outro.app")),
            good.Sign(PurchaseStores.NotificationBody("REFUND", apple, appId: "1")),
            PurchaseStores.Transaction(apple), // a JWS que todo aparelho tem: mesma cadeia, mas não é aviso
            PurchaseStores.Notification("REFUND", apple)[..^4] + "AAAA",
        }) Assert.Equal(HttpStatusCode.Unauthorized, await AppleAsync(forged));
        Assert.Equal(calls, Stores.Calls.Count(c => !c.Contains("certs", StringComparison.Ordinal))); // 0 consultas à loja
        Assert.Equal((7_000, 7_000), (await BalanceAsync(p), await BalanceAsync(q)));

        Assert.Equal(HttpStatusCode.NoContent, await PushAsync(body, PurchaseStores.PushToken()));
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND", apple)));
        Assert.Equal((2_000, 2_000), (await BalanceAsync(p), await BalanceAsync(q)));
        // Só registrados.
        foreach (var type in new[] { "CONSUMPTION_REQUEST", "REFUND_DECLINED", "TEST" }) Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification(type, type == "TEST" ? null : apple)));
    }

    [Fact]
    public void IAP_34_the_chain_of_apple_rejects_each_broken_link()
    {
        var now = DateTimeOffset.UtcNow;
        System.Text.Json.Nodes.JsonObject Body(DateTimeOffset at) => new() { ["signedDate"] = at.ToUnixTimeMilliseconds(), ["x"] = 1 };
        JsonElement? Read(ApplePki pki, DateTimeOffset at) => new AppleJws(pki.Root).Read(pki.Sign(Body(at)), now, out _);
        Assert.NotNull(Read(ApplePki.Good, now));
        Assert.Null(Read(new ApplePki(leafOid: "1.2.3"), now));
        Assert.Null(Read(new ApplePki(middleOid: "1.2.3"), now));
        Assert.Null(Read(new ApplePki(middleIsCa: false), now));
        Assert.Null(Read(ApplePki.Good, now.AddMinutes(6)));
        // Folha vencida hoje, válida quando assinou: aceita, porque o histórico traz avisos antigos. E o contrário não.
        var expired = new ApplePki(leafFrom: now.AddDays(-60), leafTo: now.AddDays(-10));
        Assert.NotNull(Read(expired, now.AddDays(-20)));
        Assert.Null(Read(expired, now));
        Assert.Null(AppleJws.AppleRootG3().Read(ApplePki.Good.Sign(Body(now)), now, out _)); // a raiz de verdade não aceita a de teste
    }

    [Fact]
    public async Task IAP_24_a_notice_the_store_does_not_confirm_moves_nothing_and_asks_for_a_retry()
    {
        var (p, sale, _) = await BoughtAsync("apple");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await AppleAsync(PurchaseStores.Notification("REFUND", sale)));
        Assert.Equal(7_000, await BalanceAsync(p));
        sale.Refunded = true;
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND_REVERSED", sale))); // o "desfeito" chegou antes: vale a consulta
        Assert.Equal(2_000, await BalanceAsync(p));
        sale.Refunded = false;
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND_REVERSED", sale)));
        Assert.Equal(7_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task The_sweep_finds_refunds_without_a_notice_and_a_chargeback_the_order_does_not_show()
    {
        var (g, google, id) = await BoughtAsync();
        var (a, apple, _) = await BoughtAsync("apple");
        Stores.Voided.Add(google.Proof);              // contestação: orders.get ainda diz PROCESSED
        apple.Refunded = true;
        Stores.History.Enqueue("REFUND " + PurchaseStores.Notification("REFUND", apple));
        await Sweep.RunOnceAsync(default);
        await Sweep.RunOnceAsync(default);
        Assert.Equal((2_000, 2_000), (await BalanceAsync(g), await BalanceAsync(a)));
        await ConfirmAsync(g, google);                // o Google segue dizendo "paga": não devolve
        Assert.Equal(2_000, await BalanceAsync(g));
        Assert.Equal(1, _app.Count(4811, id));
    }

    [Theory, InlineData(40_000, 7_000, 1), InlineData(100_000, 2_000, 0)]
    public async Task IAP_44_a_prorated_refund_warns_and_a_prorated_hundred_percent_is_a_full_one(int percent, long balance, int alerts)
    {
        var (p, sale, id) = await BoughtAsync("apple");
        sale.Percent = percent;
        await ConfirmAsync(p, sale);
        await ConfirmAsync(p, sale);
        Assert.Equal((balance, alerts), (await BalanceAsync(p), _app.Count(4810, id)));
    }

    [Fact]
    public async Task IAP_42_tokens_numbers_intents_and_keys_never_reach_the_log()
    {
        var (p, google, _) = await BoughtAsync();
        var (_, apple, _) = await BoughtAsync("apple");
        await PushAsync(PurchaseStores.PushBody(google), PurchaseStores.PushToken());
        await AppleAsync(PurchaseStores.Notification("ONE_TIME_CHARGE", apple));
        await ConfirmAsync(p, "google", Stores.LeakCanary + "-inexistente");
        await Sweep.RunOnceAsync(default);
        var secrets = new[] { Stores.LeakCanary, google.Number!, apple.Number!, google.Intent!, apple.Intent!, "PRIVATE KEY", "acesso", PurchaseStores.PushAccount };
        Assert.All(_app.Logs, l => Assert.All(secrets, s => Assert.DoesNotContain(s, l)));
    }

    [Fact]
    public async Task A_store_without_configuration_sells_nothing_warns_if_it_sold_before_and_half_of_it_stops_the_boot()
    {
        await BoughtAsync("apple");
        await _app.DisposeAsync(); // instância única por banco
        var onlyGoogle = PurchaseStores.Settings().Where(s => !s.Key.StartsWith("Purchases:Apple", StringComparison.Ordinal)).ToDictionary();
        await using (var app = new PurchaseApp(fx.AppConnectionString, onlyGoogle))
        {
            var p = await app.GuestAsync();
            Assert.Equal("409 PURCHASES_DISABLED", (await OpenAsync(p, "apple")).Code());
            Assert.Equal("503 PROVIDER_UNAVAILABLE", (await ConfirmAsync(p, "apple", "123")).Code());
            Assert.Equal("200", (await OpenAsync(p)).Code());
            await app.Services.GetRequiredService<PurchaseSweepService>().RunOnceAsync(default);
            Assert.Equal(1, app.Count(4809));
        }
        onlyGoogle["Purchases:Google:PushAudience"] = "";
        await using var broken = new PurchaseApp(fx.AppConnectionString, onlyGoogle);
        var ex = Assert.ThrowsAny<Exception>(() => broken.CreateClient());
        Assert.DoesNotContain("PRIVATE", ex.ToString());
    }

    // ------------------------------------------------------------------ comandos do PO

    private readonly StringWriter _output = new();

    private Task<int> CommandAsync(params string[] args) => PurchaseCommands.RunAsync(args, _app.Services, _output);

    [Fact]
    public async Task IAP_32_the_refund_commands_from_end_to_end()
    {
        var (p, sale, id) = await BoughtAsync("apple");
        string[] by = ["--operador", "po", "--motivo", "pedido por e-mail nos 7 dias"];
        var today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)).ToString("yyyy-MM-dd");
        Assert.Equal(0, await CommandAsync("achar", "--loja", "apple", "--recibo", "PEDIDO" + sale.Proof)); // o recibo do jogador traz o número do pedido
        Assert.Contains($"Compra {id} ", _output.ToString());
        Assert.Equal(2, await CommandAsync("reembolso", "iniciar", "--id", $"{id}", "--pedido-em", today)); // sem operador e motivo
        Assert.Equal(0, await CommandAsync(["reembolso", "iniciar", "--id", $"{id}", "--pedido-em", today, .. by]));
        Assert.Equal(7_000, await BalanceAsync(p));
        Assert.Equal(0, await CommandAsync(["reembolso", "iniciar", "--id", $"{id}", "--pedido-em", today, .. by, "--confirmar"]));
        Assert.Equal(2_000, await BalanceAsync(p));
        Assert.Equal(1, await CommandAsync(["reembolso", "concluir", "--id", $"{id}", "--por", "loja", .. by, "--confirmar"])); // a loja ainda diz "paga"
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE id = {id} AND state = 'refunding'"));

        Stores.Intercept = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(3, await CommandAsync(["reembolso", "desfazer", "--id", $"{id}", .. by, "--confirmar"])); // sem resposta da loja não se devolve ficha
        Stores.Intercept = null;
        Assert.Equal(0, await CommandAsync(["reembolso", "desfazer", "--id", $"{id}", .. by, "--confirmar"]));
        Assert.Equal(7_000, await BalanceAsync(p));

        await CommandAsync(["reembolso", "iniciar", "--id", $"{id}", "--pedido-em", today, .. by, "--confirmar"]);
        sale.Refunded = true;
        Assert.Equal(0, await CommandAsync(["reembolso", "concluir", "--id", $"{id}", "--por", "loja", .. by, "--confirmar"]));
        Assert.Equal(1, await CommandAsync(["reembolso", "desfazer", "--id", $"{id}", .. by, "--confirmar"]));
        Assert.Equal(2_000, await BalanceAsync(p));
    }

    [Theory, InlineData("no_account"), InlineData("not_paid")]
    public async Task IAP_50_a_doubtful_purchase_credited_by_the_command_frees_the_pack(string reason)
    {
        string[] by = ["--operador", "po", "--motivo", "recibo e conta conferidos", "--confirmar"];
        var (p, other) = (await PlayerAsync(), await PlayerAsync());
        var sale = reason == "no_account" ? Stores.Sell("apple", null)
            : Stores.Sell("apple", await IntentAsync(p, "apple"), edit: s => s.Body = b => b["offerType"] = 3);
        Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
        var id = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'");
        Assert.Equal(0, await CommandAsync("achar", "--loja", "apple", "--recibo", "PEDIDO" + sale.Proof));
        Assert.Contains("EM DÚVIDA", _output.ToString());
        Assert.Contains("valor 4.90 BRL", _output.ToString());
        string[] credit = ["creditar", "--id", $"{id}", "--conta", p.UserId];

        Assert.Equal(2, await CommandAsync(credit)); // sem operador e motivo
        Assert.Equal(2, await CommandAsync(["creditar", "--id", $"{id}", .. by])); // sem conta
        Assert.Equal(0, await CommandAsync([.. credit, .. by[..^1]]));
        Assert.Contains("ENSAIO", _output.ToString());
        Stores.Intercept = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(3, await CommandAsync([.. credit, .. by])); // sem a Apple não se credita
        Stores.Intercept = null;
        sale.Refunded = true; // devolvida sem aviso: a consulta do comando descobre
        Assert.Equal(1, await CommandAsync([.. credit, .. by]));
        Assert.Equal((Final, 2_000), (Raw(await ConfirmAsync(p, sale)), await BalanceAsync(p)));
        sale.Refunded = false;

        Assert.Equal(0, await CommandAsync([.. credit, .. by]));
        Assert.Equal(1, await CommandAsync([.. credit, .. by])); // repetido
        Assert.Equal(7_000, await BalanceAsync(p));
        Assert.Equal("""{"status":"other_account","finish":true}""", Raw(await ConfirmAsync(other, sale)));
        var answer = await ConfirmAsync(p, sale);
        Assert.Equal(("already_credited", true), (Status(answer), answer.Body.GetProperty("finish").GetBoolean()));
        await Sweep.RunOnceAsync(default);
        Assert.Equal(7_000, await BalanceAsync(p));

        sale.Refunded = true;
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND", sale)));
        Assert.Equal((2_000, "refunded"), (await BalanceAsync(p), Status(await ConfirmAsync(p, sale))));
        Assert.DoesNotContain(_app.Logs, l => l.Contains(sale.Proof, StringComparison.Ordinal));
    }

    /// <summary>P-695: o app apresenta, a resposta dele não muda, e o PO vê quem foi e o que pesa antes de confirmar.</summary>
    [Fact]
    public async Task P_695_the_commands_show_who_presented_and_warn_before_crediting()
    {
        var (p, other) = (await PlayerAsync(), await PlayerAsync());
        var sale = Stores.Sell("apple", null);
        string[] find = ["achar", "--loja", "apple", "--recibo", "PEDIDO" + sale.Proof];
        async Task<string> SaysAsync(string[] args)
        {
            _output.GetStringBuilder().Clear();
            Assert.Equal(0, await CommandAsync(args));
            return _output.ToString();
        }
        await _app.Services.GetRequiredService<PurchaseService>().ProcessAsync("apple", sale.Proof, false, default); // aviso ou varredura
        Assert.Contains("apresentada por: nenhum app ainda", await SaysAsync(find));
        var id = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'");
        string[] Credit(string account) => ["creditar", "--id", $"{id}", "--conta", account, "--operador", "po", "--motivo", "recibo e conta conferidos"];
        Assert.Contains("ATENÇÃO: nenhum app apresentou", await SaysAsync(Credit(p.UserId)));

        Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
        Assert.Contains($"apresentada por: a conta {p.UserId} em ", await SaysAsync(find));
        Assert.DoesNotContain("ATENÇÃO", await SaysAsync(Credit(p.UserId)));
        Assert.Contains($"ATENÇÃO: quem apresentou a transação foi a conta {p.UserId}, e não a conta indicada.", await SaysAsync(Credit(other.UserId)));

        Assert.Equal(Held, Raw(await ConfirmAsync(other, sale)));
        Assert.Contains("OUTRA conta também a apresentou", await SaysAsync(find));
        sale.Percent = 40_000; // a consulta do ensaio descobre
        var text = await SaysAsync(Credit(p.UserId));
        Assert.Contains("a Apple já devolveu 40% do valor", text);
        Assert.Contains("mais de uma conta apresentou", text);
        Assert.Contains("ENSAIO", text);
        Assert.Equal((2_000, 0), (await BalanceAsync(p), _app.Count(4810, id)));

        Assert.Contains("GRAVADO", await SaysAsync([.. Credit(p.UserId), "--confirmar"]));
        Assert.Equal(7_000, await BalanceAsync(p));
        for (var i = 0; i < 2; i++) await Sweep.RunOnceAsync(default);
        Assert.Equal(1, _app.Count(4810, id));
        Assert.DoesNotContain(_app.Logs, l => l.Contains(p.UserId, StringComparison.OrdinalIgnoreCase) || l.Contains(sale.Proof, StringComparison.Ordinal));
    }

    [Fact]
    public async Task IAP_51_a_released_purchase_may_be_finished_without_chips()
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("apple", null, edit: s => s.PaidAt = DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
        var id = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'");
        string[] release = ["liberar", "--id", $"{id}", "--operador", "po", "--motivo", "jogador não respondeu"];
        Assert.Equal(2, await CommandAsync("liberar", "--id", $"{id}"));
        Assert.Equal(0, await CommandAsync(release));
        Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
        Assert.Equal(0, await CommandAsync([.. release, "--confirmar"]));
        Assert.Equal(1, await CommandAsync([.. release, "--confirmar"]));
        Assert.Equal((Final, 2_000), (Raw(await ConfirmAsync(p, sale)), await BalanceAsync(p)));
        var google = Stores.Sell("google", null);
        Assert.Equal(Held, Raw(await ConfirmAsync(p, google)));
        var other = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{google.Number}'");
        Assert.Equal(1, await CommandAsync("creditar", "--id", $"{other}", "--conta", p.UserId, "--operador", "po", "--motivo", "não vale no Google", "--confirmar"));
        Assert.Contains("só vale para a Apple", _output.ToString());
        // Pagamento bem anterior à conta: credita, mas avisa.
        var old = Stores.Sell("apple", null, edit: s => s.PaidAt = DateTimeOffset.UtcNow.AddDays(-2));
        await ConfirmAsync(p, old);
        Assert.DoesNotContain("ATENÇÃO", _output.ToString());
        Assert.Equal(0, await CommandAsync("creditar", "--id", $"{await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{old.Number}'")}", "--conta", p.UserId, "--operador", "po", "--motivo", "aparelho restaurado, conferido"));
        Assert.Contains("ATENÇÃO", _output.ToString());
    }

    /// <summary>P-661: devolvida antes do crédito e sem conta; a Apple desfaz, e o PO credita quem pagou.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task IAP_54_a_returned_purchase_without_account_that_is_paid_again_is_credited_by_the_command(bool notice)
    {
        var p = await PlayerAsync();
        var sale = Stores.Sell("apple", null, edit: s => s.Refunded = true);
        Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND", sale)));
        var id = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'");
        string[] credit = ["creditar", "--id", $"{id}", "--conta", p.UserId, "--operador", "po", "--motivo", "recibo e conta conferidos"];
        Assert.Equal(1, await CommandAsync([.. credit, "--confirmar"]));
        Assert.Contains("a loja já devolveu o dinheiro", _output.ToString());
        Assert.Equal(1, await RecordedAsync(sale, "state = 'voided'"));

        sale.Refunded = false;
        if (notice)
        {
            for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.NoContent, await AppleAsync(PurchaseStores.Notification("REFUND_REVERSED", sale)));
            Assert.Equal(1, _app.Count(4802, id));
            Assert.Equal(Held, Raw(await ConfirmAsync(p, sale)));
            Assert.Equal(0, await CommandAsync("achar", "--loja", "apple", "--recibo", sale.Proof));
            Assert.Contains("EM DÚVIDA", _output.ToString());
        }
        Stores.Intercept = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(3, await CommandAsync([.. credit, "--confirmar"]));
        Stores.Intercept = null;
        Assert.Equal(0, await CommandAsync(credit)); // sem aviso, a consulta do próprio comando descobre
        Assert.Equal(2_000, await BalanceAsync(p));
        Assert.Equal((0, 1), (await CommandAsync([.. credit, "--confirmar"]), await CommandAsync([.. credit, "--confirmar"])));
        await Sweep.RunOnceAsync(default);
        Assert.Equal((7_000, "already_credited"), (await BalanceAsync(p), Status(await ConfirmAsync(p, sale))));
    }

    /// <summary>P-662: o PO creditou a conta errada, que já gastou parte, e troca pelo mesmo comando.</summary>
    [Fact]
    public async Task IAP_55_a_credit_on_the_wrong_account_is_moved_by_the_command()
    {
        var (wrong, right) = (await PlayerAsync(), await PlayerAsync());
        var sale = Stores.Sell("apple", null, edit: s => s.PaidAt = DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(Held, Raw(await ConfirmAsync(right, sale)));
        var id = await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'");
        string[] by = ["--operador", "po", "--motivo", "conta trocada no comando anterior"];
        async Task<(int Exit, string Text)> RunAsync(params string[] args)
        {
            _output.GetStringBuilder().Clear();
            return (await CommandAsync([.. args, .. by]), _output.ToString());
        }
        string[] swap = ["creditar", "--id", $"{id}", "--conta", right.UserId, "--trocar-de", wrong.UserId];
        var early = await RunAsync([.. swap, "--confirmar"]);
        Assert.Equal(1, early.Exit);
        Assert.Contains("sem --trocar-de", early.Text);
        Assert.Equal(0, (await RunAsync("creditar", "--id", $"{id}", "--conta", wrong.UserId, "--confirmar")).Exit);
        Assert.Equal((7_000, """{"status":"other_account","finish":true}"""), (await BalanceAsync(wrong), Raw(await ConfirmAsync(right, sale))));
        await _db.SetBalanceAsync(wrong.UserId, 1_200);

        Assert.Equal(2, (await RunAsync("creditar", "--id", $"{id}", "--conta", right.UserId, "--trocar-de", right.UserId)).Exit);
        Assert.Equal(2, (await RunAsync("creditar", "--id", $"{id}", "--conta", right.UserId, "--trocar-de", "x")).Exit);
        Stores.Intercept = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(3, (await RunAsync([.. swap, "--confirmar"])).Exit); // sem a Apple não se troca
        Stores.Intercept = null;
        var flags = await _db.ScalarAsync("SELECT count(*) FROM security_flags");
        var rehearsal = await RunAsync(swap);
        Assert.Equal(0, rehearsal.Exit);
        foreach (var text in new[] { "ENSAIO", $"saem 1200 fichas da conta {wrong.UserId}, que fica devendo 3800", $"Crédito: 5000 fichas na conta {right.UserId}" }) Assert.Contains(text, rehearsal.Text);
        Assert.Equal((1_200, 2_000, flags), (await BalanceAsync(wrong), await BalanceAsync(right), await _db.ScalarAsync("SELECT count(*) FROM security_flags")));

        Assert.Equal(0, (await RunAsync([.. swap, "--confirmar"])).Exit);
        Assert.Equal(1, (await RunAsync([.. swap, "--confirmar"])).Exit); // repetido
        for (var i = 0; i < 2; i++) await Sweep.RunOnceAsync(default);
        Assert.Equal((0, 7_000), (await BalanceAsync(wrong), await BalanceAsync(right)));
        var wallet = await wrong.Http.GetAsync("/api/wallet", wrong.Access);
        Assert.Equal(3_800, wallet.Body.GetProperty("chipDebt").GetInt64());
        var blocked = await OpenAsync(wrong, "apple"); // P-789: a dívida veio de troca de conta, não de reembolso
        Assert.Equal(("409 CHIP_DEBT", "Sua conta tem uma dívida de fichas."), (blocked.Code(), blocked.Body.GetProperty("error").GetProperty("message").GetString()));
        Assert.Equal(("already_credited", "other_account"), (Status(await ConfirmAsync(right, sale)), Status(await ConfirmAsync(wrong, sale))));
        Assert.Equal(0, await CommandAsync("achar", "--loja", "apple", "--recibo", sale.Proof));
        Assert.Contains($"saiu de {wrong.UserId}", _output.ToString());

        // Devolvida sem aviso: a consulta do comando descobre, retira de quem recebeu e recusa a troca.
        sale.Refunded = true;
        var refused = await RunAsync("creditar", "--id", $"{id}", "--conta", wrong.UserId, "--trocar-de", right.UserId, "--confirmar");
        Assert.Equal(1, refused.Exit);
        Assert.Contains("a loja já devolveu", refused.Text);
        Assert.Equal((0, 2_000), (await BalanceAsync(wrong), await BalanceAsync(right)));
        Assert.DoesNotContain(_app.Logs, l => l.Contains(sale.Proof, StringComparison.Ordinal) || l.Contains(wrong.UserId, StringComparison.OrdinalIgnoreCase));

        // Compra do app: recusa.
        var (buyer, _, bought) = await BoughtAsync("apple");
        var own = await RunAsync("creditar", "--id", $"{bought}", "--conta", right.UserId, "--trocar-de", buyer.UserId, "--confirmar");
        Assert.Equal(1, own.Exit);
        Assert.Contains("ficha de quem comprou não muda de conta", own.Text);
        Assert.Equal(7_000, await BalanceAsync(buyer));
    }

    /// <summary>O binário de verdade, com a api no ar: não pede a trava de instância, não abre porta e deixa o alerta para a api escrever.</summary>
    [Fact]
    public async Task The_command_runs_as_its_own_process_beside_the_api()
    {
        await PlayerAsync(); // a api está de pé e segura a trava
        async Task<(int Exit, string Text)> ProcessAsync(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in (string[])[typeof(PurchaseCommands).Assembly.Location, "compra", .. args]) start.ArgumentList.Add(arg);
            start.Environment["ConnectionStrings__Limiar"] = fx.AppConnectionString;
            using var p = System.Diagnostics.Process.Start(start)!;
            var text = await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            return (p.ExitCode, text);
        }
        var off = await ProcessAsync("venda", "desligar", "--operador", "po", "--motivo", "teste do processo separado", "--confirmar");
        Assert.True(off.Exit == 0 && off.Text.Contains("DESLIGADA", StringComparison.Ordinal), off.Text);
        Assert.Equal(0, await _db.ScalarAsync("SELECT sales_enabled::int FROM purchase_settings"));
        Assert.Equal(2, (await ProcessAsync("venda", "desligar")).Exit);
        Assert.Equal(1, (await ProcessAsync("achar", "--loja", "google", "--recibo", "GPA.nada")).Exit);
    }

    [Fact]
    public async Task Recheck_after_a_restore_finds_what_the_store_refunded()
    {
        var (p, sale, _) = await BoughtAsync();
        sale.Order = "REFUNDED";
        await CommandAsync("conferir", "--dias", "90");
        Assert.Contains("a loja diz reembolsada; fichas retiradas", _output.ToString());
        Assert.Equal(2_000, await BalanceAsync(p));
        Assert.Equal(2, await CommandAsync("conferir", "--dias", "91"));
        Assert.Equal(2, await CommandAsync("apagar", "tudo"));
    }

    // ------------------------------------------------------------------ repasse

    [Fact]
    public async Task IAP_23_a_refund_finds_who_received_the_chips_even_after_seven_days()
    {
        var (a, sale, id) = await BoughtAsync();
        var b = await PlayerAsync();
        Assert.Equal(1, await TransferTests.InsertHandAsync(_db, DateTimeOffset.UtcNow.AddMinutes(1), (a.UserId, 5_200, 0), (b.UserId, 5_200, 10_400)));
        sale.Order = "REFUNDED";
        await ConfirmAsync(a, sale);
        await Sweep.RunOnceAsync(default);
        Assert.Equal(1, _app.Count(4807, id));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'purchase_transfer_suspect' AND user_id = '{a.UserId}' AND details->>'from' = '{a.UserId}' AND details->>'to' = '{b.UserId}' AND (details->>'net')::int = 5200"));
    }
}

/// <summary>O cálculo do <c>purchase_transfer_suspect</c> (02 §8.7).</summary>
public sealed class TransferTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static HandNets Hand(long bots, params (Guid User, long Net)[] nets) => new(Guid.NewGuid(), nets.ToDictionary(n => n.User, n => n.Net), bots);

    [Fact]
    public void IAP_23_the_example_of_the_spec_flags_at_53_percent_and_not_at_47()
    {
        var hands = new List<HandNets> { Hand(0, (A, -6_000), (B, 4_000), (C, 2_000)), Hand(0, (A, -5_000), (B, 5_000)), Hand(0, (B, -1_000), (A, 1_000)) };
        Assert.Equal(8_000, TransferSuspect.NetTo(A, hands)[B]);
        var flag = Assert.Single(TransferSuspect.Evaluate(A, 15_000, hands));
        Assert.Equal(B, flag.Details["to"]);
        hands.Add(Hand(0, (B, -1_000), (A, 1_000)));
        Assert.Empty(TransferSuspect.Evaluate(A, 15_000, hands)); // 7.000 = 47%
        Assert.Empty(TransferSuspect.Evaluate(A, 5_000, [Hand(0, (A, -4_999), (B, 4_999))])); // menos de 5.000
    }

    [Fact]
    public void IAP_23_bots_share_the_gain_and_are_never_the_suspect()
    {
        var hands = new[] { Hand(8_000, (A, -10_000), (B, 2_000)) };
        Assert.Equal(2_000, TransferSuspect.NetTo(A, hands)[B]);
        Assert.Empty(TransferSuspect.Evaluate(A, 5_000, hands));
    }

    /// <summary>Uma mão no formato do <c>HandHistorySink</c>: cada assento põe <c>In</c> e recebe <c>Out</c>.</summary>
    internal static Task<int> InsertHandAsync(PgDatabase db, DateTimeOffset at, params (string User, long In, long Out)[] seats)
    {
        var summary = JsonSerializer.Serialize(new
        {
            seats = seats.Select((s, i) => new { seat = i, userId = s.User, bot = false }),
            events = new object[]
            {
                new { type = "AntesPosted", version = 1, data = new { posted = seats.Select((s, i) => new { seat = i, amount = 100, allIn = false }) } },
                new { type = "BetPlaced", version = 2, data = new { seat = 0, action = "Bet", chipsAdded = seats[0].In, currentBet = 1 } },
                new { type = "BetPlaced", version = 3, data = new { seat = 1, action = "Call", chipsAdded = seats[1].In - 100, currentBet = 1 } },
                new { type = "BettingRoundEnded", version = 4, data = new { round = 1, uncalledReturned = new[] { new { seat = 0, amount = 100 } } } },
                new { type = "PotsAwarded", version = 5, data = new { byForfeit = false, pots = new[] { new { winners = seats.Select((s, i) => new { seat = i, amount = s.Out }).Where(w => w.amount > 0) } } } },
            },
        });
        return db.ExecAsync($"INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary) VALUES (gen_random_uuid(), 'T', 'mid', 1, 21, '{at:O}', '{at:O}', '{summary}')");
    }
}
