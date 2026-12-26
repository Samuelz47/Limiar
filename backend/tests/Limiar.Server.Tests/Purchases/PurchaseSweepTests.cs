using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Purchases;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Purchases;

/// <summary>Uma falha isolada não para a varredura nem os avisos (achados SEC-R246 do Security).</summary>
public sealed class PurchaseSweepTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>, IAsyncLifetime
{
    private readonly PurchaseApp _app = new(fx.AppConnectionString);
    private readonly PgDatabase _db = new(fx.AppConnectionString);
    private readonly Clock _clock = new();
    private PurchaseStores Stores => _app.Stores;
    private PurchaseService Service => _app.Services.GetRequiredService<PurchaseService>();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    private PurchaseSweepService NewSweep() => new(Service, _app.Services.GetRequiredService<PgPurchaseStore>(), new PurchaseSweepOptions(), _clock,
        _app.Services.GetRequiredService<ILogger<PurchaseSweepService>>());

    private Task<long> BalanceAsync(Phone p) => _db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{p.UserId}'");
    private Task<long> CountAsync(FakeSale s, string where = "true") => _db.ScalarAsync($"SELECT count(*) FROM purchases WHERE store_transaction_id = '{s.Number}' AND {where}");

    private async Task<string> IntentAsync(Phone p, string store, string sku = "chips_5k") =>
        (await p.Http.PostAsync("/api/purchases/intents", new { store, sku, ageCleared = true }, p.Access)).Body.GetProperty("intentId").GetString()!;

    private static async Task<string> ConfirmAsync(Phone p, FakeSale s)
    {
        var r = await p.Http.PostAsync("/api/purchases/confirm", s.Store == "google" ? new { store = s.Store, purchaseToken = s.Proof } : (object)new { store = s.Store, transactionId = s.Proof }, p.Access);
        return r.Status == HttpStatusCode.OK ? r.Body.GetProperty("status").GetString()! : r.Code();
    }

    private async Task<(Phone Player, FakeSale Sale, long Id)> BoughtAsync(string sku = "chips_5k")
    {
        var p = await _app.GuestAsync();
        var sale = Stores.Sell("google", await IntentAsync(p, "google", sku), sku);
        Assert.Equal("credited", await ConfirmAsync(p, sale));
        return (p, sale, await _db.ScalarAsync($"SELECT id FROM purchases WHERE store_transaction_id = '{sale.Number}'"));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>Troca só a resposta do pedido desta compra.</summary>
    private void AnswerOrder(FakeSale s, string body) =>
        Stores.Intercept = r => r.RequestUri!.AbsolutePath.EndsWith("/orders/" + s.Number, StringComparison.Ordinal) ? Json(body) : null;

    [Fact]
    public async Task SEC_R246_01_one_bad_purchase_stops_neither_the_others_nor_their_alerts_and_the_store_is_reported()
    {
        var first = await BoughtAsync("chips_80k");
        var bad = await BoughtAsync();
        var last = await BoughtAsync("chips_80k");
        foreach (var good in new[] { first, last }) await _db.SetBalanceAsync(good.Player.UserId, 0); // gastou: dívida grande, alerta 4804
        await fx.SuperuserAsync($"""
            UPDATE purchases SET alerts_due = {(int)PurchaseAlerts.PartialRefund} WHERE id = {bad.Id};
            CREATE FUNCTION quebra() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''linha ruim''; END';
            CREATE TRIGGER quebra BEFORE UPDATE ON purchases FOR EACH ROW WHEN (OLD.id = {bad.Id}) EXECUTE FUNCTION quebra();
            """);
        try
        {
            foreach (var s in new[] { first, bad, last }) Stores.Voided.Add(s.Sale.Proof);
            var sweep = NewSweep();
            await sweep.RunOnceAsync(default);
            foreach (var good in new[] { first, last })
            {
                Assert.Equal(1, await CountAsync(good.Sale, "state = 'refunded'"));
                Assert.Equal(1, _app.Count(4804, good.Id));
            }
            Assert.Equal(1, await CountAsync(bad.Sale, "state = 'credited'"));
            Assert.Equal(0, _app.Count(4809));

            // Sem o alerta preso, só a loja da compra que falha segue incompleta.
            await fx.SuperuserAsync($"ALTER TABLE purchases DISABLE TRIGGER quebra; UPDATE purchases SET alerts_sent = alerts_due WHERE id = {bad.Id}; ALTER TABLE purchases ENABLE TRIGGER quebra");
            foreach (var hours in new[] { 2, 25 })
            {
                _clock.Now = _clock.Now.AddHours(hours);
                await sweep.RunOnceAsync(default);
            }
            Assert.Contains("google", Assert.Single(_app.Logs, l => l.Contains(" 4809 ", StringComparison.Ordinal)));
        }
        finally { await fx.SuperuserAsync("DROP TRIGGER quebra ON purchases; DROP FUNCTION quebra()"); }
    }

    [Fact]
    public async Task SEC_R246_01_the_late_alert_does_not_need_the_database()
    {
        var sweep = new PurchaseSweepService(Service, new PgPurchaseStore(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Database=x;Timeout=1")),
            new PurchaseSweepOptions(), _clock, _app.Services.GetRequiredService<ILogger<PurchaseSweepService>>());
        await sweep.RunOnceAsync(default);
        _clock.Now = _clock.Now.AddHours(25);
        await sweep.RunOnceAsync(default);
        Assert.Equal(2, _app.Count(4809)); // uma por loja
    }

    [Fact]
    public async Task SEC_R246_01_alerts_that_cannot_be_written_also_leave_the_sweep_incomplete()
    {
        var (_, _, id) = await BoughtAsync();
        await fx.SuperuserAsync($"""
            UPDATE purchases SET alerts_due = {(int)PurchaseAlerts.PartialRefund} WHERE id = {id};
            CREATE FUNCTION quebra() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''linha ruim''; END';
            CREATE TRIGGER quebra BEFORE UPDATE OF alerts_sent ON purchases FOR EACH ROW WHEN (OLD.id = {id}) EXECUTE FUNCTION quebra();
            """);
        try
        {
            var sweep = NewSweep();
            for (var i = 0; i < 2; i++)
            {
                await sweep.RunOnceAsync(default);
                _clock.Now = _clock.Now.AddHours(13);
            }
            Assert.Equal(0, _app.Count(4809)); // completa às 0 h; às 13 h, ainda no prazo
            await sweep.RunOnceAsync(default);
            Assert.Equal(2, _app.Count(4809));
        }
        finally { await fx.SuperuserAsync("DROP TRIGGER quebra ON purchases; DROP FUNCTION quebra()"); }
    }

    [Theory]
    [InlineData("""{"state":"PROCESSED","total":{"currencyCode":"BRL","units":"99999999999999"}}""")]
    [InlineData("""{"state":"PROCESSED","total":{"currencyCode":"BRL"}}""")]
    [InlineData("""{"state":"PROCESSED"}""")]
    public async Task SEC_R246_01_03_an_order_without_a_usable_total_credits_nothing_but_a_voided_one_is_still_taken_back(string order)
    {
        var p = await _app.GuestAsync();
        var sale = Stores.Sell("google", await IntentAsync(p, "google"));
        AnswerOrder(sale, order);
        Assert.Equal("503 PROVIDER_UNAVAILABLE", await ConfirmAsync(p, sale));
        Assert.Equal((0, 2_000), (await CountAsync(sale), await BalanceAsync(p)));
        Stores.Intercept = null;
        Assert.Equal("credited", await ConfirmAsync(p, sale));
        AnswerOrder(sale, order);
        Stores.Voided.Add(sale.Proof);
        await NewSweep().RunOnceAsync(default);
        Assert.Equal((1, 2_000), (await CountAsync(sale, "state = 'refunded'"), await BalanceAsync(p)));
    }

    [Fact]
    public async Task SEC_R246_03_a_free_order_is_refused_and_a_huge_quantity_is_not_one()
    {
        var p = await _app.GuestAsync();
        var free = Stores.Sell("google", await IntentAsync(p, "google"), edit: s => s.Price = 0);
        Assert.Equal("rejected", await ConfirmAsync(p, free));
        Assert.Equal((1, 0, 2_000), (await CountAsync(free, "reject_reason = 'not_paid'"), free.Consumed, await BalanceAsync(p)));

        var many = Stores.Sell("google", await IntentAsync(p, "google"));
        Stores.Intercept = r => r.RequestUri!.AbsolutePath.EndsWith(many.Proof, StringComparison.Ordinal)
            ? Json(JsonSerializer.Serialize(new
            {
                productLineItem = new[] { new { productId = many.Sku, productOfferDetails = new { quantity = 4_294_967_297 } } },
                purchaseStateContext = new { purchaseState = "PURCHASED" }, orderId = many.Number, obfuscatedExternalAccountId = many.Intent,
            })) : null;
        Assert.Equal("rejected", await ConfirmAsync(p, many));
        Assert.Equal((1, 2_000), (await CountAsync(many, "reject_reason = 'quantity'"), await BalanceAsync(p)));
    }

    [Fact]
    public async Task SEC_R255_04_a_paid_apple_purchase_without_its_price_warns_once_an_hour_and_shows_no_id()
    {
        var p = await _app.GuestAsync();
        var sales = new[] { "chips_5k", "chips_15k" }.Select(sku => Stores.Sell("apple", null, sku, s => s.Body = b => b.Remove("price"))).ToList();
        var s = _app.Services;
        var service = new PurchaseService(s.GetRequiredService<PgPurchaseStore>(), s.GetServices<IStorePurchaseClient>(), s.GetRequiredService<Limiar.Server.Config.EconomyConfig>(),
            s.GetRequiredService<TransferSuspect>(), s.GetRequiredService<Limiar.Server.Security.Jobs.PgSecurityJobStore>(), _clock, s.GetRequiredService<ILogger<PurchaseService>>());
        List<string> Alerts() => [.. _app.Logs.Where(l => l.Contains(" 4802 ", StringComparison.Ordinal))];
        async Task QueryAllAsync() =>
            Assert.All(await Task.WhenAll(sales.Concat(sales).Select(x => service.ProcessAsync("apple", x.Proof, false, default))), r => Assert.Equal(StoreVerdict.Unavailable, r.Verdict));

        await QueryAllAsync();
        _clock.Now = _clock.Now.AddMinutes(59);
        await QueryAllAsync();
        Assert.StartsWith("Critical 4802 ALERTA COMPRA: compra paga na loja apple sem o valor; nada foi gravado", Assert.Single(Alerts()));
        _clock.Now = _clock.Now.AddMinutes(1);
        await QueryAllAsync();
        Assert.Equal(2, Alerts().Count);
        Assert.All(Alerts(), l => Assert.All(sales, x => Assert.DoesNotContain(x.Proof, l)));
        foreach (var x in sales) Assert.Equal(0, await CountAsync(x));

        sales.ForEach(x => x.Refunded = true); // devolvida: nada a avisar
        _clock.Now = _clock.Now.AddHours(2);
        foreach (var x in sales) await service.ProcessAsync("apple", x.Proof, false, default);
        Assert.Equal(2, Alerts().Count);
        Assert.Equal(2_000, await BalanceAsync(p));
    }

    [Fact]
    public async Task SEC_R246_05_the_long_window_of_apple_is_kept_until_a_sweep_completes()
    {
        var days = new List<double>();
        var fail = true;
        Stores.Intercept = r =>
        {
            if (!r.RequestUri!.AbsolutePath.EndsWith("/notifications/history", StringComparison.Ordinal)) return null;
            var body = JsonDocument.Parse(r.Content!.ReadAsStringAsync().Result).RootElement;
            if (body.GetProperty("notificationType").GetString() != "ONE_TIME_CHARGE") return null;
            days.Add(Math.Round((_clock.Now - DateTimeOffset.FromUnixTimeMilliseconds(body.GetProperty("startDate").GetInt64())).TotalDays));
            return fail ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        };
        var sweep = NewSweep();
        async Task RoundAsync(double hours)
        {
            await sweep.RunOnceAsync(default);
            _clock.Now = _clock.Now.AddHours(hours);
        }
        await RoundAsync(1);
        await RoundAsync(1);
        fail = false;
        await RoundAsync(1);
        fail = true;
        await RoundAsync(96); // quatro dias fora: a janela cresce o que ficou sem ler
        await RoundAsync(1);
        Assert.Equal([30, 30, 30, 3, 7], days);
    }

    [Fact]
    public async Task SEC_R246_06_a_refunded_unknown_pack_is_done_and_raises_no_false_alarm()
    {
        var sale = Stores.Sell("google", null, "chips_antigo");
        Stores.Voided.Add(sale.Proof);
        var sweep = NewSweep();
        for (var i = 0; i < 3; i++)
        {
            await sweep.RunOnceAsync(default);
            _clock.Now = _clock.Now.AddHours(25);
        }
        Assert.Equal((0, 0, 0), (_app.Count(4809), _app.Count(4802), await CountAsync(sale)));
    }

    [Fact]
    public async Task A_pending_payment_the_store_forgot_is_released_after_a_week_and_still_credits_if_it_is_paid()
    {
        var p = await _app.GuestAsync();
        var sale = Stores.Sell("google", await IntentAsync(p, "google"), edit: s => s.State = "PENDING");
        Assert.Equal("pending", await ConfirmAsync(p, sale));
        var where = $"SELECT count(*) FROM purchases WHERE user_id = '{p.UserId}' AND state = ";
        Stores.Sales.TryRemove(sale.Proof, out _);
        var sweep = NewSweep();
        _clock.Now = _clock.Now.AddDays(6);
        await sweep.RunOnceAsync(default);
        Assert.Equal(1, await _db.ScalarAsync(where + "'pending'"));
        _clock.Now = _clock.Now.AddDays(2);
        await sweep.RunOnceAsync(default);
        Assert.Equal(1, await _db.ScalarAsync(where + "'canceled'"));
        sale.State = "PURCHASED";
        Stores.Sales[sale.Proof] = sale;
        Assert.Equal("credited", await ConfirmAsync(p, sale));
        Assert.Equal(7_000, await BalanceAsync(p));
    }

    /// <summary>Kestrel de verdade: 40 conexões anônimas mandando o corpo aos poucos, nas duas rotas.</summary>
    [Fact]
    public async Task SEC_R246_02_slow_bodies_take_no_slot_from_the_real_notices()
    {
        _app.UseKestrel(0);
        _app.StartServer();
        using var http = _app.CreateClient();
        var p = await _app.GuestAsync();
        var google = Stores.Sell("google", await IntentAsync(p, "google"));
        var apple = Stores.Sell("apple", await IntentAsync(p, "apple"));
        using var stop = new CancellationTokenSource();
        var slow = Enumerable.Range(0, 40).Select(async i =>
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", http.BaseAddress!.Port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"POST /api/stores/{(i % 2 == 0 ? "apple" : "google")}/notifications HTTP/1.1\r\nHost: x\r\nContent-Type: application/json\r\nContent-Length: 60000\r\n\r\n"));
            var drip = Task.Run(async () =>
            {
                try { while (!stop.IsCancellationRequested) { await stream.WriteAsync(new byte[60]); await Task.Delay(200); } }
                catch (IOException) { }
            });
            var answer = new byte[64];
            var n = await stream.ReadAsync(answer).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            await stop.CancelAsync();
            await drip;
            return Encoding.ASCII.GetString(answer, 0, n);
        }).ToList();
        await Task.Delay(1_000);
        using var push = new HttpRequestMessage(HttpMethod.Post, "/api/stores/google/notifications") { Content = JsonContent.Create(PurchaseStores.PushBody(google)) };
        push.Headers.Authorization = new AuthenticationHeaderValue("Bearer", PurchaseStores.PushToken());
        Assert.Equal(HttpStatusCode.NoContent, (await http.SendAsync(push)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/stores/apple/notifications", new { signedPayload = PurchaseStores.Notification("ONE_TIME_CHARGE", apple) })).StatusCode);
        Assert.Equal(12_000, await BalanceAsync(p));
        Assert.DoesNotContain(slow, t => t.IsCompleted); // ainda pendurados enquanto os de verdade passaram
        Assert.All(await Task.WhenAll(slow), a => Assert.StartsWith("HTTP/1.1 503", a));
    }
}
