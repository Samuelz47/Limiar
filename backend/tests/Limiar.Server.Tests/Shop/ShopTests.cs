using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Shop;

/// <summary>M4-T9 no banco real (02 §4, 03 §3.7): catálogo, compra atômica, LED-01, ALREADY_OWNED sem débito, equipar.</summary>
[Collection("pg")]
public sealed class ShopStoreTests(PgContainerFixture fx)
{
    private static Guid G(string id) => Guid.Parse(id);

    private static async Task<(PgDatabase Db, PgShopStore Shop, Guid User)> SetupAsync(PgContainerFixture fx, long balance)
    {
        var db = await fx.CreateAsync();
        var user = G(await db.NewUserAsync(balance));
        return (db, new PgShopStore(db.DataSource), user);
    }

    [Fact]
    public async Task Seed_has_the_20_items_and_the_free_ones_are_owned_lazily()
    {
        var (db, shop, user) = await SetupAsync(fx, 0);
        await using var _ = db;
        var catalog = await shop.GetCatalogAsync(user);
        Assert.NotNull(catalog);
        Assert.Equal(20, catalog.Count);
        Assert.DoesNotContain(catalog, i => i.Sku is "avatar_dragon" or "avatar_phoenix"); // fora de venda (D-300)
        Assert.Equal((2_500L, 6_000L), (catalog.Single(i => i.Sku == "theme_jade").Price, catalog.Single(i => i.Sku == "theme_spring").Price));
        Assert.Equal(catalog.Select(i => i.Price).Order(), catalog.Select(i => i.Price)); // a loja lista por preço (02 §4)
        Assert.Equal(["avatar_fox", "avatar_owl", "back_plain", "theme_graphite"], catalog.Where(i => i.Owned).Select(i => i.Sku).Order());
        Assert.All(catalog.Where(i => i.Price == 0), i => Assert.True(i.Owned));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{user}'"));
    }

    [Fact]
    public async Task Purchase_debits_once_through_the_ledger_and_replay_with_the_same_key_does_not_debit_again()
    {
        var (db, shop, user) = await SetupAsync(fx, 10_000);
        await using var _ = db;
        var key = Guid.NewGuid();
        var r = await shop.PurchaseAsync(user, "back_waves", key);
        Assert.Equal((PurchaseStatus.Purchased, 7_500L, false), (r.Status, r.Balance, r.Replayed));
        var again = await shop.PurchaseAsync(user, "back_waves", key);
        Assert.Equal((PurchaseStatus.Purchased, true), (again.Status, again.Replayed));
        Assert.Equal(7_500, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"));
        Assert.Equal(-2_500, await db.ScalarAsync($"SELECT delta FROM chip_ledger WHERE user_id = '{user}' AND reason = 'shop_purchase'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{user}' AND reason = 'shop_purchase'"));

        // mesma chave, outro item: conflito, sem efeito
        Assert.Equal(PurchaseStatus.KeyConflict, (await shop.PurchaseAsync(user, "back_diamonds", key)).Status);
        Assert.Equal(7_500, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"));
    }

    [Fact]
    public async Task Already_owned_does_not_debit_and_unknown_or_poor_is_refused()
    {
        var (db, shop, user) = await SetupAsync(fx, 3_000);
        await using var _ = db;
        Assert.Equal(PurchaseStatus.Purchased, (await shop.PurchaseAsync(user, "back_diamonds", Guid.NewGuid())).Status);
        var dup = await shop.PurchaseAsync(user, "back_diamonds", Guid.NewGuid());
        Assert.Equal((PurchaseStatus.AlreadyOwned, 500L), (dup.Status, dup.Balance));
        Assert.Equal(PurchaseStatus.AlreadyOwned, (await shop.PurchaseAsync(user, "avatar_owl", Guid.NewGuid())).Status); // grátis já é seu
        Assert.Equal(PurchaseStatus.InsufficientBalance, (await shop.PurchaseAsync(user, "back_waves", Guid.NewGuid())).Status);
        Assert.Equal(PurchaseStatus.UnknownItem, (await shop.PurchaseAsync(user, "nope", Guid.NewGuid())).Status);
        Assert.Equal(500, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{user}' AND reason = 'shop_purchase'"));
    }

    [Fact]
    public async Task LED_01_two_simultaneous_purchases_with_balance_for_one_give_one_success_and_one_402()
    {
        var (db, shop, user) = await SetupAsync(fx, 3_000);
        await using var _ = db;
        var results = await Task.WhenAll(
            shop.PurchaseAsync(user, "back_diamonds", Guid.NewGuid()),
            shop.PurchaseAsync(user, "back_waves", Guid.NewGuid()));
        Assert.Equal(1, results.Count(r => r.Status == PurchaseStatus.Purchased));
        Assert.Equal(1, results.Count(r => r.Status == PurchaseStatus.InsufficientBalance));
        Assert.Equal(500, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"));
    }

    [Fact]
    public async Task Same_item_with_two_keys_at_once_buys_it_once()
    {
        var (db, shop, user) = await SetupAsync(fx, 10_000);
        await using var _ = db;
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => shop.PurchaseAsync(user, "avatar_wolf", Guid.NewGuid())));
        Assert.Equal(1, results.Count(r => r.Status == PurchaseStatus.Purchased));
        Assert.Equal(4, results.Count(r => r.Status == PurchaseStatus.AlreadyOwned));
        Assert.Equal(4_000, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"));
    }

    [Fact]
    public async Task Equip_requires_ownership_and_the_right_type()
    {
        var (db, shop, user) = await SetupAsync(fx, 3_000);
        await using var _ = db;
        Assert.Equal(EquipStatus.NotOwned, await shop.EquipAsync(user, "card_back", "back_waves"));
        Assert.Equal(EquipStatus.WrongType, await shop.EquipAsync(user, "avatar", "back_plain"));
        Assert.Equal(EquipStatus.UnknownItem, await shop.EquipAsync(user, "avatar", "nope"));
        await shop.PurchaseAsync(user, "back_waves", Guid.NewGuid());
        Assert.Equal(EquipStatus.Equipped, await shop.EquipAsync(user, "card_back", "back_waves"));
        Assert.Equal(EquipStatus.Equipped, await shop.EquipAsync(user, "avatar", "avatar_owl"));
        Assert.Equal(1, await db.ScalarAsync($"""
            SELECT count(*) FROM user_equipped e JOIN cosmetics b ON b.id = e.card_back_id JOIN cosmetics a ON a.id = e.avatar_id
             WHERE e.user_id = '{user}' AND b.sku = 'back_waves' AND a.sku = 'avatar_owl'
            """));
    }

    [Fact]
    public async Task Equipped_reads_without_writing_and_an_account_without_a_row_has_the_free_defaults()
    {
        var (db, shop, user) = await SetupAsync(fx, 0);
        await using var _ = db;
        var equipped = await shop.GetEquippedAsync(user);
        Assert.Equal(
            new Dictionary<string, string> { ["table_theme"] = "theme_graphite", ["card_back"] = "back_plain", ["avatar"] = "avatar_fox" },
            equipped);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{user}'"));
        Assert.Empty(await shop.GetEquippedAsync(Guid.NewGuid())); // sem linha em users
    }

    [Fact]
    public async Task SEC_M4L2_05_account_without_users_row_has_no_catalog_and_cannot_equip()
    {
        var (db, shop, _) = await SetupAsync(fx, 0);
        await using var __ = db;
        var ghost = Guid.NewGuid();
        Assert.Null(await shop.GetCatalogAsync(ghost));
        Assert.Equal(EquipStatus.NoAccount, await shop.EquipAsync(ghost, "avatar", "avatar_owl"));
        Assert.Equal(PurchaseStatus.NoAccount, (await shop.PurchaseAsync(ghost, "back_waves", Guid.NewGuid())).Status);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_cosmetics WHERE user_id = '{ghost}'"));
    }

    [Fact]
    public async Task SEC_M4L2_05_equip_without_user_equipped_row_takes_effect_or_fails()
    {
        var (db, shop, user) = await SetupAsync(fx, 0);
        await using var _ = db;
        Assert.Equal(EquipStatus.Equipped, await shop.EquipAsync(user, "avatar", "avatar_owl")); // conta sem a linha
        Assert.Equal("avatar_owl", (await shop.GetEquippedAsync(user))["avatar"]);

        // falta um item padrão no catálogo: a linha não pode ser criada, então o equipar falha em vez de dar 204
        var other = G(await db.NewUserAsync(0));
        await db.ExecAsync("UPDATE cosmetics SET sku = 'theme_gone' WHERE sku = 'theme_graphite'");
        Assert.Equal(EquipStatus.Unavailable, await shop.EquipAsync(other, "avatar", "avatar_owl"));
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{other}'"));
    }
}

/// <summary>M4-T9 pela API: cadastro já concede os itens grátis; compra, 409, 402, equipar e 403.</summary>
public sealed class ShopEndpointsTests(AuthDatabase db) : IClassFixture<AuthDatabase>
{
    private static async Task<(HttpClient Http, string UserId)> LoginAsync(RewardsApp app)
    {
        var http = app.CreateClient();
        var res = await http.PostAsJsonAsync("/api/auth/guest",
            new { deviceId = "dev-" + Guid.NewGuid().ToString("N"), platform = "android", appVersion = "1.0.0" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return (http, body.GetProperty("userId").GetString()!);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString()!;

    private static async Task<Dictionary<string, string>> EquippedAsync(HttpClient http) =>
        (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("equipped")
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);

    [Fact]
    public async Task Me_returns_the_three_equipped_types_for_a_new_account_and_after_equipping()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await LoginAsync(app);
        Assert.Equal(
            new Dictionary<string, string> { ["table_theme"] = "theme_graphite", ["card_back"] = "back_plain", ["avatar"] = "avatar_fox" },
            await EquippedAsync(http));

        await using (var cmd = db.DataSource.CreateCommand($"""
            INSERT INTO user_cosmetics (user_id, cosmetic_id)
            SELECT '{userId}', id FROM cosmetics WHERE sku IN ('back_waves')
            """)) await cmd.ExecuteNonQueryAsync();
        foreach (var (type, sku) in new[] { ("card_back", "back_waves"), ("avatar", "avatar_owl"), ("table_theme", "theme_graphite") })
            Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/cosmetics/equip", new { type, sku })).StatusCode);

        Assert.Equal(
            new Dictionary<string, string> { ["table_theme"] = "theme_graphite", ["card_back"] = "back_waves", ["avatar"] = "avatar_owl" },
            await EquippedAsync(http));
    }

    [Fact]
    public async Task SEC_M4L2_05_valid_jwt_of_an_account_without_users_row_gets_401_not_500()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var http = app.CreateClient();
        var token = app.Services.GetRequiredService<ITokenIssuer>().Issue(Guid.NewGuid().ToString(), "ghost").AccessToken;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var responses = new[]
        {
            await http.GetAsync("/api/shop/catalog"),
            await http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back_waves", idempotencyKey = Guid.NewGuid() }),
            await http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "avatar_owl" }),
        };
        foreach (var res in responses)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            Assert.Equal("UNAUTHORIZED", await CodeAsync(res));
        }
        Assert.Empty(await EquippedAsync(http)); // /api/me segue 200, sem nada a ler (03 §3.7)
    }

    [Fact]
    public async Task Requires_authentication()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var http = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/shop/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back_waves", idempotencyKey = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "card_back", sku = "back_plain" })).StatusCode);
    }

    [Fact]
    public async Task Signup_grants_the_free_items_then_purchase_and_equip_work_end_to_end()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await LoginAsync(app);

        // itens grátis já concedidos NO CADASTRO (antes de abrir a loja)
        Assert.Equal(4, await db.LongAsync($"SELECT count(*) FROM user_cosmetics WHERE user_id = '{userId}'"));
        Assert.Equal(1, await db.LongAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{userId}'"));

        var catalog = await http.GetFromJsonAsync<JsonElement>("/api/shop/catalog");
        Assert.Equal(20, catalog.GetArrayLength());
        var owned = catalog.EnumerateArray().Where(i => i.GetProperty("owned").GetBoolean()).Select(i => i.GetProperty("sku").GetString()!).Order().ToArray();
        Assert.Equal(["avatar_fox", "avatar_owl", "back_plain", "theme_graphite"], owned);

        // o bônus de cadastro (2.000) não cobre um item de 2.500
        var key = Guid.NewGuid();
        var poor = await http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back_waves", idempotencyKey = key });
        Assert.Equal(HttpStatusCode.PaymentRequired, poor.StatusCode);
        Assert.Equal("INSUFFICIENT_BALANCE", await CodeAsync(poor));

        await using (var cmd = db.DataSource.CreateCommand($"""
            UPDATE wallets SET balance = 2650 WHERE user_id = '{userId}';
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key)
            VALUES ('{userId}', 650, 2650, 'admin_adjust', 'adjust:{Guid.NewGuid():N}');
            """)) await cmd.ExecuteNonQueryAsync();

        var ok = await http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back_waves", idempotencyKey = key });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(150, (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("balance").GetInt64());

        var dup = await http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back_waves", idempotencyKey = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("ALREADY_OWNED", await CodeAsync(dup));
        Assert.Equal(150, await db.LongAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'"));

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back_waves", idempotencyKey = "x" })).StatusCode);

        var notOwned = await http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "avatar_wolf" });
        Assert.Equal(HttpStatusCode.Forbidden, notOwned.StatusCode);
        Assert.Equal("NOT_OWNED", await CodeAsync(notOwned));
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "card_back", sku = "back_waves" })).StatusCode);
        Assert.Equal(1, await db.LongAsync($"""
            SELECT count(*) FROM user_equipped e JOIN cosmetics b ON b.id = e.card_back_id WHERE e.user_id = '{userId}' AND b.sku = 'back_waves'
            """));
    }
}
