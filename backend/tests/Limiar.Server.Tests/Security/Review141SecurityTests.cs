using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Limiar.Persistence;
using Limiar.Server.Api;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Persistence;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #141 (<c>/api/me.equipped</c> e SEC-M4L2-05 a/b),
/// <c>docs/reviews/m4-141-142-security-review.md</c> (D-107). Os <c>SEC_R141_01_*</c> foram <b>invertidos</b> pela correção
/// (P-246, D-111); os outros são propriedades que o #141 tem de manter.
/// </summary>
[Collection("pg")]
public sealed class Review141SecurityTests(PgContainerFixture fx)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString();

    private static async Task<(HttpClient Http, string UserId)> LoginAsync(WebApplicationFactory<Program> app)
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
    /// SEC-R141-01 (D-111): <c>sku</c> fora de <c>[a-z0-9_]{1,40}</c> é <c>400 INVALID_REQUEST</c> na compra e no equipar,
    /// sem efeito em saldo, posse, equipado nem ledger.
    /// </summary>
    [Fact]
    public async Task SEC_R141_01_malformed_sku_is_400_without_effect()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await LoginAsync(app);
        var state = $"""
            SELECT (SELECT count(*) FROM chip_ledger WHERE user_id = '{userId}') * 1000000000
                 + (SELECT balance FROM wallets WHERE user_id = '{userId}') * 1000
                 + (SELECT count(*) FROM user_cosmetics WHERE user_id = '{userId}')
            """;
        var before = await db.ScalarAsync(state);

        string[] bad = ["", " ", "\0", "back\0waves", "avatar\0owl", "Avatar_owl", new('a', 41), "avatar_owl\n", "avatar-owl", "avatar_ówl"];
        foreach (var sku in bad)
        {
            foreach (var (route, body) in new (string, object)[]
            {
                ("/api/shop/purchase", new { sku, idempotencyKey = Guid.NewGuid() }),
                ("/api/cosmetics/equip", new { type = "avatar", sku }),
            })
            {
                var res = await http.PostAsJsonAsync(route, body);
                Assert.Equal((HttpStatusCode.BadRequest, "INVALID_REQUEST"), (res.StatusCode, await CodeAsync(res)));
            }
        }

        Assert.Equal(before, await db.ScalarAsync(state));
        Assert.Equal("avatar_fox", await EquippedAsync(http, "avatar"));
    }

    /// <summary><c>type</c> malformado não chega ao banco: é comparado em memória com o tipo do item.</summary>
    [Fact]
    public async Task SEC_R141_01_malformed_type_is_refused_not_500()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, _) = await LoginAsync(app);

        foreach (var type in new[] { "\0", "avatar\0", "avatar\n", " " })
        {
            var res = await http.PostAsJsonAsync("/api/cosmetics/equip", new { type, sku = "avatar_owl" });
            Assert.Equal((HttpStatusCode.BadRequest, "INVALID_TYPE"), (res.StatusCode, await CodeAsync(res)));
        }
        Assert.Equal("avatar_fox", await EquippedAsync(http, "avatar"));
    }

    /// <summary>Todo <c>sku</c> do catálogo real (o do banco migrado e o do <c>economy.json</c>) passa no formato.</summary>
    [Fact]
    public async Task SEC_R141_01_every_catalog_sku_is_accepted()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, _) = await LoginAsync(app);
        var catalog = await http.GetFromJsonAsync<JsonElement>("/api/shop/catalog");
        using var economy = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "config", "economy.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });

        var skus = catalog.EnumerateArray()
            .Concat(economy.RootElement.GetProperty("shop").GetProperty("items").EnumerateArray())
            .Select(i => i.GetProperty("sku").GetString()!).ToList();
        Assert.Equal(36, skus.Count);
        Assert.All(skus, sku => Assert.True(ShopEndpoints.IsSku(sku), sku));
        Assert.True(ShopEndpoints.IsSku(new string('a', 40)));
    }

    /// <summary>O <c>503 EQUIP_UNAVAILABLE</c> pela API (o #141 só o prova no store): sem efeito, nem a posse dos grátis.</summary>
    [Fact]
    public async Task Equip_unavailable_is_503_through_the_api_leaves_nothing_behind_and_logs_an_error()
    {
        await using var db = await fx.CreateAsync();
        await db.ExecAsync("UPDATE cosmetics SET sku = 'theme_gone' WHERE sku = 'theme_graphite'");
        var logs = new CapturingLoggerProvider();
        await using var root = new RewardsApp(db.ConnectionString, TimeProvider.System);
        await using var app = root.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (http, userId) = await LoginAsync(app); // o cadastro passa, sem criar user_equipped
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{userId}'"));
        await db.ExecAsync($"DELETE FROM user_cosmetics WHERE user_id = '{userId}'");

        var res = await http.PostAsJsonAsync("/api/cosmetics/equip", new { type = "avatar", sku = "avatar_owl" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal("EQUIP_UNAVAILABLE",
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_equipped WHERE user_id = '{userId}'"));
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM user_cosmetics WHERE user_id = '{userId}'"));

        // SEC-R141-02: um LogError, sem o jogador e sem o que o cliente mandou
        var entry = Assert.Single(logs.Entries, e => e.EventId.Id == 4501);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.DoesNotContain(userId, entry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("avatar", entry.Message);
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
            Assert.Equal(["deletion", "displayName", "equipped", "links", "seatedTableId", "userId"], me.EnumerateObject().Select(p => p.Name).Order());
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
