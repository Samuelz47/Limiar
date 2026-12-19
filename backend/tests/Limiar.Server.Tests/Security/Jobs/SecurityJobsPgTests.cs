using Limiar.Server.Ads;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tests.Persistence;
using Npgsql;
using NpgsqlTypes;
using static Limiar.Server.Tests.Security.Jobs.SyntheticHands;

namespace Limiar.Server.Tests.Security.Jobs;

/// <summary>
/// M4-T13 com PostgreSQL real: o job lê <c>hand_history</c>/<c>users</c>/<c>chip_ledger</c>, grava uma flag por regra de
/// 04 A5, não repete a flag na rodada seguinte (deduplicação na janela) e não bane ninguém (<c>users.status</c> intacto).
/// </summary>
[Collection("pg")]
public sealed class SecurityJobsPgTests(PgContainerFixture pg)
{
    [Fact]
    public async Task Every_A5_rule_flags_its_synthetic_fixture_once_and_nobody_is_banned()
    {
        await using var db = await pg.CreateAsync();
        var a = Guid.Parse(await db.NewUserAsync(1000));
        var b = Guid.Parse(await db.NewUserAsync(1000));
        var c = Guid.Parse(await db.NewUserAsync(1000));
        var d = Guid.Parse(await db.NewUserAsync(1000));
        var now = DateTimeOffset.UtcNow;

        // chip dumping: 5 folds fortes de A para B nas últimas horas
        for (var i = 0; i < 5; i++)
            await InsertHand(db, h => BBetsAFolds(h, a.ToString(), b.ToString(), Strong), now.AddMinutes(-10 * (i + 1)));
        // soft play: C e D dividem 20 mãos sem aumento (outro par: entre A e B houve aposta)
        for (var i = 0; i < 20; i++)
            await InsertHand(db, h => BothCheck(h, c.ToString(), d.ToString()), now.AddMinutes(-60 - i));
        // AFK farming: A sai por tempo em 12 mãos há 2 dias → 12 de 17 mãos de A em 7 dias (70,6%)
        for (var i = 0; i < 12; i++)
            await InsertHand(db, h => BBetsAFolds(h, a.ToString(), b.ToString(), Weak, autoFold: true, afkRemoved: true), now.AddDays(-2).AddMinutes(-i));
        // mão antiga, sem `seats` (antes da M4-T13): pulada sem erro
        await InsertHand(db, _ => """{"events":[]}""", now.AddHours(-1));
        // multi-conta: 4 contas da mesma rede /24 com bônus de cadastro
        for (var i = 0; i < 4; i++)
        {
            var u = await db.NewUserAsync(2000);
            await db.ExecAsync($"UPDATE users SET signup_net_hash = '\\x0a0b0c'::bytea WHERE id = '{u}'");
        }

        var ssv = new SsvSignalCollector();
        ssv.Rejected(SsvVerdict.BadSignature);
        var jobs = new SecurityJobsService(new PgSecurityJobStore(db.DataSource), ssv, new SecurityJobsOptions(), Weights, TimeProvider.System);

        var first = await jobs.RunOnceAsync(CancellationToken.None);
        Assert.Equal(37, first.Hands); // 5 + 20 + 12; a sem `seats` nem é lida
        Assert.Equal(0, first.BadSummaries);

        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'chip_dump_suspect' AND user_id = '{a}' AND details->>'to' = '{b}'"));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM security_flags WHERE kind = 'soft_play_suspect'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'afk_farm' AND user_id = '{a}' AND details->>'role' = 'removed'"));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM security_flags WHERE kind = 'guest_farm' AND user_id IS NULL AND details->>'basis' = 'net' AND (details->>'count')::int = 4"));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM security_flags WHERE kind = 'ssv_invalid' AND details->>'source' = 'signature'"));

        // A rodada seguinte (1 h depois, mesmas janelas) não repete nada; o SSV sem eventos novos não grava.
        var second = await jobs.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, second.Inserted);
        Assert.Equal(first.Inserted, (int)await db.ScalarAsync("SELECT count(*) FROM security_flags"));

        // Nenhum ban automático (04 A5): todas as contas seguem ativas.
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM users WHERE status <> 'active'"));
    }

    private static async Task InsertHand(PgDatabase db, Func<Guid, string> summary, DateTimeOffset endedAt)
    {
        var id = Guid.NewGuid();
        await using var cmd = db.DataSource.CreateCommand("""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            VALUES ($1, 'T1', 'rookie', 1, $2, $3, $3, $4)
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue((short)Limit);
        cmd.Parameters.AddWithValue(endedAt);
        cmd.Parameters.Add(new NpgsqlParameter { Value = summary(id), NpgsqlDbType = NpgsqlDbType.Jsonb });
        await cmd.ExecuteNonQueryAsync();
    }
}
