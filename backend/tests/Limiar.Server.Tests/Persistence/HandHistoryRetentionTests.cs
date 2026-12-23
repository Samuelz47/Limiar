using Limiar.Server.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Hubs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>P-80 com PostgreSQL real: a retenção de 30 dias do <c>hand_history</c> (03 §5).</summary>
[Collection("pg")]
public sealed class HandHistoryRetentionTests(PgContainerFixture pg)
{
    // No passado: o trigger do banco (P-432) mede a idade pelo relógio real, e não pelo relógio falso do job.
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Deletes_only_what_is_older_than_30_days_in_batches_and_touches_nothing_else()
    {
        await using var db = await pg.CreateAsync();
        await db.NewUserAsync(1000);
        await db.ExecAsync("INSERT INTO security_flags (kind, details) VALUES ('afk_farm', '{}'::jsonb)");
        var limit = Now.AddDays(-30);
        for (var i = 1; i <= 10; i++) await InsertHand(db, limit.AddMinutes(-i));
        await InsertHand(db, limit.AddMilliseconds(-1));
        var kept = new[]
        {
            await InsertHand(db, limit), // no limite: fica
            await InsertHand(db, limit.AddMilliseconds(1)),
            await InsertHand(db, Now.AddDays(-7)),
            await InsertHand(db, Now),
        };
        var others = await OtherTables(db);
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var job = new HandHistoryRetentionService(db.DataSource,
            new HandHistoryRetentionOptions { BatchSize = 3, BatchPause = TimeSpan.Zero },
            new ManualTimeProvider(Now), factory.CreateLogger<HandHistoryRetentionService>());

        Assert.Equal(11, await job.RunOnceAsync(CancellationToken.None)); // 4 lotes: 3 + 3 + 3 + 2
        Assert.Equal(kept.Order(), (await Ids(db)).Order());
        Assert.Equal("Retenção do hand_history: 11 mãos apagadas", Assert.Single(logs.Entries).Message);

        Assert.Equal(0, await job.RunOnceAsync(CancellationToken.None));
        Assert.Equal(kept.Length, (await Ids(db)).Count);
        Assert.Single(logs.Entries);
        Assert.Equal(others, await OtherTables(db));
    }

    [Fact]
    public async Task A_database_failure_is_logged_and_the_next_cycle_tries_again()
    {
        await using var db = await pg.CreateAsync();
        await InsertHand(db, DateTimeOffset.UtcNow.AddDays(-31));
        await db.ExecAsync("ALTER TABLE hand_history RENAME TO hand_history_away");
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        using var job = new HandHistoryRetentionService(db.DataSource,
            new HandHistoryRetentionOptions { InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromMilliseconds(50) },
            TimeProvider.System, factory.CreateLogger<HandHistoryRetentionService>());

        await job.StartAsync(CancellationToken.None);
        await Until(() => logs.Entries.Any(e => e.EventId.Id == 4602));
        Assert.False(job.ExecuteTask!.IsCompleted);

        await db.ExecAsync("ALTER TABLE hand_history_away RENAME TO hand_history");
        await Until(() => logs.Entries.Any(e => e.EventId.Id == 4601));
        await job.StopAsync(CancellationToken.None);
        Assert.Empty(await Ids(db));
    }

    [Theory]
    [InlineData("RetentionDays", "0")]
    [InlineData("RetentionDays", "-30")]
    [InlineData("RetentionDays", "6")]
    [InlineData("RetentionDays", "3651")]
    [InlineData("BatchSize", "0")]
    [InlineData("BatchPause", "-00:00:01")]
    [InlineData("Interval", "00:00:00")]
    [InlineData("InitialDelay", "-00:00:01")]
    public void An_unsafe_configuration_refuses_to_start(string key, string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Register((key, value)));
        Assert.Contains($"HandHistoryRetention:{key}", ex.Message);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("7", 7)]
    [InlineData("90", 90)]
    public void The_job_is_registered_with_postgres(string? days, int expected)
    {
        var services = days is null ? Register() : Register(("RetentionDays", days));
        using var sp = services.BuildServiceProvider();
        Assert.Equal(expected, sp.GetRequiredService<HandHistoryRetentionOptions>().RetentionDays);
        Assert.Contains(services, d => d.ServiceType == typeof(HandHistoryRetentionService));
    }

    [Fact]
    public void There_is_no_job_without_postgres()
    {
        var services = new ServiceCollection();
        services.AddLimiarPostgres(new ConfigurationBuilder().Build());
        Assert.Empty(services);
    }

    private static ServiceCollection Register(params (string Key, string Value)[] settings)
    {
        var values = settings.ToDictionary(s => $"HandHistoryRetention:{s.Key}", s => (string?)s.Value);
        values["ConnectionStrings:Limiar"] = "Host=localhost;Database=x;Username=x;Password=x"; // nunca é aberta
        var services = new ServiceCollection();
        services.AddSingleton<ITableEventSink>(_ => throw new NotSupportedException());
        services.AddLimiarPostgres(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return services;
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(50);
        Assert.True(done());
    }

    private static async Task<Guid> InsertHand(PgDatabase db, DateTimeOffset endedAt)
    {
        var id = Guid.NewGuid();
        await using var cmd = db.DataSource.CreateCommand("""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            VALUES ($1, 'T1', 'rookie', 1, 9, $2, $2, '{"events":[]}'::jsonb)
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(endedAt);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private static async Task<List<Guid>> Ids(PgDatabase db)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT hand_id FROM hand_history");
        await using var r = await cmd.ExecuteReaderAsync();
        var ids = new List<Guid>();
        while (await r.ReadAsync()) ids.Add(r.GetGuid(0));
        return ids;
    }

    /// <summary>Conteúdo de todas as outras tabelas, linha a linha.</summary>
    private static async Task<string> OtherTables(PgDatabase db)
    {
        var tables = new List<string>();
        await using (var cmd = db.DataSource.CreateCommand(
            "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public' AND tablename <> 'hand_history' ORDER BY 1"))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) tables.Add(r.GetString(0));
        var dump = new System.Text.StringBuilder();
        foreach (var t in tables)
        {
            await using var cmd = db.DataSource.CreateCommand($"SELECT coalesce(string_agg(x::text, ';' ORDER BY x::text), '') FROM \"{t}\" x");
            dump.Append(t).Append('=').AppendLine((string)(await cmd.ExecuteScalarAsync())!);
        }
        return dump.ToString();
    }
}
