using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Projections;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Persistence;

/// <summary>P-572 (03 §3.8.6 e §5.3): quando a trava de restauração fecha, quando não fecha e o que a api faz no ar.</summary>
[Collection("pg")]
public sealed class RestoreHoldTests(PgContainerFixture pg)
{
    [Theory]
    [InlineData("4 minutes", true)]     // reinício da VPS, deploy
    [InlineData("59 minutes", true)]
    [InlineData("61 minutes", false)]
    [InlineData("5 days", false)]       // cópia semanal da hospedagem
    [InlineData("-4 minutes", true)]    // acerto de relógio
    [InlineData("-6 minutes", false)]
    public async Task The_age_of_the_last_beat_decides(string age, bool opens)
    {
        await using var db = await pg.CreateAsync();
        await db.NewUserAsync(100);
        await AgeAsync(db, age);
        var log = new ListLogger<RestoreHoldGuard>();
        using var guard = Guard(db, log, new Lifetime());
        if (opens)
        {
            await guard.StartingAsync(CancellationToken.None);
            Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM server_heartbeat WHERE beat_at BETWEEN now() - interval '1 minute' AND now()"));
            return;
        }
        var before = await BeatAsync(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartingAsync(CancellationToken.None));
        Assert.Equal(before, await BeatAsync(db)); // recusar não renova a marca
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains("P-572"));
    }

    [Fact]
    public async Task A_database_without_accounts_always_opens_and_one_without_the_mark_does_not()
    {
        await using var db = await pg.CreateAsync();
        await AgeAsync(db, "30 days");
        using var guard = Guard(db, new ListLogger<RestoreHoldGuard>(), new Lifetime());
        await guard.StartingAsync(CancellationToken.None); // produção nova: migrou e só abriu dias depois

        await db.ExecAsync("DELETE FROM server_heartbeat");
        await guard.StartingAsync(CancellationToken.None);
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM server_heartbeat"));

        await db.NewUserAsync(100);
        await db.ExecAsync("DELETE FROM server_heartbeat");
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartingAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Without_the_production_profile_nothing_is_checked()
    {
        await using var db = await pg.CreateAsync();
        await db.NewUserAsync(100);
        await AgeAsync(db, "5 days");
        using var guard = new RestoreHoldGuard(new PersistenceOptions(), db.DataSource, new ListLogger<RestoreHoldGuard>(), new Lifetime());
        await guard.StartingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_running_api_beats_and_stops_when_the_database_goes_back_in_time_under_it()
    {
        await using var db = await pg.CreateAsync();
        await db.NewUserAsync(100);
        var life = new Lifetime();
        using var guard = Guard(db, new ListLogger<RestoreHoldGuard>(), life);
        await guard.StartingAsync(CancellationToken.None);
        await AgeAsync(db, "10 minutes");
        await guard.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && await OldAsync(db, "5 minutes"); i++) await Task.Delay(50);
        Assert.False(await OldAsync(db, "5 minutes")); // bateu
        Assert.False(life.Stopped.IsCompleted);

        await AgeAsync(db, "5 days");
        await life.Stopped.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await OldAsync(db, "4 days"));
        await guard.StopAsync(CancellationToken.None);
    }

    /// <summary>Um dump anterior à migração, restaurado e migrado hoje, também fica preso: a marca nasce da última atividade.</summary>
    [Fact]
    public async Task The_migration_takes_the_mark_from_the_last_activity_of_a_database_that_already_had_accounts()
    {
        await using var db = await pg.CreateAsync();
        await using (var ctx = new LimiarDbContext(LimiarDbContext.BuildOptions(db.DataSource)))
        {
            var migrator = ctx.GetService<IMigrator>();
            var before = ctx.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_RestoreHold")).Last();
            await migrator.MigrateAsync(before);
            await db.NewUserAsync(0);
            await db.ExecAsync("UPDATE users SET created_at = now() - interval '4 days', last_seen_at = now() - interval '3 days'");
            await migrator.MigrateAsync();
        }
        Assert.True(await OldAsync(db, "2 days"));
        using var guard = Guard(db, new ListLogger<RestoreHoldGuard>(), new Lifetime());
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartingAsync(CancellationToken.None));
    }

    private static RestoreHoldGuard Guard(PgDatabase db, ListLogger<RestoreHoldGuard> log, Lifetime life) =>
        new(new PersistenceOptions { EnforceProductionProfile = true }, db.DataSource, log, life) { Interval = TimeSpan.FromMilliseconds(100) };

    private static Task AgeAsync(PgDatabase db, string age) => db.ExecAsync($"UPDATE server_heartbeat SET beat_at = now() - interval '{age}'");

    private static async Task<bool> OldAsync(PgDatabase db, string age) =>
        await db.ScalarAsync($"SELECT count(*) FROM server_heartbeat WHERE beat_at < now() - interval '{age}'") == 1;

    private static Task<long> BeatAsync(PgDatabase db) => db.ScalarAsync("SELECT (extract(epoch FROM beat_at) * 1000000)::bigint FROM server_heartbeat");

    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Stopped => _stopped.Task;
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() => _stopped.TrySetResult();
    }
}
