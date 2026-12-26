using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Tests.Persistence;

/// <summary>M4-T2: o <c>Program</c> com <c>ConnectionStrings:Limiar</c> usa o PostgreSQL e recupera o escrow no boot.</summary>
[Collection("pg")]
public sealed class PostgresWiringTests(PgContainerFixture pg)
{
    [Fact]
    public void Without_a_connection_string_the_wallet_stays_in_memory()
    {
        using var app = new ServerFactory("Staging"); // staging sem postgres (Production exige o banco desde a M4-T3)
        var sp = app.Services;
        Assert.IsType<InMemoryWalletService>(sp.GetRequiredService<IWalletService>());
        Assert.IsType<InMemoryEscrowStore>(sp.GetRequiredService<IEscrowStore>());
        Assert.IsType<ProjectingEventSink>(sp.GetRequiredService<ITableEventSink>());
        Assert.Null(sp.GetService<LedgerService>());
    }

    [Fact]
    public async Task Boot_with_postgres_recovers_escrow_before_serving_and_wires_the_pg_wallet()
    {
        await using var db = await pg.CreateAsync();
        var user = await db.NewUserAsync(1_000);
        await db.Wallet.BuyInAsync(new BuyInRequest("tmorta", 0, "rookie", EscrowOwner.User(user), 400, "k1"));
        await db.Wallet.BuyInAsync(new BuyInRequest("tmorta", 1, "rookie", EscrowOwner.Bot, 300, "b1"));
        await db.Escrow.PersistHandAsync("tmorta", 3, [new EscrowStack(0, 550), new EscrowStack(1, 150)]);

        await using var app = new PgServerFactory(db.AppConnectionString);
        using var client = app.CreateClient(); // sobe o host: o crash recovery roda no StartingAsync
        Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);

        var sp = app.Services;
        Assert.IsType<PgWalletService>(sp.GetRequiredService<IWalletService>());
        Assert.IsType<PgEscrowStore>(sp.GetRequiredService<IEscrowStore>());
        Assert.IsType<PgWalletBalanceReader>(sp.GetRequiredService<IWalletBalanceReader>());
        Assert.IsType<HandHistorySink>(sp.GetRequiredService<ITableEventSink>());
        Assert.Single(sp.GetServices<Npgsql.NpgsqlDataSource>()); // o mesmo data source do auth guest (M4-T3)
        Assert.Same(sp.GetRequiredService<IWalletService>(), GetMatchmakerWallet(sp.GetRequiredService<Matchmaker>()));

        var report = sp.GetRequiredService<EscrowRecoveryService>().Report;
        Assert.Equal(new LedgerRecoveryReport(2, 550, 150, 0), report);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(1_150, await db.Wallet.GetBalanceAsync(user));
        Assert.Equal(-150, await db.Wallet.GetHouseBalanceAsync("rookie"));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    [Fact]
    public async Task Migrate_on_startup_creates_the_schema_of_an_empty_database()
    {
        var empty = await pg.CreateEmptyAsync();
        await using (var app = new PgServerFactory(empty, migrate: true))
        {
            using var client = app.CreateClient();
            Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);
        }
        await using var db = new PgDatabase(empty);
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM pg_tables WHERE tablename = 'wallet_operations'"));
    }

    [Fact]
    public async Task Persistence_worker_writes_each_hand_once_and_drops_when_full()
    {
        await using var db = await pg.CreateAsync();
        var worker = new PersistenceWorker(db.DataSource, NullLogger<PersistenceWorker>.Instance);
        var hand = new HandRecord(Guid.NewGuid(), "t1", "mid", 7, 9, 1_700_000_000_000, 1_700_000_030_000, """{"events":[]}""");

        // Parado: a fila enche e o excedente é descartado sem bloquear (a mesa nunca espera o banco).
        Assert.True(worker.TryEnqueue(hand));
        Assert.True(worker.TryEnqueue(hand)); // mesma mão de novo: ON CONFLICT DO NOTHING
        for (var i = 2; i < PersistenceWorker.Capacity; i++)
            Assert.True(worker.TryEnqueue(hand with { HandId = Guid.NewGuid() }));
        Assert.False(worker.TryEnqueue(hand with { HandId = Guid.NewGuid() }));
        Assert.Equal(1, worker.Dropped);

        await worker.StartAsync(CancellationToken.None);
        await worker.FlushAsync();
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(PersistenceWorker.Capacity - 1, await db.ScalarAsync("SELECT count(*) FROM hand_history"));
        Assert.Equal(1, await db.ScalarAsync($$"""
            SELECT count(*) FROM hand_history WHERE hand_id = '{{hand.HandId}}' AND tier = 'mid' AND hand_number = 7
              AND limit_value = 9 AND ended_at - started_at = interval '30 seconds' AND summary = '{"events":[]}'::jsonb
            """));
    }

    private static IWalletService GetMatchmakerWallet(Matchmaker m) =>
        ((MatchmakerServices)typeof(Matchmaker).GetField("_s", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(m)!).Wallet;

    private sealed class PgServerFactory(string connectionString, bool migrate = false) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(migrate ? "Staging" : "Production"); // em Production a api não migra (P-97)
            builder.UseSetting("Jwt:Key", "test-key-test-key-test-key-test-key-1234");
            builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
            builder.UseSetting("ConnectionStrings:Limiar", connectionString);
            builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
            if (migrate) builder.UseSetting("Persistence:MigrateOnStartup", "true");
        }
    }
}
