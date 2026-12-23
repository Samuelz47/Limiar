using Limiar.Server.Tests.Persistence;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #191 (P-432 = SEC-R185-01), <c>docs/reviews/m4-191-192-security-review.md</c> (D-155): caminhos
/// indiretos até uma mão recente, com os papéis reais, além dos comandos diretos do <see cref="Review185RoleTests"/>.
/// </summary>
public sealed class Review191SecurityTests(DbRolesFixture fx) : IClassFixture<DbRolesFixture>
{
    private const string Protected = "23001"; // restrict_violation, do trigger
    private const string NoPrivilege = "42501";

    /// <summary>Todo caminho que chega à linha com o privilégio que a api tem para no trigger; os outros param no <c>GRANT</c>.</summary>
    [Theory]
    [InlineData("MERGE INTO hand_history h USING (SELECT 1) s ON h.hand_id = '{0}' WHEN MATCHED THEN DELETE", Protected)]
    [InlineData("WITH d AS (DELETE FROM hand_history WHERE hand_id = '{0}' RETURNING 1) SELECT count(*) FROM d", Protected)]
    [InlineData("DO $$ BEGIN DELETE FROM hand_history WHERE hand_id = '{0}'; END $$", Protected)]
    [InlineData("SET LOCAL search_path = pg_catalog; DELETE FROM public.hand_history WHERE hand_id = '{0}'", Protected)]
    [InlineData("SET LOCAL TimeZone = 'Pacific/Kiritimati'; SET LOCAL IntervalStyle = 'sql_standard'; DELETE FROM hand_history WHERE hand_id = '{0}'", Protected)]
    [InlineData("INSERT INTO hand_history SELECT * FROM hand_history WHERE hand_id = '{0}' ON CONFLICT (hand_id) DO UPDATE SET ended_at = 'epoch'", NoPrivilege)]
    [InlineData("MERGE INTO hand_history h USING (SELECT 1) s ON h.hand_id = '{0}' WHEN MATCHED THEN UPDATE SET ended_at = 'epoch'", NoPrivilege)]
    [InlineData("CREATE RULE r191 AS ON DELETE TO hand_history DO INSTEAD NOTHING", NoPrivilege)]
    [InlineData("CREATE TRIGGER a_r191 BEFORE DELETE ON hand_history FOR EACH ROW EXECUTE FUNCTION limiar_append_only()", NoPrivilege)]
    [InlineData("CREATE FUNCTION public.now() RETURNS timestamptz LANGUAGE sql AS 'SELECT ''infinity''::timestamptz'", NoPrivilege)]
    [InlineData("CREATE TEMP TABLE hand_history (hand_id uuid)", NoPrivilege)]
    [InlineData("DROP FUNCTION limiar_keep_recent_hands() CASCADE", NoPrivilege)]
    [InlineData("SET ROLE limiar_owner", NoPrivilege)]
    public async Task SEC_R191_no_indirect_path_reaches_a_recent_hand(string sql, string expected)
    {
        var id = Guid.NewGuid();
        await using var app = await OpenAsync(fx.AppConnectionString);
        await ExecAsync(app, $$"""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            VALUES ('{{id}}', 'R191', 'rookie', 1, 9, now() - interval '8 days', now() - interval '6 days 23 hours', '{"events":[]}')
            """);

        await using (var tx = await app.BeginTransactionAsync())
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, sql.Replace("{0}", id.ToString(), StringComparison.Ordinal)));
            Assert.Equal(expected, denied.SqlState);
        }
        Assert.Equal(1L, await ScalarAsync(app, $"SELECT count(*) FROM hand_history WHERE hand_id = '{id}' AND ended_at < now()"));
    }

    /// <summary>
    /// O trigger é do dono, está ligado para toda sessão comum e não roda com o privilégio dele. Nenhuma chave estrangeira toca a
    /// tabela, então não há <c>CASCADE</c>. <c>ended_at</c> nulo escaparia da condição, e a coluna não aceita nulo.
    /// </summary>
    [Fact]
    public async Task SEC_R191_the_trigger_belongs_to_the_owner_and_nothing_cascades_into_the_table()
    {
        await using var super = await OpenAsync(fx.SuperuserConnectionString);
        Assert.Equal("O|limiar_owner|limiar_owner|false|true|0", await ScalarAsync(super, """
            SELECT concat_ws('|', t.tgenabled, pg_get_userbyid(c.relowner), pg_get_userbyid(p.proowner), p.prosecdef::text,
                (SELECT attnotnull::text FROM pg_attribute WHERE attrelid = c.oid AND attname = 'ended_at'),
                (SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND c.oid IN (conrelid, confrelid)))
            FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_proc p ON p.oid = t.tgfoid
            WHERE t.tgname = 'hand_history_keep_recent'
            """));
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var c = new NpgsqlConnection(connectionString);
        await c.OpenAsync();
        return c;
    }

    private static async Task ExecAsync(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        return await cmd.ExecuteScalarAsync();
    }
}
