using Limiar.Server.Ads;
using Limiar.Server.Persistence;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Persistence;
using Npgsql;
using NpgsqlTypes;
using static Limiar.Server.Tests.Security.Jobs.SyntheticHands;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #185 (P-80), <c>docs/reviews/m4-185-187-security-review.md</c> (D-150): a retenção do
/// <c>hand_history</c> contra os jobs de 04 A5 e contra o <see cref="PersistenceWorker"/>, com PostgreSQL real.
/// </summary>
[Collection("pg")]
public sealed class Review185SecurityTests(PgContainerFixture pg)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Com a menor retenção aceita (7 dias), apagar antes da rodada dos jobs não muda nenhuma flag.</summary>
    [Fact]
    public async Task SEC_R185_the_shortest_retention_never_hides_a_hand_from_the_A5_jobs()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var edge = Now - AntiAbuseRules.AfkWindow;

        async Task<(SecurityJobsRun Run, List<string> Flags)> RunAsync(bool purge)
        {
            await using var db = await pg.CreateAsync();
            await db.NewUserAsync(1000, a);
            await db.NewUserAsync(1000, b);
            // 10 mãos AFK coladas no começo da janela de 7 dias: é o mínimo da regra, então perder uma apaga a flag.
            for (var i = 1; i <= AfkMin; i++)
                await InsertAsync(db, h => BBetsAFolds(h, $"{a}", $"{b}", Weak, autoFold: true, afkRemoved: true), edge.AddMilliseconds(i));
            for (var i = 0; i < 5; i++)
                await InsertAsync(db, h => BBetsAFolds(h, $"{a}", $"{b}", Strong), Now.AddHours(-23).AddMinutes(i));
            for (var i = 0; i < 5; i++) // fora da janela
                await InsertAsync(db, h => BothCheck(h, $"{a}", $"{b}"), edge.AddMinutes(-i - 1));

            if (purge) Assert.Equal(5, await Job(db, days: HandHistoryRetentionOptions.MinRetentionDays).RunOnceAsync(default));
            var jobs = new SecurityJobsService(new PgSecurityJobStore(db.DataSource), new SsvSignalCollector(),
                new SecurityJobsOptions(), Weights, new ManualTimeProvider(Now));
            return (await jobs.RunOnceAsync(default),
                await db.Strings("SELECT kind || ' ' || (details->>'subject') FROM security_flags ORDER BY 1"));
        }

        var without = await RunAsync(purge: false);
        var with = await RunAsync(purge: true);
        Assert.Equal(without.Run, with.Run);
        Assert.Equal(without.Flags, with.Flags);
        Assert.Contains(with.Flags, f => f.StartsWith("afk_farm removed", StringComparison.Ordinal));
        Assert.Contains(with.Flags, f => f.StartsWith("chip_dump_suspect", StringComparison.Ordinal));
    }

    /// <summary>O corte é um instante de <c>ended_at</c>: nem o fuso da sessão nem o começo da mão mudam o resultado.</summary>
    [Theory]
    [InlineData("America/Sao_Paulo")]
    [InlineData("Pacific/Kiritimati")]
    public async Task SEC_R185_the_cutoff_is_an_instant_of_ended_at_in_any_session_time_zone(string zone)
    {
        await using var db = await pg.CreateAsync();
        var limit = Now.AddDays(-30);
        await InsertAsync(db, Empty, limit.AddMilliseconds(-1));
        var kept = new[]
        {
            await InsertAsync(db, Empty, limit),
            await InsertAsync(db, Empty, limit.AddMinutes(1), started: limit.AddHours(-1)), // começou antes do corte
        };
        await using var ds = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.ConnectionString) { Timezone = zone });

        var job = new HandHistoryRetentionService(ds, new HandHistoryRetentionOptions(), new ManualTimeProvider(Now));
        Assert.Equal(1, await job.RunOnceAsync(default));
        Assert.Equal(kept.Select(k => $"{k}").Order(), await db.Strings("SELECT hand_id::text FROM hand_history ORDER BY 1"));
    }

    /// <summary>Apagar, gravar mãos novas e rodar os jobs ao mesmo tempo: nenhuma mão nova se perde e ninguém falha.</summary>
    [Fact]
    public async Task SEC_R185_purge_worker_and_jobs_at_the_same_time_lose_nothing()
    {
        await using var db = await pg.CreateAsync();
        await db.ExecAsync("""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            SELECT gen_random_uuid(), 'T1', 'rookie', i, 9, t, t, '{"events":[]}'
              FROM generate_series(1, 3000) i, LATERAL (SELECT now() - interval '31 days' - i * interval '1 second') x(t)
            """);
        var worker = new PersistenceWorker(db.DataSource);
        await worker.StartAsync(default);
        var jobs = new SecurityJobsService(new PgSecurityJobStore(db.DataSource), new SsvSignalCollector(),
            new SecurityJobsOptions(), Weights, TimeProvider.System);

        var purge = Job(db, time: TimeProvider.System, batch: 50).RunOnceAsync(default);
        var fresh = new List<Guid>();
        while (fresh.Count < 900 || !purge.IsCompleted)
        {
            for (var i = 0; i < 100 && fresh.Count < 900; i++)
            {
                var id = Guid.NewGuid();
                var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Assert.True(worker.TryEnqueue(new HandRecord(id, "T2", "rookie", i, 9, ms, ms, BothCheck(id, $"{Guid.NewGuid()}", $"{Guid.NewGuid()}"))));
                fresh.Add(id);
            }
            Assert.Equal(0, (await jobs.RunOnceAsync(default)).BadSummaries);
        }

        Assert.Equal(3000, await purge);
        await worker.FlushAsync();
        await worker.StopAsync(default);
        Assert.Equal((900L, 0L), (worker.Written, worker.Dropped));
        Assert.Equal(fresh.Select(f => $"{f}").Order(StringComparer.Ordinal),
            (await db.Strings("SELECT hand_id::text FROM hand_history")).Order(StringComparer.Ordinal));
    }

    /// <summary>Uma mão vencida presa por outra transação segura só a retenção: o worker grava e os jobs leem.</summary>
    [Fact]
    public async Task SEC_R185_a_blocked_purge_holds_neither_the_worker_nor_the_jobs()
    {
        await using var db = await pg.CreateAsync();
        var old = await InsertAsync(db, Empty, Now.AddDays(-31));
        await using var conn = await db.DataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"SELECT 1 FROM hand_history WHERE hand_id = '{old}' FOR UPDATE", conn, tx))
            await hold.ExecuteScalarAsync();

        var purge = Job(db).RunOnceAsync(default);
        for (var i = 0; i < 200 && await db.ScalarAsync("SELECT count(*) FROM pg_locks WHERE NOT granted") == 0; i++) await Task.Delay(25);
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM pg_locks WHERE NOT granted"));

        var worker = new PersistenceWorker(db.DataSource);
        await worker.StartAsync(default);
        var id = Guid.NewGuid();
        var ms = Now.AddMinutes(-1).ToUnixTimeMilliseconds();
        Assert.True(worker.TryEnqueue(new HandRecord(id, "T1", "rookie", 1, 9, ms, ms, BothCheck(id, $"{Guid.NewGuid()}", $"{Guid.NewGuid()}"))));
        for (var i = 0; i < 200 && worker.Written == 0; i++) await Task.Delay(25);
        Assert.Equal(1, worker.Written);
        await worker.StopAsync(default);
        Assert.Single(await new PgSecurityJobStore(db.DataSource).ReadHandFactsAsync(Now.AddDays(-7), Now, Weights, null, default));
        Assert.False(purge.IsCompleted);

        await tx.RollbackAsync();
        Assert.Equal(1, await purge);
        Assert.Equal([$"{id}"], await db.Strings("SELECT hand_id::text FROM hand_history"));
    }

    private const int AfkMin = 10; // SecurityJobsOptions.AfkFarmMinHands

    private static string Empty(Guid _) => """{"events":[]}""";

    private static HandHistoryRetentionService Job(PgDatabase db, int days = 30, TimeProvider? time = null, int batch = 500) =>
        new(db.DataSource, new HandHistoryRetentionOptions { RetentionDays = days, BatchSize = batch, BatchPause = TimeSpan.Zero },
            time ?? new ManualTimeProvider(Now));

    private static async Task<Guid> InsertAsync(PgDatabase db, Func<Guid, string> summary, DateTimeOffset ended, DateTimeOffset? started = null)
    {
        var id = Guid.NewGuid();
        await using var cmd = db.DataSource.CreateCommand("""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            VALUES ($1, 'T1', 'rookie', 1, $2, $3, $4, $5)
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue((short)Limit);
        cmd.Parameters.AddWithValue(started ?? ended);
        cmd.Parameters.AddWithValue(ended);
        cmd.Parameters.Add(new NpgsqlParameter { Value = summary(id), NpgsqlDbType = NpgsqlDbType.Jsonb });
        await cmd.ExecuteNonQueryAsync();
        return id;
    }
}

file static class Review185Queries
{
    public static async Task<List<string>> Strings(this PgDatabase db, string sql)
    {
        await using var cmd = db.DataSource.CreateCommand(sql);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.ReadAsync()) rows.Add(r.GetString(0));
        return rows;
    }
}

/// <summary>SEC-R185-01 (P-432): o que o <c>DELETE</c> concedido permite a uma api comprometida, com os papéis reais.</summary>
public sealed class Review185RoleTests(DbRolesFixture fx) : IClassFixture<DbRolesFixture>
{
    /// <summary>
    /// Documenta o risco aceito: o banco não confere a idade da mão, então o <c>limiar_app</c> apaga também uma mão recente.
    /// Na correção da P-432, inverter.
    /// </summary>
    [Fact]
    public async Task SEC_R185_01_the_api_role_can_delete_a_recent_hand_but_not_rewrite_it()
    {
        await using var app = NpgsqlDataSource.Create(fx.AppConnectionString);
        async Task<int> Exec(string sql)
        {
            await using var cmd = app.CreateCommand(sql);
            return await cmd.ExecuteNonQueryAsync();
        }

        await Exec("""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            VALUES (gen_random_uuid(), 'R185', 'rookie', 1, 9, now(), now(), '{"events":[]}')
            """);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => Exec("UPDATE hand_history SET ended_at = now() WHERE table_id = 'R185'"));
        Assert.Equal("42501", denied.SqlState);
        Assert.Equal(1, await Exec("DELETE FROM hand_history WHERE table_id = 'R185'"));
    }
}
