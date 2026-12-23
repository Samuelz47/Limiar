using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Limiar.Persistence.Tests;

/// <summary>
/// M4-T2 (D-051): o que a migração <c>LedgerOperations</c> acrescenta a 03 §5 existe no banco — índices da
/// <c>INV-02-LEDGER</c>, UNIQUE e CHECK em ação (as listas completas estão em <see cref="SchemaTests"/>), triggers append-only (P-71) — e a
/// migração desce e sobe de novo. O comportamento (replay, estorno, recovery) é testado em <c>Limiar.Server.Tests</c>.
/// </summary>
public sealed class LedgerSchemaTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("ix_ledger_ref", "CREATE INDEX ix_ledger_ref ON public.chip_ledger USING btree (ref_id)")]
    [InlineData("ix_house_ledger_ref", "CREATE INDEX ix_house_ledger_ref ON public.house_ledger USING btree (ref_id)")]
    [InlineData("house_ledger_idempotency_key_key", "CREATE UNIQUE INDEX house_ledger_idempotency_key_key ON public.house_ledger USING btree (idempotency_key)")]
    [InlineData("wallet_operations_pkey", "CREATE UNIQUE INDEX wallet_operations_pkey ON public.wallet_operations USING btree (idempotency_key)")]
    public async Task Ledger_index_exists(string name, string definition)
    {
        var rows = await pg.QueryAsync($"SELECT indexdef FROM pg_indexes WHERE schemaname='public' AND indexname='{name}'", r => r.GetString(0));
        Assert.Equal(definition, Assert.Single(rows));
    }

    [Fact]
    public async Task Append_only_triggers_exist()
    {
        var rows = await pg.QueryAsync(
            "SELECT tgname FROM pg_trigger WHERE NOT tgisinternal ORDER BY 1", r => r.GetString(0));
        Assert.Equal(new[]
        {
            "chip_ledger_append_only", "chip_ledger_no_truncate", "hand_history_keep_recent", "house_ledger_append_only",
            "house_ledger_no_truncate",
            "wallet_operations_guard", "wallet_operations_no_truncate",
        }, rows.ToArray());
    }

    [Fact]
    public async Task House_ledger_refuses_unknown_reasons_and_repeated_keys()
    {
        var bad = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecAsync(
            "INSERT INTO house_ledger (tier, delta, balance_after, reason, ref_id, idempotency_key) VALUES ('rookie', -1, -1, 'gift', 't', 'x1')"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, bad.SqlState);
        await pg.ExecAsync("INSERT INTO house_ledger (tier, delta, balance_after, reason, ref_id, idempotency_key) VALUES ('rookie', -1, -1, 'bot_buyin', 't', 'x2')");
        var dup = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecAsync(
            "INSERT INTO house_ledger (tier, delta, balance_after, reason, ref_id, idempotency_key) VALUES ('rookie', -1, -2, 'bot_buyin', 't', 'x2')"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dup.SqlState);
    }

    [Fact]
    public async Task Migration_goes_down_and_up_again()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        var last = db.Database.GetMigrations().Last();
        var ledger = db.Database.GetMigrations().Single(m => m.EndsWith("_LedgerOperations", StringComparison.Ordinal));
        var previous = db.Database.GetMigrations().TakeWhile(m => m != ledger).Last();
        try
        {
            await migrator.MigrateAsync(previous);
            Assert.Empty(await pg.QueryAsync("SELECT tgname FROM pg_trigger WHERE NOT tgisinternal", r => r.GetString(0)));
            Assert.Empty(await pg.QueryAsync("SELECT 1 FROM pg_tables WHERE tablename IN ('house_ledger','wallet_operations')", r => r.GetInt32(0)));
        }
        finally
        {
            await migrator.MigrateAsync(last);
        }
        Assert.Equal(7, (await pg.QueryAsync("SELECT tgname FROM pg_trigger WHERE NOT tgisinternal", r => r.GetString(0))).Count);
    }
}
