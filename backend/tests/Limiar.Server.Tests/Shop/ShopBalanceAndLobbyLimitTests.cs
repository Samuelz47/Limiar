using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Limiar.Server.Api;
using Limiar.Server.Auth;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Limiar.Server.Tests.Shop;

/// <summary>
/// P-119 pela API com PostgreSQL real: o saldo que a mesa mostra acompanha a compra (SEC-M4L2-05 c) e o lobby tem balde
/// próprio (SEC-M4L2-08, SEC-R141-03).
/// </summary>
[Collection("pg")]
public sealed class ShopBalanceAndLobbyLimitTests(PgContainerFixture fx)
{
    /// <summary>Conta direto no banco: o cadastro pela API aceita só 3 por IP em 24 h.</summary>
    private static async Task<(HttpClient Http, string UserId)> AccountAsync(RewardsApp app, PgDatabase db, long balance)
    {
        var userId = await db.NewUserAsync(balance);
        var http = app.CreateClient();
        var token = app.Services.GetRequiredService<ITokenIssuer>().Issue(userId, "p119").AccessToken;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (http, userId);
    }

    private static Task<HttpResponseMessage> BuyAsync(HttpClient http, string sku, Guid? key = null) =>
        http.PostAsJsonAsync("/api/shop/purchase", new { sku, idempotencyKey = key ?? Guid.NewGuid() });

    private static long Cached(PgWalletService wallet, string userId)
    {
        Assert.True(wallet.TryGetCachedBalance(userId, out var b));
        return b;
    }

    [Fact]
    public async Task SEC_M4L2_05_purchase_updates_the_cached_balance_and_a_refused_one_does_not()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await AccountAsync(app, db, 5_000);
        var wallet = app.Services.GetRequiredService<PgWalletService>();
        Assert.Equal(5_000, await wallet.GetBalanceAsync(userId));

        var key = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(http, "back_waves", key)).StatusCode);
        Assert.Equal(2_500, Cached(wallet, userId));
        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(http, "back_waves", key)).StatusCode); // repetição: mesmo saldo
        Assert.Equal(2_500, Cached(wallet, userId));

        Assert.Equal(HttpStatusCode.Conflict, (await BuyAsync(http, "back_waves")).StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await BuyAsync(http, "avatar_wolf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await BuyAsync(http, "nope")).StatusCode);
        Assert.Equal(2_500, Cached(wallet, userId));
        Assert.Equal(2_500, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'"));
    }

    [Fact]
    public async Task SEC_M4L2_05_cached_balance_waits_for_the_purchase_to_commit()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId) = await AccountAsync(app, db, 5_000);
        var wallet = app.Services.GetRequiredService<PgWalletService>();
        await wallet.GetBalanceAsync(userId);

        await using var conn = await db.DataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"SELECT 1 FROM wallets WHERE user_id = '{userId}' FOR UPDATE", conn, tx))
            await hold.ExecuteScalarAsync();
        var purchase = BuyAsync(http, "back_waves");
        await Task.Delay(200);
        Assert.False(purchase.IsCompleted);
        Assert.Equal(5_000, Cached(wallet, userId));
        await tx.RollbackAsync();

        Assert.Equal(HttpStatusCode.OK, (await purchase).StatusCode);
        Assert.Equal(2_500, Cached(wallet, userId));
    }

    [Fact]
    public async Task SEC_M4L2_05_cached_balance_matches_the_database_after_a_purchase_crosses_table_operations()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var wallet = app.Services.GetRequiredService<PgWalletService>();
        // Uma conta por rodada: compra × buy-in, recompra, cash-out e leitura da mesma conta ao mesmo tempo.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async round =>
        {
            var (http, userId) = await AccountAsync(app, db, 20_000);
            var table = "c" + round + Guid.NewGuid().ToString("N")[..8];
            await Task.WhenAll(
                BuyAsync(http, "back_waves"),
                BuyAsync(http, "back_diamonds"),
                BuyAsync(http, "avatar_wolf"),
                http.GetAsync("/api/wallet"),
                Task.Run(async () =>
                {
                    Assert.True((await wallet.BuyInAsync(new BuyInRequest(table, 0, "rookie", EscrowOwner.User(userId), 300, table + ":b"))).Ok);
                    Assert.True((await wallet.TopUpAsync(new TopUpRequest(table, 0, 200, table + ":t"))).Ok);
                    Assert.True((await wallet.CashOutAsync(new CashOutRequest(table, 0, 450, table + ":c"))).Ok);
                }));

            var real = await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'");
            Assert.True(real < 20_000);
            // A releitura do cruzamento é em segundo plano: espera assentar e confere que não volta atrás.
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Cached(wallet, userId) != real && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.Equal(real, Cached(wallet, userId));
            await Task.Delay(100);
            Assert.Equal(real, Cached(wallet, userId));
        }));
    }

    [Fact]
    public async Task SEC_M4L2_08_lobby_and_shop_have_independent_buckets()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (shopFirst, _) = await AccountAsync(app, db, 0);
        for (var i = 0; i < 30; i++) Assert.Equal(HttpStatusCode.OK, (await shopFirst.GetAsync("/api/shop/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await shopFirst.GetAsync("/api/shop/catalog")).StatusCode);
        foreach (var path in new[] { "/api/rooms", "/api/me", "/api/wallet" })
            Assert.Equal(HttpStatusCode.OK, (await shopFirst.GetAsync(path)).StatusCode);

        var (lobbyFirst, _) = await AccountAsync(app, db, 0);
        for (var i = 0; i < LobbyEndpoints.RequestsPerMinutePerUser; i++) await lobbyFirst.GetAsync("/api/rooms");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await lobbyFirst.GetAsync("/api/wallet")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lobbyFirst.GetAsync("/api/shop/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lobbyFirst.GetAsync("/api/rewards/status")).StatusCode);
    }
}
