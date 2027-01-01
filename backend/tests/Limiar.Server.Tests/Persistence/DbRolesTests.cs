using System.Security.Cryptography;
using Limiar.Bots;
using Limiar.Persistence;
using Limiar.Server.Ads;
using Limiar.Server.Persistence;
using Limiar.Server.Security.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// Um PostgreSQL 17 configurado como a infra de produção/staging (M4-T15, P-86, SEC-M4L-05, condição da D-052): roda os
/// scripts REAIS de <c>infra/postgres</c> (<c>roles.sql</c> → migrações como <c>limiar_owner</c> → <c>grants.sql</c>), sem cópia
/// no teste, e entrega as connection strings dos dois papéis.
/// </summary>
public sealed class DbRolesFixture : IAsyncLifetime
{
    public const string OwnerPassword = "owner-test-0123456789";
    public const string AppPassword = "app-test-0123456789";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public string AppConnectionString { get; private set; } = "";
    public string OwnerConnectionString { get; private set; } = "";
    public string SuperuserConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var infra = Path.Combine(RepoRoot(), "infra", "postgres");
        await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(infra, "roles.sql")), "/tmp/roles.sql");
        await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(infra, "grants.sql")), "/tmp/grants.sql");

        await Psql("postgres", "postgres", "-v", $"owner_pw={OwnerPassword}", "-v", $"app_pw={AppPassword}", "-f", "/tmp/roles.sql");

        string For(string user, string password, string database = "limiar") =>
            new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
            { Database = database, Username = user, Password = password }.ConnectionString;
        SuperuserConnectionString = For("postgres", "postgres");
        OwnerConnectionString = For("limiar_owner", OwnerPassword);
        AppConnectionString = For("limiar_app", AppPassword);

        // As migrações vêm do EF, aplicadas pelo limiar_owner (o passo `migrate` do deploy usa o script gerado das mesmas).
        await using (var ds = LimiarDbContext.CreateDataSource(OwnerConnectionString))
        await using (var db = new LimiarDbContext(LimiarDbContext.BuildOptions(ds)))
            await db.Database.MigrateAsync();
        await Psql("limiar_owner", "limiar", "-f", "/tmp/grants.sql");
        NpgsqlConnection.ClearAllPools();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    private async Task Psql(string user, string database, params string[] args)
    {
        var cmd = new List<string> { "psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", user, "-d", database };
        cmd.AddRange(args);
        var r = await _container.ExecAsync(cmd);
        if (r.ExitCode != 0) throw new InvalidOperationException($"psql falhou ({r.ExitCode}): {r.Stderr}");
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "infra", "postgres", "roles.sql"))) return d.FullName;
        throw new DirectoryNotFoundException("infra/postgres/roles.sql não encontrado acima de " + AppContext.BaseDirectory);
    }
}

/// <summary>
/// Papéis do banco (SEC-M4L-05): a api conecta como <c>limiar_app</c>, que não é dono das tabelas. O append-only do ledger é
/// um trigger, e quem é dono pode desligá-lo (<c>D_051_…</c> provou); por isso a conta da api não pode ser dona, não pode
/// <c>TRUNCATE</c>, não pode criar objeto e só atualiza as colunas que o código atualiza.
/// </summary>
public sealed class DbRolesTests(DbRolesFixture fx) : IClassFixture<DbRolesFixture>
{
    private const string InsufficientPrivilege = "42501";

    // ---------------------------------------------------------------------------- o que o limiar_app NÃO pode

    [Theory]
    // desligar ou trocar o trigger append-only (o ataque da SEC-M4L-05)
    [InlineData("ALTER TABLE chip_ledger DISABLE TRIGGER chip_ledger_append_only")]
    [InlineData("ALTER TABLE chip_ledger DISABLE TRIGGER ALL")]
    [InlineData("ALTER TABLE chip_ledger DISABLE TRIGGER USER")]
    [InlineData("ALTER TABLE chip_ledger ENABLE REPLICA TRIGGER chip_ledger_append_only")]
    [InlineData("ALTER TABLE house_ledger DISABLE TRIGGER ALL")]
    [InlineData("ALTER TABLE wallet_operations DISABLE TRIGGER ALL")]
    [InlineData("DROP TRIGGER chip_ledger_append_only ON chip_ledger")]
    [InlineData("DROP TRIGGER chip_ledger_no_truncate ON chip_ledger")]
    [InlineData("CREATE OR REPLACE FUNCTION limiar_append_only() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$")]
    [InlineData("SET session_replication_role = replica")]
    // TRUNCATE (o trigger de TRUNCATE existe, mas o privilégio nem é concedido)
    [InlineData("TRUNCATE chip_ledger")]
    [InlineData("TRUNCATE house_ledger")]
    [InlineData("TRUNCATE wallet_operations")]
    [InlineData("TRUNCATE wallets CASCADE")]
    [InlineData("TRUNCATE table_escrow")]
    [InlineData("TRUNCATE users CASCADE")]
    // esquema
    [InlineData("DROP TABLE chip_ledger")]
    [InlineData("DROP TABLE wallets CASCADE")]
    [InlineData("ALTER TABLE chip_ledger ADD COLUMN x int")]
    [InlineData("ALTER TABLE wallets DROP CONSTRAINT wallets_balance_check")]
    [InlineData("CREATE TABLE public.intruso (i int)")]
    [InlineData("CREATE TRIGGER intruso BEFORE INSERT ON wallets FOR EACH ROW EXECUTE FUNCTION limiar_append_only()")]
    [InlineData("CREATE INDEX intruso ON users (created_at)")]
    // privilégios e atributos do próprio papel
    [InlineData("ALTER ROLE limiar_app SUPERUSER")]
    [InlineData("ALTER TABLE chip_ledger OWNER TO limiar_app")]
    // DML que o ledger e as colunas sem grant não admitem
    [InlineData("UPDATE chip_ledger SET delta = delta")]
    [InlineData("DELETE FROM chip_ledger")]
    [InlineData("UPDATE house_ledger SET delta = delta")]
    [InlineData("DELETE FROM house_ledger")]
    [InlineData("DELETE FROM wallet_operations")]
    [InlineData("UPDATE wallet_operations SET amount = amount")]
    [InlineData("UPDATE wallets SET user_id = user_id")]
    [InlineData("DELETE FROM wallets")]
    [InlineData("UPDATE users SET display_name = display_name")]
    [InlineData("UPDATE users SET status = 'active'")]
    [InlineData("DELETE FROM users")]
    [InlineData("UPDATE refresh_tokens SET token_hash = token_hash")]
    [InlineData("UPDATE table_escrow SET tier = tier")]
    [InlineData("UPDATE hand_history SET summary = summary")]
    [InlineData("TRUNCATE hand_history")]
    [InlineData("UPDATE ad_sessions SET user_id = user_id")]
    [InlineData("UPDATE ad_sessions SET expires_at = expires_at")]
    [InlineData("DELETE FROM ad_sessions")]
    // flags de 04 A5 (M4-T13): a api só grava e lê; editar ou apagar uma flag é da revisão manual, fora da api
    [InlineData("UPDATE security_flags SET kind = kind")]
    [InlineData("DELETE FROM security_flags")]
    [InlineData("TRUNCATE security_flags")]
    [InlineData("UPDATE server_heartbeat SET beat_at = now()")]
    [InlineData("DELETE FROM server_heartbeat")]
    [InlineData("INSERT INTO restore_releases (kind, lists_checked, forced, operator, reason) VALUES ('parada', true, false, 'x', 'x')")]
    // moderação do social (S1-T10, MOD-10): nem ler o registro, nem decidir, nem suspender, nem mexer na trava do nick
    [InlineData("SELECT 1 FROM social_moderation")]
    [InlineData("SELECT 1 FROM social_moderation_active")]
    [InlineData("SELECT 1 FROM social_reports_open")]
    [InlineData("SELECT 1 FROM social_moderation_expired")]
    [InlineData("SELECT limiar_purge_moderation(1)")]
    [InlineData("INSERT INTO social_moderation (report_id, action, operator, reason) VALUES (gen_random_uuid(), 'no_action', 'x', 'x')")]
    [InlineData("UPDATE social_moderation SET nickname = NULL")]
    [InlineData("DELETE FROM social_moderation")]
    [InlineData("TRUNCATE social_moderation")]
    [InlineData("ALTER TABLE social_moderation DISABLE TRIGGER ALL")]
    [InlineData("UPDATE users SET social_suspended_until = NULL")]
    [InlineData("UPDATE users SET nickname_locked_until = NULL")]
    [InlineData("SELECT nickname FROM social_reports")]
    [InlineData("UPDATE social_reports SET reason = 'other'")]
    [InlineData("DELETE FROM social_reports")]
    // partida privada (S1-T7b, PRV-25): limiar_app nunca apaga nem edita chave/dono das 3 tabelas
    [InlineData("DELETE FROM private_table_entries")]
    [InlineData("UPDATE private_table_entries SET entry_via = 'host'")]
    [InlineData("TRUNCATE private_table_entries")]
    [InlineData("DELETE FROM private_pair_daily")]
    [InlineData("UPDATE private_pair_daily SET user_low = user_high")]
    [InlineData("TRUNCATE private_pair_daily")]
    [InlineData("DELETE FROM private_bot_daily")]
    [InlineData("UPDATE private_bot_daily SET day_utc = current_date")]
    [InlineData("TRUNCATE private_bot_daily")]
    [InlineData("SET ROLE limiar_owner")]
    [InlineData("SELECT 1 FROM \"__EFMigrationsHistory\"")]
    public async Task The_api_role_is_refused(string sql)
    {
        await using var conn = new NpgsqlConnection(fx.AppConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync(); // se algo passasse, o rollback não deixa rastro
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal(InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task The_api_role_cannot_grant_itself_more()
    {
        // GRANT de quem não é dono e não tem grant option não dá erro (só WARNING), mas também não concede nada.
        await using var conn = new NpgsqlConnection(fx.AppConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var grant = new NpgsqlCommand("GRANT ALL ON chip_ledger TO limiar_app", conn, tx)) await grant.ExecuteNonQueryAsync();
        await using var check = new NpgsqlCommand("""
            SELECT has_table_privilege('limiar_app', 'chip_ledger', 'UPDATE') OR has_table_privilege('limiar_app', 'chip_ledger', 'DELETE')
                OR has_table_privilege('limiar_app', 'chip_ledger', 'TRUNCATE') OR has_table_privilege('limiar_app', 'chip_ledger', 'TRIGGER')
            """, conn, tx);
        Assert.False((bool)(await check.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task The_owner_could_disable_the_trigger_which_is_why_the_api_never_connects_as_owner()
    {
        await using var conn = new NpgsqlConnection(fx.OwnerConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand("ALTER TABLE chip_ledger DISABLE TRIGGER chip_ledger_append_only", conn, tx);
        await cmd.ExecuteNonQueryAsync(); // o limite conhecido da D-051; o rollback desfaz
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task Roles_have_no_special_attributes_and_the_database_belongs_to_the_owner()
    {
        var rows = await Query(fx.SuperuserConnectionString, """
            SELECT rolname::text, rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls, rolcanlogin
            FROM pg_roles WHERE rolname IN ('limiar_owner', 'limiar_app') ORDER BY 1
            """, r => (r.GetString(0), r.GetBoolean(1) || r.GetBoolean(2) || r.GetBoolean(3) || r.GetBoolean(4) || r.GetBoolean(5), r.GetBoolean(6)));
        Assert.Equal([("limiar_app", false, true), ("limiar_owner", false, true)], rows);

        Assert.Equal(["limiar_owner"], await Query(fx.SuperuserConnectionString,
            "SELECT pg_get_userbyid(datdba)::text FROM pg_database WHERE datname = 'limiar'", r => r.GetString(0)));
        Assert.Equal([0L], await Query(fx.SuperuserConnectionString,
            "SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tableowner <> 'limiar_owner'", r => r.GetInt64(0)));
        Assert.Equal([(false, false, false, true)], await Query(fx.SuperuserConnectionString, """
            SELECT has_schema_privilege('limiar_app', 'public', 'CREATE'),
                   has_database_privilege('limiar_app', 'limiar', 'CREATE'),
                   has_database_privilege('limiar_app', 'limiar', 'TEMPORARY'),
                   has_database_privilege('limiar_app', 'limiar', 'CONNECT')
            """, r => (r.GetBoolean(0), r.GetBoolean(1), r.GetBoolean(2), r.GetBoolean(3))));
    }

    // ---------------------------------------------------------------------------- o que o limiar_app PODE (matriz)

    /// <summary>Privilégios de tabela e colunas com UPDATE que o código usa hoje. Tabela nova precisa de uma linha aqui e no grants.sql.</summary>
    private static readonly Dictionary<string, (string Table, string[] UpdateColumns)> Expected = new()
    {
        ["users"] = ("SELECT,INSERT", ["last_seen_at", "nickname", "nickname_next_change_at", "previous_nickname", "previous_nickname_until", "rules_accepted_at"]),
        ["social_history"] = ("SELECT,INSERT", ["expires_at", "refused"]),
        ["friend_codes"] = ("SELECT,INSERT", ["code"]),
        ["friend_requests"] = ("SELECT,INSERT,DELETE", ["hidden", "rotated"]),
        ["friendships"] = ("SELECT,INSERT,DELETE", []),
        ["user_blocks"] = ("SELECT,INSERT,DELETE", []),
        ["social_reports"] = ("INSERT", []),
        ["room_encounters"] = ("SELECT,INSERT", ["expires_at"]), // S1-T12 (D-325)
        ["room_quotas"] = ("SELECT,INSERT", ["links", "rooms", "since"]),
        ["room_invites"] = ("SELECT,INSERT", ["closed_at", "outcome"]),
        ["social_mutes"] = ("SELECT,INSERT,DELETE", []),
        ["push_preferences"] = ("SELECT,INSERT", ["invites_enabled", "show_nickname"]),
        ["push_devices"] = ("SELECT,INSERT,DELETE", ["device_hash", "environment", "last_used_at", "platform", "user_id"]),
        ["private_table_entries"] = ("SELECT,INSERT", []), // S1-T7b (03 §3.12.8): só leitura e inserção; purga é do dono
        ["private_pair_daily"] = ("SELECT,INSERT", ["flow_high_to_low", "flow_low_to_high", "hands", "updated_at"]),
        ["private_bot_daily"] = ("SELECT,INSERT", ["hands", "net_vs_bots", "updated_at"]),
        ["social_moderation"] = ("", []), // S1-T10: só o limiar_owner, pelos comandos do PO
        ["auth_identities"] = ("SELECT,INSERT", []),
        ["refresh_tokens"] = ("SELECT,INSERT", ["replaced_by", "revoked_at", "revoked_reason"]), // M4-T25 (D-053/D-057)
        ["signup_marks"] = ("SELECT", ["release_on"]), // M4-T33 (D-177); INSERT só de subject_hash (SEC-R240-03, DEL-09)
        ["wallets"] = ("SELECT,INSERT", ["balance", "updated_at"]),
        ["chip_ledger"] = ("SELECT,INSERT", []),
        ["house_ledger"] = ("SELECT,INSERT", []),
        ["house_accounts"] = ("SELECT,INSERT", ["balance"]),
        ["table_escrow"] = ("SELECT,INSERT,DELETE", ["hand_number", "stack", "updated_at"]),
        ["wallet_operations"] = ("SELECT,INSERT", ["balance_after", "outcome", "updated_at"]),
        ["daily_rewards_log"] = ("SELECT,INSERT", []),
        ["hand_history"] = ("SELECT,INSERT,DELETE", []), // DELETE: retenção de 30 dias (P-80)
        ["cosmetics"] = ("SELECT", []), // M4-T9 (P-99)
        ["user_cosmetics"] = ("SELECT,INSERT", []),
        ["user_equipped"] = ("SELECT,INSERT", ["avatar_id", "card_back_id", "table_theme_id"]),
        ["ad_sessions"] = ("SELECT,INSERT", ["used_at"]), // M4-T7 (P-99)
        ["security_flags"] = ("SELECT,INSERT", []), // M4-T13 (P-99)
        ["purchase_intents"] = ("SELECT,INSERT", []), // M4-T39 (D-208)
        ["purchases"] = ("SELECT,INSERT",
        [
            "alerts_due", "alerts_sent", "consumed_at", "country", "credited_at", "currency", "debt", "partial_refund", "pending_seen_at",
            "presented_at", "presented_by", "presented_by_others", "price_micros",
            "purchase_token", "purchased_at", "refund_count", "refund_debited", "refund_requested_at", "refund_strike", "refund_via", "refunded_at",
            "reject_reason", "released_at", "state", "store_checked_at", "store_refunded_at", "store_transaction_id", "swap_debt", "token_hash",
        ]),
        ["purchase_settings"] = ("SELECT", ["sales_enabled", "sandbox_until", "updated_at"]),
        ["server_heartbeat"] = ("SELECT", []), // P-572: a batida é pela limiar_heartbeat(); a api não abre a própria trava
        ["restore_releases"] = ("", []),
        // Sem acesso (a api não migra). Tabela nova nasce aqui até a task que cria o código conceder em grants.sql.
        ["__EFMigrationsHistory"] = ("", []),
    };

    [Fact]
    public async Task The_privilege_matrix_is_exactly_what_the_code_needs_and_every_table_has_a_decision()
    {
        var tables = await Query(fx.SuperuserConnectionString,
            "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public' ORDER BY 1", r => r.GetString(0));
        Assert.Equal(Expected.Keys.Order(StringComparer.Ordinal), tables.Order(StringComparer.Ordinal));

        string[] privileges = ["SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER"];
        foreach (var table in tables)
        {
            var granted = new List<string>();
            foreach (var p in privileges)
            {
                var has = (await Query(fx.SuperuserConnectionString,
                    $"SELECT has_table_privilege('limiar_app', quote_ident('{table}'), '{p}')", r => r.GetBoolean(0))).Single();
                if (has) granted.Add(p);
            }
            var columns = await Query(fx.SuperuserConnectionString, $"""
                SELECT a.attname::text FROM pg_attribute a
                WHERE a.attrelid = quote_ident('{table}')::regclass AND a.attnum > 0 AND NOT a.attisdropped
                  AND has_column_privilege('limiar_app', a.attrelid, a.attnum, 'UPDATE') ORDER BY 1
                """, r => r.GetString(0));

            var (expectedTable, expectedColumns) = Expected[table];
            Assert.True(string.Join(",", granted) == expectedTable, $"{table}: privilégios de tabela {string.Join(",", granted)}, esperado {expectedTable}");
            Assert.True(columns.SequenceEqual(expectedColumns.Order(StringComparer.Ordinal)),
                $"{table}: UPDATE em ({string.Join(",", columns)}), esperado ({string.Join(",", expectedColumns)})");
        }
    }

    // ---------------------------------------------------------------------------- o código real roda como limiar_app

    [Fact]
    public async Task Every_write_path_of_the_real_services_works_as_the_api_role()
    {
        await using var ds = LimiarDbContext.CreateDataSource(fx.AppConnectionString);
        var auth = new PgAuthStore(ds);
        var rewards = new PgRewardsStore(ds);
        var ledger = new LedgerService(ds);
        static byte[] Hash() => RandomNumberGenerator.GetBytes(32);

        // Auth guest: users + auth_identities + wallets + chip_ledger(signup_grant) + refresh_tokens; rotação (UPDATE colunas).
        var first = Hash();
        var signup = await auth.CreateGuestAsync(new GuestSignup(
            Hash(), Hash(), Hash(), "Veloz_Lobo_123", 2000, 3, TimeSpan.FromHours(24), first, TimeSpan.FromDays(180)));
        Assert.Equal(GuestSignupStatus.Created, signup.Status);
        var user = signup.UserId;
        var second = Hash();
        Assert.Equal(RefreshStatus.Rotated, (await auth.RotateRefreshAsync(first, second, TimeSpan.FromDays(180))).Status);
        // M4-T25: repetição na janela de 60 s (revoga o sucessor e aponta o novo) e reuso (revoga todos com motivo).
        var third = Hash();
        Assert.True((await auth.RotateRefreshAsync(first, third, TimeSpan.FromDays(180))).InReuseWindow);
        Assert.Equal(RefreshStatus.ReuseDetected, (await auth.RotateRefreshAsync(second, Hash(), TimeSpan.FromDays(180))).Status);
        var refreshed = Hash();
        await using (var conn = await ds.OpenConnectionAsync())
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO refresh_tokens (user_id, token_hash, expires_at) VALUES ($1, $2, now() + interval '1 day')", conn))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = signup.UserId });
            cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = refreshed });
            await cmd.ExecuteNonQueryAsync();
        }
        Assert.Equal(RefreshStatus.Rotated, (await auth.RotateRefreshAsync(refreshed, Hash(), TimeSpan.FromDays(180))).Status);

        // Login diário: daily_rewards_log + wallets(balance, updated_at) + chip_ledger(daily_login).
        var claim = await rewards.ClaimAsync(user, new DateOnly(2026, 12, 16), [200, 250, 300, 400, 500, 650, 1000]);
        Assert.Equal(DailyClaimStatus.Claimed, claim.Status);
        Assert.Equal(2200, claim.Balance);

        // Rewarded (M4-T7): ad_sessions (INSERT, SELECT … FOR UPDATE, UPDATE used_at) + daily_rewards_log + wallets + chip_ledger(ad_reward).
        var ads = new PgAdsStore(ds);
        var limits = new AdLimits(3, 300, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(30));
        var now = DateTimeOffset.UtcNow;
        var session = await ads.CreateSessionAsync(user, now, limits);
        Assert.Equal(AdSessionStatus.Created, session.Status);
        var credit = await ads.CreditAsync(new AdCreditClaim("roles-tx-1", user, session.Nonce), now.AddSeconds(5), limits);
        Assert.Equal((AdCreditStatus.Credited, 2500L), (credit.Status, credit.Balance));
        Assert.Equal(AdCreditStatus.Duplicate, (await ads.CreditAsync(new AdCreditClaim("roles-tx-1", user, session.Nonce), now.AddSeconds(6), limits)).Status);
        Assert.Equal(1, (await ads.GetStateAsync(user, DateOnly.FromDateTime(now.UtcDateTime))).UsedToday);

        // Escrow e carteira: buy-in, recompra, fim de mão, cash-out, estorno e crash recovery.
        await SeedHouse("mid", 100_000);
        Assert.Equal(LedgerStatus.Ok, (await ledger.BuyInAsync("T1", 0, RoomTier.Mid, LedgerOwner.User(user), 600, "buyin:t1:0")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.BuyInAsync("T1", 1, RoomTier.Mid, LedgerOwner.Bot, 600, "botbuyin:t1:1")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.TopUpAsync("T1", 0, 100, "rebuy:a")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.TopUpAsync("T1", 0, 50, "rebuy:b")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.RevertTopUpAsync("T1", 0, 50, "rebuy:b", "TABLE_REFUSED")).Status); // estorno
        Assert.Equal(2, await ledger.PersistHandAsync("T1", 1, [(0, 650), (1, 450)]));
        Assert.Equal(LedgerStatus.Ok, (await ledger.CashOutAsync("T1", 0, 650, "cashout:t1:0:1")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.CashOutAsync("T1", 1, 450, "botcashout:t1:1:1")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.BuyInAsync("T2", 3, RoomTier.Mid, LedgerOwner.User(user), 200, "buyin:t2:3")).Status);
        Assert.Equal(1, (await ledger.RecoverEscrowAsync()).Refunded);

        // M4-T25: conferência do id de mesa no banco (SEC-M4L-02) e trava de instância única (SEC-M4L-03).
        Assert.True(await ledger.IsTableIdUsedAsync("T1"));
        Assert.False(await ledger.IsTableIdUsedAsync("T9"));
        var instanceLock = new InstanceLock(ds, new InstanceLockOptions { WaitSeconds = 0 }, NullLogger<InstanceLock>.Instance);
        await instanceLock.StartingAsync(CancellationToken.None);
        Assert.True(instanceLock.Held);
        await instanceLock.DisposeAsync();

        // hand_history: INSERT … ON CONFLICT (hand_id) DO NOTHING, pelo worker real.
        var worker = new PersistenceWorker(ds, NullLogger<PersistenceWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        var hand = new HandRecord(Guid.NewGuid(), "T1", "mid", 1, 9, 1_000, 31_000, """{"events":[]}""");
        Assert.True(worker.TryEnqueue(hand));
        Assert.True(worker.TryEnqueue(hand)); // mesma mão: o ON CONFLICT descarta
        for (var i = 0; i < 100 && worker.Written < 2; i++) await Task.Delay(50);
        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(0, worker.Dropped);

        Assert.Equal([1L], await Query(fx.SuperuserConnectionString, "SELECT count(*) FROM hand_history", r => r.GetInt64(0)));

        // Retenção (P-80): a mão acima é de 1970, então o job a apaga com o DELETE concedido.
        var retention = new HandHistoryRetentionService(ds, new HandHistoryRetentionOptions(), TimeProvider.System);
        Assert.Equal(1, await retention.RunOnceAsync(CancellationToken.None));
        Assert.Equal([0L], await Query(fx.SuperuserConnectionString, "SELECT count(*) FROM hand_history", r => r.GetInt64(0)));

        // Jobs de 04 A5 (M4-T13, P-99): leem hand_history, users e chip_ledger e gravam security_flags (SELECT da
        // deduplicação + INSERT), sem nenhum UPDATE: a flag não bane.
        var signals = new SsvSignalCollector();
        signals.Rejected(SsvVerdict.BadSignature);
        signals.Refused(user.ToString(), "UNKNOWN_NONCE");
        var jobs = new SecurityJobsService(new PgSecurityJobStore(ds), signals, new SecurityJobsOptions(), new StrengthWeights(0.4, 0.6),
            TimeProvider.System);
        Assert.Equal(2, (await jobs.RunOnceAsync(CancellationToken.None)).Inserted);
        Assert.Equal(["active"], await Query(fx.SuperuserConnectionString, $"SELECT status FROM users WHERE id = '{user}'", r => r.GetString(0)));
        // Conservação (regra de ouro 6): carteira = Σ lançamentos da conta; escrow vazio depois do recovery.
        Assert.Equal([(true, 0L)], await Query(fx.SuperuserConnectionString, $"""
            SELECT (SELECT balance FROM wallets WHERE user_id = '{user}') = (SELECT SUM(delta) FROM chip_ledger WHERE user_id = '{user}'),
                   (SELECT COALESCE(SUM(stack), 0) FROM table_escrow)::bigint
            """, r => (r.GetBoolean(0), r.GetInt64(1))));

        async Task SeedHouse(string tier, long balance)
        {
            await using var o = new NpgsqlConnection(fx.OwnerConnectionString);
            await o.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                $"INSERT INTO house_accounts (tier, balance) VALUES ('{tier}', {balance}) ON CONFLICT (tier) DO UPDATE SET balance = EXCLUDED.balance", o);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    // ---------------------------------------------------------------------------- guard do perfil de produção

    [Theory]
    [InlineData("app", true, null)]
    [InlineData("owner", false, "dona das tabelas")]
    [InlineData("super", false, "superusuário")]
    public async Task The_production_profile_guard_accepts_only_the_least_privileged_role(string who, bool ok, string? messagePart)
    {
        var cs = who switch { "app" => fx.AppConnectionString, "owner" => fx.OwnerConnectionString, _ => fx.SuperuserConnectionString };
        await using var ds = LimiarDbContext.CreateDataSource(cs);
        var guard = new PersistenceProfileGuard(
            new PersistenceOptions { EnforceProductionProfile = true }, ds, new HostingEnvironment { EnvironmentName = "Staging" }, NullLogger<PersistenceProfileGuard>.Instance);
        if (ok) { await guard.StartingAsync(CancellationToken.None); return; }
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartingAsync(CancellationToken.None));
        Assert.Contains(messagePart!, ex.Message);
        Assert.Contains("limiar_app", ex.Message);
    }

    [Theory]
    [InlineData(true, true, "MigrateOnStartup")]
    [InlineData(false, false, "RecoverEscrowOnStartup")]
    public async Task The_production_profile_guard_refuses_migrating_in_the_api_and_a_disabled_crash_recovery(
        bool migrate, bool recover, string messagePart)
    {
        await using var ds = LimiarDbContext.CreateDataSource(fx.AppConnectionString);
        var guard = new PersistenceProfileGuard(
            new PersistenceOptions { EnforceProductionProfile = true, MigrateOnStartup = migrate, RecoverEscrowOnStartup = recover },
            ds, new HostingEnvironment { EnvironmentName = "Staging" }, NullLogger<PersistenceProfileGuard>.Instance);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => guard.StartingAsync(CancellationToken.None));
        Assert.Contains(messagePart, ex.Message);
    }

    [Fact]
    public async Task The_guard_is_off_unless_the_profile_is_enforced()
    {
        await using var ds = LimiarDbContext.CreateDataSource(fx.SuperuserConnectionString);
        var guard = new PersistenceProfileGuard(
            new PersistenceOptions { MigrateOnStartup = true, RecoverEscrowOnStartup = false }, ds, new HostingEnvironment { EnvironmentName = "Staging" }, NullLogger<PersistenceProfileGuard>.Instance);
        await guard.StartingAsync(CancellationToken.None); // dev/testes: nada a verificar
    }

    private static async Task<List<T>> Query<T>(string connectionString, string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }
}
