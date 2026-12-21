using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #141 (<c>/api/me.equipped</c> e SEC-M4L2-05 a/b),
/// <c>docs/reviews/m4-141-142-security-review.md</c> (D-107). Os <c>SEC_R141_01_*</c> <b>documentam o comportamento
/// atual</b> e devem ser <b>invertidos</b> pela correção; os outros são propriedades que o #141 tem de manter.
/// </summary>
[Collection("pg")]
public sealed class Review141SecurityTests(PgContainerFixture fx)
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

    private static async Task<string?> EquippedAsync(HttpClient http, string type) =>
        (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("equipped").GetProperty(type).GetString();

    /// <summary>
    /// SEC-R141-01: um <c>sku</c> só de espaços (compra) ou com U+0000 (compra e equipar) passa pela validação da rota e vira
    /// exceção sem tratamento. O TestServer repassa a exceção; no Kestrel é um <c>500</c>. Nada é gravado. Correção: recusar
    /// com <c>400 INVALID_REQUEST</c> (o sku do catálogo é <c>[a-z0-9_]</c>); aí trocar por asserções do <c>400</c>.
    /// </summary>
    [Fact]
    public async Task SEC_R141_01_malformed_sku_is_an_unhandled_exception_without_effect()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await LoginAsync(app);
        var ledger = await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{userId}'");
        var balance = await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'");

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            http.PostAsJsonAsync("/api/shop/purchase", new { sku = " ", idempotencyKey = Guid.NewGuid() }));
        var purchase = await Assert.ThrowsAnyAsync<PostgresException>(() =>
            http.PostAsJsonAsync("/api/shop/purchase", new { sku = "back\0waves", idempotencyKey = Guid.NewGuid() }));
        var equip = await Assert.ThrowsAnyAsync<PostgresException>(() =>
            http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "avatar\0owl" }));
        Assert.Equal(("22021", "22021"), (purchase.SqlState, equip.SqlState)); // byte inválido para UTF-8

        Assert.Equal(ledger, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{userId}'"));
        Assert.Equal(balance, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'"));
        Assert.Equal("avatar_fox", await EquippedAsync(http, "avatar"));
    }

    /// <summary>O <c>503 EQUIP_UNAVAILABLE</c> pela API (o #141 só o prova no store): sem efeito, nem a posse dos grátis.</summary>
    [Fact]
    public async Task Equip_unavailable_is_503_through_the_api_and_leaves_nothing_behind()
    {
        await using var db = await fx.CreateAsync();
        await db.ExecAsync("UPDATE cosmetics SET sku = 'theme_gone' WHERE sku = 'theme_graphite'");
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await LoginAsync(app); // o cadastro passa, sem criar user_equipped
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{userId}'"));
        await db.ExecAsync($"DELETE FROM user_cosmetics WHERE user_id = '{userId}'");

        var res = await http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "avatar_owl" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal("EQUIP_UNAVAILABLE",
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{userId}'"));
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_cosmetics WHERE user_id = '{userId}'"));
    }

    /// <summary><c>/api/me</c> só fala da conta do <c>sub</c>: parâmetro de outra conta não muda nada, e nada é gravado.</summary>
    [Fact]
    public async Task Me_equipped_is_only_the_account_of_the_sub()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (a, aId) = await LoginAsync(app);
        var (b, bId) = await LoginAsync(app);
        Assert.Equal(HttpStatusCode.NoContent,
            (await a.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "avatar_owl" })).StatusCode);

        Assert.Equal("avatar_owl", await EquippedAsync(a, "avatar"));
        Assert.Equal("avatar_fox", await EquippedAsync(b, "avatar"));
        foreach (var query in new[] { $"?userId={aId}", $"?sub={aId}", $"?user={aId}" })
        {
            var me = await b.GetFromJsonAsync<JsonElement>("/api/me" + query);
            Assert.Equal(bId, me.GetProperty("userId").GetString());
            Assert.Equal("avatar_fox", me.GetProperty("equipped").GetProperty("avatar").GetString());
            Assert.Equal(["displayName", "equipped", "seatedTableId", "userId"], me.EnumerateObject().Select(p => p.Name).Order());
        }
    }

    /// <summary>
    /// Corrida na criação de <c>user_equipped</c> (conta anterior à loja): catálogo, <c>/api/me</c>, compra e equipar juntos.
    /// Ninguém lança nem recebe <c>Unavailable</c>, sobra uma linha só, e os três tipos gravam sem um apagar o outro.
    /// </summary>
    [Fact]
    public async Task Concurrent_first_equips_keep_every_type_and_never_fail()
    {
        await using var db = await fx.CreateAsync();
        var shop = new PgShopStore(db.DataSource);
        for (var round = 0; round < 10; round++)
        {
            var user = Guid.Parse(await db.NewUserAsync(10_000));
            Assert.Equal(PurchaseStatus.Purchased, (await shop.PurchaseAsync(user, "back_waves", Guid.NewGuid())).Status);
            await db.ExecAsync($"DELETE FROM user_equipped WHERE user_id = '{user}'");

            var equips = new[]
            {
                shop.EquipAsync(user, "avatar", "avatar_owl"),
                shop.EquipAsync(user, "card_back", "back_waves"),
                shop.EquipAsync(user, "table_theme", "theme_graphite"),
                shop.EquipAsync(user, "avatar", "avatar_owl"),
            };
            var others = Task.WhenAll(shop.GetCatalogAsync(user), shop.GetCatalogAsync(user));
            var reads = Task.WhenAll(shop.GetEquippedAsync(user), shop.GetEquippedAsync(user));
            var buy = shop.PurchaseAsync(user, "avatar_cat", Guid.NewGuid());
            Assert.All(await Task.WhenAll(equips), s => Assert.Equal(EquipStatus.Equipped, s));
            await others;
            Assert.All(await reads, e => Assert.Equal(3, e.Count));
            Assert.Equal((PurchaseStatus.Purchased, 5_000L), ((await buy).Status, (await buy).Balance));

            var final = await shop.GetEquippedAsync(user);
            Assert.Equal(("theme_graphite", "back_waves", "avatar_owl"), (final["table_theme"], final["card_back"], final["avatar"]));
            Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{user}'"));
        }
    }
}

/// <summary>
/// O caminho do #141 com o papel <b>real</b> da api (<c>limiar_app</c> e <c>infra/postgres/grants.sql</c>): os testes do PR
/// usam o superusuário do container, que não pega um <c>GRANT</c> que falte.
/// </summary>
public sealed class Review141AppRoleTests(DbRolesFixture fx) : IClassFixture<DbRolesFixture>
{
    [Fact]
    public async Task Shop_paths_of_141_work_with_the_limiar_app_grants()
    {
        var user = Guid.NewGuid();
        await using (var owner = LimiarDbContext.CreateDataSource(fx.OwnerConnectionString))
        await using (var cmd = owner.CreateCommand($"""
            INSERT INTO users (id, display_name, device_hash) VALUES ('{user}', 'sec141', '\x{user:N}'::bytea);
            INSERT INTO wallets (user_id, balance) VALUES ('{user}', 0);
            """)) await cmd.ExecuteNonQueryAsync();

        await using var api = LimiarDbContext.CreateDataSource(fx.AppConnectionString);
        var shop = new PgShopStore(api);
        Assert.Equal("avatar_fox", (await shop.GetEquippedAsync(user))["avatar"]); // conta sem user_equipped
        Assert.Equal(EquipStatus.Equipped, await shop.EquipAsync(user, "avatar", "avatar_owl"));
        Assert.Equal("avatar_owl", (await shop.GetEquippedAsync(user))["avatar"]);
        Assert.Equal(18, (await shop.GetCatalogAsync(user))!.Count);

        var ghost = Guid.NewGuid();
        Assert.Empty(await shop.GetEquippedAsync(ghost));
        Assert.Null(await shop.GetCatalogAsync(ghost));
        Assert.Equal(EquipStatus.NoAccount, await shop.EquipAsync(ghost, "avatar", "avatar_owl"));
        Assert.Equal(PurchaseStatus.NoAccount, (await shop.PurchaseAsync(ghost, "back_waves", Guid.NewGuid())).Status);
    }
}
