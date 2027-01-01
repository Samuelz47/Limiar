using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.RegularExpressions;

namespace Limiar.Persistence.Tests;

/// <summary>
/// M4-T1 DoD: a migração aplica do zero e TODOS os CHECK/UNIQUE de docs/03 §5 e docs/02 §7 existem no banco.
/// As listas esperadas são explícitas (uma linha por item) para o Security conferir item a item (04 A6).
/// </summary>
public sealed class SchemaTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    // pg_get_constraintdef acrescenta parênteses e casts; compara sem espaços, parênteses e casts.
    private static string Norm(string s) =>
        Regex.Replace(Regex.Replace(s, @"::(text|character varying|reward_kind|ledger_reason|room_tier)", ""), @"[\s()]", "")
            .ToLowerInvariant();

    // (tabela, nome, expressão como escrita em 03 §5)
    public static TheoryData<string, string, string> ExpectedChecks => new()
    {
        { "wallets", "wallets_balance_check", "balance >= 0" },                                          // 02 §7 saldo negativo
        { "chip_ledger", "chip_ledger_delta_check", "delta <> 0" },
        { "chip_ledger", "chip_ledger_balance_after_check", "balance_after >= 0" },
        { "table_escrow", "table_escrow_seat_check", "seat BETWEEN 0 AND 5" },
        { "table_escrow", "table_escrow_stack_check", "stack >= 0" },
        { "table_escrow", "table_escrow_owner_check", "(owner_type = 'user') = (user_id IS NOT NULL)" },
        { "cosmetics", "cosmetics_price_check", "price >= 0" },
        { "daily_rewards_log", "daily_rewards_log_slot_check", "slot BETWEEN 1 AND 3" },                 // 02 §7 4º anúncio
        { "daily_rewards_log", "daily_rewards_log_check", "kind = 'ad' OR slot = 1" },                   // login: sempre slot 1
        // M4-T2 (D-051)
        { "house_ledger", "house_ledger_delta_check", "delta <> 0" },
        { "house_ledger", "house_ledger_reason_check", "reason = ANY (ARRAY['bot_buyin','bot_rebuy','bot_cashout','crash_refund'])" }, // pg grava IN como = ANY
        { "wallet_operations", "wallet_operations_kind_check", "kind = ANY (ARRAY['buyin','topup','revert','cashout','crash'])" },
        { "wallet_operations", "wallet_operations_seat_check", "seat BETWEEN 0 AND 5" },
        { "wallet_operations", "wallet_operations_amount_check", "amount >= 0" },
        { "wallet_operations", "wallet_operations_owner_check", "(owner_type = 'user') = (user_id IS NOT NULL)" },
        // M4-T25 (D-053, D-057): motivo da revogação do refresh, presente se e só se revogado
        { "refresh_tokens", "refresh_tokens_revoked_reason_check", "revoked_reason IS NULL OR revoked_reason = ANY (ARRAY['rotated','replaced','reuse','banned','ended'])" },
        { "refresh_tokens", "refresh_tokens_revoked_check", "(revoked_reason IS NULL) = (revoked_at IS NULL)" },
        // M4-T33 (D-177): exclusão de conta e marcas de bônus
        { "users", "ck_users_status", "status = ANY (ARRAY['active','banned','deleting','deleted'])" },
        { "users", "ck_users_deleted", "(status = 'deleted') = (deleted_at IS NOT NULL)" },
        { "users", "ck_users_device", "device_hash IS NOT NULL OR status = 'deleted'" },
        { "users", "ck_users_deletion_source", "deletion_source = ANY (ARRAY['app','web'])" },
        { "signup_marks", "signup_marks_subject_hash_check", "octet_length(subject_hash) = 32" },
        // M4-T39 (D-208): compra de fichas. O que cada combinação aceita está em PurchaseStoreTests; aqui, o trecho que não pode sumir.
        { "purchase_intents", "purchase_intents_store_check", "'google'" },
        { "purchase_intents", "purchase_intents_device_mark_check", "octet_length(device_mark) = 32" },
        { "purchases", "purchases_store_check", "'google'" },
        { "purchases", "purchases_chips_check", "chips > 0" },
        { "purchases", "purchases_refund_debited_check", "refund_debited >= 0" },
        { "purchases", "purchases_debt_check", "debt >= 0" },
        { "purchases", "ck_purchases_state", "'refunding'" },
        { "purchases", "ck_purchases_transaction", "store_transaction_id IS NOT NULL" },
        { "purchases", "ck_purchases_reject", "reject_reason IS NOT NULL" },
        { "purchases", "ck_purchases_via", "refund_via IS NOT NULL" },
        { "purchases", "ck_purchases_credited", "credited_at IS NOT NULL" },
        { "purchases", "ck_purchases_orphan_debt", "user_id IS NOT NULL OR debt = 0" },
        { "purchases", "ck_purchases_refund_sum", "refund_debited + debt" },
        { "purchases", "ck_purchases_presented", "presented_at IS NOT NULL" },
        { "purchases", "ck_purchases_swap", "swapped_from IS NOT NULL" }, // P-662 (D-255)
        { "purchase_settings", "purchase_settings_id_check", "id" },
        { "purchase_settings", "ck_purchase_settings_sandbox", "14 days" },
        { "server_heartbeat", "server_heartbeat_id_check", "id" },                                       // P-572 (D-214)
        { "friend_codes", "ck_friend_code", "[0-9A-HJKMNP-TV-Z]{10}" },
        { "friend_requests", "ck_request_pair", "sender <> recipient" },
        { "friend_requests", "ck_request_expiry", "expires_at > created_at" },
        { "friendships", "ck_friendship_pair", "first_user < second_user" },
        { "friend_requests", "ck_request_receipt", "recipient IS NOT NULL OR hidden" },
        { "friend_requests", "ck_request_rotated", "hidden OR NOT rotated" },
        { "social_history", "ck_history_pair", "owner <> peer" },
        { "user_blocks", "ck_block_pair", "blocker <> blocked" },
        { "social_reports", "ck_report_pair", "reporter <> subject" },
        { "social_reports", "ck_report_reason", "reason = ANY (ARRAY['offensive_name','harassment','other'])" },
        { "social_reports", "ck_report_anonymous", "subject IS NOT NULL OR nickname IS NULL AND previous_nickname IS NULL" },
        { "social_moderation", "ck_moderation_action", "action = ANY (ARRAY['no_action','erase_nickname','suspend_social','undo'])" },
        { "social_moderation", "ck_moderation_undo", "(action = 'undo') = (undoes IS NOT NULL)" },
        { "social_moderation", "ck_moderation_until", "action <> 'suspend_social' OR until IS NOT NULL" },
        { "room_encounters", "ck_encounter_pair", "owner <> peer" }, // S1-T12 (D-325)
        { "room_invites", "ck_invite_pair", "host <> guest" },
        { "room_invites", "ck_invite_delivered", "guest IS NOT NULL OR NOT delivered" },
        { "room_invites", "ck_invite_outcome", "outcome = ANY (ARRAY['accepted','declined','canceled'])" },
        { "room_invites", "ck_invite_closed", "(outcome IS NULL) = (closed_at IS NULL)" },
        { "room_quotas", "ck_room_quota", "rooms >= 0 AND links >= 0" },
        { "social_mutes", "ck_mute_pair", "owner <> peer" },
        { "push_devices", "ck_push_platform", "platform = ANY (ARRAY['android','ios'])" },
        { "push_devices", "ck_push_environment", "platform = 'ios'" },
        { "push_devices", "ck_push_token", "octet_length(token_hash) = 32" },
        { "private_table_entries", "ck_private_entry_via", "entry_via = ANY (ARRAY['host','link','invite'])" }, // S1-T7b (03 §3.12.8)
        { "private_pair_daily", "ck_private_pair_order", "user_low < user_high" },
        { "private_pair_daily", "ck_private_pair_hands", "hands > 0" },
        { "private_pair_daily", "ck_private_pair_flow", "flow_low_to_high >= 0 AND flow_high_to_low >= 0" },
        { "private_bot_daily", "ck_private_bot_hands", "hands > 0" },
        { "restore_releases", "restore_releases_kind_check", "'restaurado'" },
    };

    [Theory]
    [MemberData(nameof(ExpectedChecks))]
    public async Task Check_constraint_exists_with_expected_definition(string table, string name, string expr)
    {
        var rows = await pg.QueryAsync(
            $"SELECT pg_get_constraintdef(c.oid) FROM pg_constraint c WHERE c.contype='c' AND c.conname='{name}' AND c.conrelid='public.{table}'::regclass",
            r => r.GetString(0));
        var def = Assert.Single(rows);
        Assert.StartsWith("CHECK", def);
        // pg normaliza "BETWEEN a AND b" para ">= a AND <= b"
        var want = Norm(Regex.Replace(expr, @"(\w+) BETWEEN (\d+) AND (\d+)", "$1 >= $2 AND $1 <= $3"));
        Assert.Contains(want, Norm(def));
    }

    [Fact]
    public async Task No_unexpected_check_constraints()
    {
        var names = await pg.QueryAsync("SELECT conname FROM pg_constraint WHERE contype='c' AND connamespace='public'::regnamespace", r => r.GetString(0));
        Assert.Equal(ExpectedChecks.Select(d => (string)d[1]).Order(), names.Order());
    }

    // (tabela, nome, colunas na ordem) — UNIQUE como constraint (pg_constraint contype 'u')
    public static TheoryData<string, string, string> ExpectedUniqueConstraints => new()
    {
        { "auth_identities", "auth_identities_provider_provider_subject_key", "provider,provider_subject" },
        { "refresh_tokens", "refresh_tokens_token_hash_key", "token_hash" },
        { "chip_ledger", "chip_ledger_idempotency_key_key", "idempotency_key" },                         // 02 §7 replay SSV / idempotência
        { "cosmetics", "cosmetics_sku_key", "sku" },
        { "daily_rewards_log", "daily_rewards_log_user_id_reward_date_kind_slot_key", "user_id,reward_date,kind,slot" }, // 02 §7 login 2x / 4º anúncio
        { "house_ledger", "house_ledger_idempotency_key_key", "idempotency_key" },                       // M4-T2 (D-051)
        { "purchases", "ux_purchases_transaction", "store,store_transaction_id" },                       // M4-T39: um crédito por transação da loja
        { "purchases", "ux_purchases_token", "store,token_hash" },
    };

    [Theory]
    [MemberData(nameof(ExpectedUniqueConstraints))]
    public async Task Unique_constraint_exists(string table, string name, string columns)
    {
        var rows = await pg.QueryAsync($"""
            SELECT string_agg(a.attname, ',' ORDER BY k.ord)
            FROM pg_constraint c
            CROSS JOIN LATERAL unnest(c.conkey) WITH ORDINALITY AS k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.attnum
            WHERE c.contype='u' AND c.conname='{name}' AND c.conrelid='public.{table}'::regclass
            GROUP BY c.oid
            """, r => r.GetString(0));
        Assert.Equal(columns, Assert.Single(rows));
    }

    [Fact]
    public async Task No_unexpected_unique_constraints()
    {
        var names = await pg.QueryAsync("SELECT conname FROM pg_constraint WHERE contype='u' AND connamespace='public'::regnamespace", r => r.GetString(0));
        Assert.Equal(ExpectedUniqueConstraints.Select(d => (string)d[1]).Order(), names.Order());
    }

    // UNIQUE por índice (colunas anuláveis / parcial): pg_indexes.indexdef
    public static TheoryData<string, string> ExpectedUniqueIndexes => new()
    {
        // 02 §7 replay do callback SSV: coluna anulável (o EF não aceita chave alternativa anulável); NULLs não colidem.
        { "daily_rewards_log_ad_transaction_id_key", "CREATE UNIQUE INDEX daily_rewards_log_ad_transaction_id_key ON public.daily_rewards_log USING btree (ad_transaction_id)" },
        { "ux_friend_codes_code", "CREATE UNIQUE INDEX ux_friend_codes_code ON public.friend_codes USING btree (code)" },
        { "ux_requests_pair", "CREATE UNIQUE INDEX ux_requests_pair ON public.friend_requests USING btree (sender, recipient)" },
        { "ux_friendships_pair", "CREATE UNIQUE INDEX ux_friendships_pair ON public.friendships USING btree (first_user, second_user)" },
        { "ux_friend_codes_address", "CREATE UNIQUE INDEX ux_friend_codes_address ON public.friend_codes USING btree (address)" },
        { "ux_requests_address", "CREATE UNIQUE INDEX ux_requests_address ON public.friend_requests USING btree (sender, address)" },
        { "ux_blocks_pair", "CREATE UNIQUE INDEX ux_blocks_pair ON public.user_blocks USING btree (blocker, blocked)" },
        { "ux_push_token", "CREATE UNIQUE INDEX ux_push_token ON public.push_devices USING btree (token_hash)" },
        { "ux_moderation_undoes", "CREATE UNIQUE INDEX ux_moderation_undoes ON public.social_moderation USING btree (undoes)" },
        // 1 assento por usuário
        { "ux_escrow_user", "CREATE UNIQUE INDEX ux_escrow_user ON public.table_escrow USING btree (user_id) WHERE (user_id IS NOT NULL)" },
        // M4-T33 (D-177): no máximo um perfil de cada loja por conta
        { "ux_auth_identities_user_provider", "CREATE UNIQUE INDEX ux_auth_identities_user_provider ON public.auth_identities USING btree (user_id, provider)" },
        // D-211: no Google, uma abertura credita uma compra só
        { "ux_purchases_google_intent", "CREATE UNIQUE INDEX ux_purchases_google_intent ON public.purchases USING btree (intent_id) WHERE (((store)::text = 'google'::text) AND (credited_at IS NOT NULL))" },
    };

    [Theory]
    [MemberData(nameof(ExpectedUniqueIndexes))]
    public async Task Unique_index_exists(string name, string definition)
    {
        var rows = await pg.QueryAsync($"SELECT indexdef FROM pg_indexes WHERE schemaname='public' AND indexname='{name}'", r => r.GetString(0));
        Assert.Equal(definition, Assert.Single(rows));
    }

    [Fact]
    public async Task No_unexpected_unique_indexes_besides_constraints_and_primary_keys()
    {
        var names = await pg.QueryAsync("""
            SELECT i.relname FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid
            WHERE i.relnamespace='public'::regnamespace AND x.indisunique AND NOT x.indisprimary
              AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid = x.indexrelid)
            """, r => r.GetString(0));
        Assert.Equal(ExpectedUniqueIndexes.Select(d => (string)d[0]).Order(), names.Order());
    }

    [Theory]
    [InlineData("ix_users_device", "CREATE INDEX ix_users_device ON public.users USING btree (device_hash)")]
    [InlineData("ix_ledger_user_time", "CREATE INDEX ix_ledger_user_time ON public.chip_ledger USING btree (user_id, created_at DESC)")]
    [InlineData("ix_hand_history_time", "CREATE INDEX ix_hand_history_time ON public.hand_history USING btree (ended_at)")]
    public async Task Plain_index_exists(string name, string definition)
    {
        var rows = await pg.QueryAsync($"SELECT indexdef FROM pg_indexes WHERE schemaname='public' AND indexname='{name}'", r => r.GetString(0));
        Assert.Equal(definition, Assert.Single(rows));
    }

    [Fact]
    public void Model_has_no_pending_changes_against_the_migration_snapshot()
    {
        using var db = pg.NewContext();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    /// <summary>P-432: a migração do trigger do hand_history desce (sem deixar função órfã) e sobe de novo.</summary>
    [Fact]
    public async Task Hand_history_keep_recent_migration_goes_down_and_up()
    {
        const string objects = """
            SELECT (SELECT count(*) FROM pg_trigger WHERE tgname = 'hand_history_keep_recent')
                 + (SELECT count(*) FROM pg_proc WHERE proname = 'limiar_keep_recent_hands')
            """;
        async Task<long> Count() => Assert.Single(await pg.QueryAsync(objects, r => r.GetInt64(0)));

        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        Assert.Equal(2, await Count());
        await migrator.MigrateAsync("20261216150000_ShopSeed");
        Assert.Equal(0, await Count());
        await migrator.MigrateAsync();
        Assert.Equal(2, await Count());
    }

    /// <summary>P-750: num banco com o catálogo antigo, entram os versos novos e Ondas vira Maré, na mesma linha (a posse aponta para ela).</summary>
    [Fact]
    public async Task New_card_backs_migration_updates_an_old_catalog_in_place()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        async Task<long> WavesId(string name) =>
            Assert.Single(await pg.QueryAsync($"SELECT id::bigint FROM cosmetics WHERE sku = 'back_waves' AND name = '{name}'", r => r.GetInt64(0)));

        await migrator.MigrateAsync("20261226120000_PurchasePresenter");
        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM cosmetics WHERE sku IN ('back_eclipse', 'back_portal'); UPDATE cosmetics SET name = 'Ondas' WHERE sku = 'back_waves'");
        var id = await WavesId("Ondas");
        await migrator.MigrateAsync();

        Assert.Equal(id, await WavesId("Maré"));
        Assert.Equal(22, Assert.Single(await pg.QueryAsync("SELECT count(*) FROM cosmetics", r => r.GetInt64(0))));
        Assert.Equal(20, Assert.Single(await pg.QueryAsync("SELECT count(*) FROM cosmetics WHERE active", r => r.GetInt64(0))));
    }

    /// <summary>D-300: entram Jade e Nascente; Dragão e Fênix saem de venda sem mudar de id (a posse aponta para ele).</summary>
    [Fact]
    public async Task Redesign_catalog_migration_adds_two_tables_and_retires_two_avatars()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        async Task<long[]> RetiredIds(bool active) => [.. await pg.QueryAsync(
            $"SELECT id::bigint FROM cosmetics WHERE sku IN ('avatar_dragon', 'avatar_phoenix') AND active = {active} ORDER BY id", r => r.GetInt64(0))];

        await migrator.MigrateAsync("20261227120000_PurchaseSwap");
        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM cosmetics WHERE sku IN ('theme_jade', 'theme_spring'); UPDATE cosmetics SET active = true");
        var before = await RetiredIds(active: true);
        Assert.Equal(2, before.Length);
        await migrator.MigrateAsync();

        Assert.Equal(before, await RetiredIds(active: false));
        Assert.Equal([2500L, 6000L], await pg.QueryAsync(
            "SELECT price::bigint FROM cosmetics WHERE sku IN ('theme_jade', 'theme_spring') AND active ORDER BY sku", r => r.GetInt64(0)));
    }

    /// <summary>P-659: a migração da compra em dúvida desce (com o trigger de antes) e sobe de novo.</summary>
    [Fact]
    public async Task Purchase_support_migration_goes_down_and_up()
    {
        const string objects = """
            SELECT (SELECT count(*) FROM information_schema.columns WHERE table_name = 'purchases' AND column_name = 'released_at')
                 + (SELECT count(*) FROM pg_proc WHERE proname = 'limiar_credit_doubtful_purchase')
                 + (SELECT count(*) FROM pg_proc WHERE proname = 'limiar_purchases_guard' AND prosrc LIKE '%OLD.state = ''rejected''%')
            """;
        async Task<long> Count() => Assert.Single(await pg.QueryAsync(objects, r => r.GetInt64(0)));

        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        Assert.Equal(3, await Count());
        await migrator.MigrateAsync("20261225200000_RestoreHold");
        Assert.Equal(0, await Count());
        await migrator.MigrateAsync();
        Assert.Equal(3, await Count());
    }

    /// <summary>P-695: a migração de quem apresentou desce, e ao subir deixa a linha antiga como estava, sem ninguém.</summary>
    [Fact]
    public async Task Purchase_presenter_migration_goes_down_and_up_and_keeps_old_rows()
    {
        const string objects = """
            SELECT (SELECT count(*) FROM information_schema.columns WHERE table_name = 'purchases' AND column_name LIKE 'presented%')
                 + (SELECT count(*) FROM pg_proc WHERE proname = 'limiar_purchases_guard' AND prosrc LIKE '%OLD.presented_at%')
                 + (SELECT count(*) FROM pg_proc WHERE proname = 'limiar_finalize_deletion' AND prosrc LIKE '%SET presented_by = NULL%')
            """;
        async Task<long> Count(string sql = objects) => Assert.Single(await pg.QueryAsync(sql, r => r.GetInt64(0)));

        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        Assert.Equal(5, await Count());
        await migrator.MigrateAsync("20261226030000_PurchaseSupport");
        Assert.Equal(0, await Count());
        var id = await Count("""
            INSERT INTO purchases (store, store_transaction_id, sku, chips, state, reject_reason, price_micros, store_checked_at)
            VALUES ('apple', '695', 'chips_5k', 5000, 'rejected', 'no_account', 4900000, now()) RETURNING id
            """);
        await migrator.MigrateAsync();
        Assert.Equal(5, await Count());
        Assert.Equal(1, await Count($"SELECT count(*) FROM purchases WHERE id = {id} AND state = 'rejected' AND presented_by IS NULL AND presented_at IS NULL AND NOT presented_by_others"));
        await Count($"WITH d AS (DELETE FROM purchases WHERE id = {id} RETURNING 1) SELECT count(*) FROM d");
    }

    /// <summary>P-662: a migração da troca desce às funções anteriores, sobe de novo e não mexe na compra que já existia.</summary>
    [Fact]
    public async Task Purchase_swap_migration_goes_down_and_up_and_keeps_old_rows()
    {
        const string functions = "SELECT string_agg(prosrc, '|' ORDER BY proname) FROM pg_proc WHERE proname IN ('limiar_purchases_guard', 'limiar_settle_chip_debt', 'limiar_finalize_deletion', 'limiar_purge_purchases')";
        async Task<long> Count(string sql) => Assert.Single(await pg.QueryAsync(sql, r => r.GetInt64(0)));
        async Task<string> Source() => Assert.Single(await pg.QueryAsync(functions, r => r.GetString(0)));
        const string objects = """
            SELECT (SELECT count(*) FROM information_schema.columns WHERE table_name = 'purchases' AND column_name LIKE 'swap%')
                 + (SELECT count(*) FROM pg_proc WHERE proname = 'limiar_swap_manual_credit')
            """;

        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        var latest = await Source();
        Assert.Equal(5, await Count(objects));
        foreach (var part in new[] { "OLD.swap_debt = 0", "NEW.swap_debt > OLD.swap_debt", "OLD.presented_at", "SET swap_debt = swap_debt - v_pay", "SET swapped_from = NULL", "SET presented_by = NULL", "AND swap_debt = 0 AND state" })
            Assert.Contains(part, latest); // os trechos entram por troca de texto: um que não casasse sumiria calado
        await migrator.MigrateAsync("20261226200000_NewCardBacks");
        Assert.Equal(0, await Count(objects));
        Assert.DoesNotContain("swap", await Source());
        var id = await Count("""
            INSERT INTO purchases (store, store_transaction_id, sku, chips, state, credited_at, store_checked_at)
            VALUES ('apple', '662', 'chips_5k', 5000, 'credited', now(), now()) RETURNING id
            """);
        await migrator.MigrateAsync();
        Assert.Equal(latest, await Source());
        Assert.Equal(1, await Count($"SELECT count(*) FROM purchases WHERE id = {id} AND state = 'credited' AND swap_count = 0 AND swap_debt = 0 AND swapped_from IS NULL"));
        await Count($"WITH d AS (DELETE FROM purchases WHERE id = {id} RETURNING 1) SELECT count(*) FROM d");
    }

    [Fact(DisplayName = "SOC-10 migração social mantém a api anterior e restaura as funções de compra no Down")]
    public async Task SOC_10_Social_migration_preserves_previous_api()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        async Task<string> Source() => Assert.Single(await pg.QueryAsync("""
            SELECT string_agg(pg_get_functiondef(oid), '|' ORDER BY proname) FROM pg_proc
            WHERE proname IN ('limiar_finalize_deletion', 'limiar_purge_personal_data')
            """, r => r.GetString(0)));

        var latest = await Source();
        Assert.Contains("SET swapped_from = NULL", latest);
        Assert.Contains("purchase_admin", latest);
        Assert.Contains("DELETE FROM social_reports", latest);
        Assert.Contains("nickname = NULL", latest);
        const string previous = "20261230120000_RedesignCatalog";
        await migrator.MigrateAsync(previous);
        var before = await Source();
        Assert.DoesNotContain("social_reports", before);
        Assert.Contains("SET swapped_from = NULL", before);
        Assert.Contains("purchase_admin", before);
        var user = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO users (id, display_name, device_hash) VALUES ({user}, 'Feliz_Gato_123', 'x')");
        await migrator.MigrateAsync();
        Assert.Equal(latest, await Source());
        Assert.True(Assert.Single(await pg.QueryAsync(
            $"SELECT nickname IS NULL AND nickname_next_change_at IS NULL FROM users WHERE id = '{user}'", r => r.GetBoolean(0))));
        await pg.ExecAsync("""
            INSERT INTO users (display_name, device_hash) VALUES ('Feliz_Gato_321', 'x');
            SELECT signup_hashes, refresh_keys, ad_sessions_gone, flags, marks FROM limiar_purge_personal_data(1)
            """);
        await migrator.MigrateAsync(previous);
        Assert.Equal(before, await Source());
        await migrator.MigrateAsync();
    }

    [Fact(DisplayName = "MOD-11 a migração da moderação sobe, desce e aceita a api anterior")]
    public async Task MOD_11_Moderation_migration()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261231153215_Social";
        const string objects = """
            SELECT string_agg(pg_get_functiondef(oid), '|' ORDER BY proname) FROM pg_proc
            WHERE proname IN ('limiar_finalize_deletion', 'limiar_purge_personal_data')
            """;
        async Task<string> Source() => Assert.Single(await pg.QueryAsync(objects, r => r.GetString(0)));
        async Task<long> Views() => Assert.Single(await pg.QueryAsync(
            "SELECT count(*) FROM pg_views WHERE schemaname = 'public'", r => r.GetInt64(0)));

        var latest = await Source();
        // Os trechos entram por troca de texto: um que não casasse sumiria calado.
        foreach (var part in new[] { "UPDATE social_moderation SET nickname = NULL", "social_suspended_until = NULL, nickname_locked_until = NULL",
            "limiar_purge_moderation(p_batch)", "DELETE FROM social_reports", "DELETE FROM friend_codes", "SET swapped_from = NULL", "purchase_admin" })
            Assert.Contains(part, latest);
        Assert.True(latest.IndexOf("DELETE FROM social_reports", StringComparison.Ordinal) < latest.IndexOf("limiar_purge_moderation", StringComparison.Ordinal));
        Assert.Equal(3, await Views());

        await migrator.MigrateAsync(previous);
        var before = await Source();
        Assert.DoesNotContain("social_moderation", before);
        Assert.DoesNotContain("nickname_locked_until", before);
        Assert.Contains("DELETE FROM social_reports", before);
        Assert.Equal(0, await Views());
        await pg.ExecAsync("INSERT INTO users (display_name, device_hash, nickname) VALUES ('Feliz_Gato_777', 'x', 'Fica')");

        await migrator.MigrateAsync();
        Assert.Equal(latest, await Source());
        // O que a api anterior escreve continua valendo, e a conta que já existia nasce sem suspensão nem trava.
        await pg.ExecAsync("""
            UPDATE users SET nickname = 'Ficou', nickname_next_change_at = now() WHERE display_name = 'Feliz_Gato_777';
            INSERT INTO users (display_name, device_hash) VALUES ('Feliz_Gato_778', 'x');
            SELECT marks FROM limiar_purge_personal_data(1)
            """);
        Assert.Equal(2, Assert.Single(await pg.QueryAsync("""
            SELECT count(*) FROM users WHERE display_name LIKE 'Feliz_Gato_77_' AND social_suspended_until IS NULL AND nickname_locked_until IS NULL
            """, r => r.GetInt64(0))));
        await pg.ExecAsync("DELETE FROM users WHERE display_name LIKE 'Feliz_Gato_77_'");
    }

    [Fact(DisplayName = "MOD-11 a migração dos prazos solta quem estava travado, aceita a api e os comandos anteriores e volta com decisões gravadas")]
    public async Task MOD_11_Deadlines_migration()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        const string previous = "20261231203822_RoomsAndPush";
        async Task<string> Source() => Assert.Single(await pg.QueryAsync("""
            SELECT string_agg(pg_get_functiondef(oid), '|' ORDER BY proname) FROM pg_proc
            WHERE proname IN ('limiar_finalize_deletion', 'limiar_purge_personal_data', 'limiar_moderation_guard', 'limiar_purge_moderation')
            """, r => r.GetString(0)));
        var user = Guid.NewGuid();
        Task Erase(string until) => pg.ExecAsync($"""
            INSERT INTO social_moderation (report_id, subject, action, until, nickname, operator, reason)
            VALUES (gen_random_uuid(), '{user}', 'erase_nickname', {until}, 'Feio', 'po', 'teste da migracao')
            """);
        Task<List<bool>> Check(string sql) => pg.QueryAsync($"SELECT {sql}", r => r.GetBoolean(0));

        var latest = await Source();
        Assert.Contains("960 hours", latest);
        Assert.DoesNotContain("DELETE FROM social_moderation WHERE id IN", latest);
        await migrator.MigrateAsync(previous);
        var before = await Source();
        Assert.DoesNotContain("960 hours", before);
        Assert.DoesNotContain("limiar_purge_moderation", before);
        await pg.ExecAsync($"""
            INSERT INTO users (id, display_name, device_hash, nickname_locked_until, nickname_next_change_at)
            VALUES ('{user}', 'Feliz_Gato_880', 'x', now() + interval '7 days', now() + interval '1 day')
            """);
        await Erase("now() + interval '7 days'");

        await migrator.MigrateAsync();
        Assert.Equal(latest, await Source());
        Assert.True(Assert.Single(await Check($"nickname_locked_until IS NULL AND nickname_next_change_at IS NULL FROM users WHERE id = '{user}'")));
        await Erase("NULL");
        await Erase("now() + interval '7 days'"); // o decidir.sql anterior
        await pg.ExecAsync($"UPDATE users SET nickname_locked_until = now() WHERE id = '{user}'");
        foreach (var wrong in new[] { "('suspend_social', NULL)", "('no_action', now())" })
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => pg.ExecAsync($"""
                INSERT INTO social_moderation (report_id, subject, operator, reason, action, until)
                SELECT gen_random_uuid(), '{user}', 'po', 'teste da migracao', v.a, v.u::timestamptz FROM (VALUES {wrong}) v(a, u)
                """));

        await migrator.MigrateAsync(previous);
        Assert.Equal(before, await Source());
        Assert.True(Assert.Single(await Check($"count(*) = 3 AND bool_and(until IS NOT NULL) FROM social_moderation WHERE subject = '{user}'")));
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => pg.ExecAsync("DELETE FROM social_moderation"));
        Assert.Contains("nao se edita", ex.MessageText);
        await migrator.MigrateAsync();
        await pg.ExecAsync($"""
            ALTER TABLE social_moderation DISABLE TRIGGER USER;
            DELETE FROM social_moderation WHERE subject = '{user}';
            ALTER TABLE social_moderation ENABLE TRIGGER USER;
            DELETE FROM users WHERE id = '{user}'
            """);
    }

    [Fact(DisplayName = "S1-T12 a migração da sala e do push sobe, desce e aceita a api anterior")]
    public async Task Rooms_migration()
    {
        await using var db = pg.NewContext();
        var migrator = db.GetService<IMigrator>();
        async Task<string> Source() => Assert.Single(await pg.QueryAsync("""
            SELECT string_agg(pg_get_functiondef(oid), '|' ORDER BY proname) FROM pg_proc
            WHERE proname IN ('limiar_finalize_deletion', 'limiar_purge_personal_data')
            """, r => r.GetString(0)));

        var latest = await Source();
        // Os trechos entram por troca de texto: um que não casasse sumiria calado.
        foreach (var part in new[] { "DELETE FROM room_encounters WHERE owner", "DELETE FROM room_invites WHERE host", "DELETE FROM social_mutes",
            "DELETE FROM room_quotas WHERE user_id = p_user", "DELETE FROM room_quotas WHERE user_id IN",
            "DELETE FROM push_preferences", "DELETE FROM push_devices WHERE user_id", "DELETE FROM room_encounters WHERE (owner", "DELETE FROM room_invites WHERE id",
            "DELETE FROM push_devices WHERE id", "DELETE FROM friend_requests WHERE id", "DELETE FROM friend_codes", "limiar_purge_moderation", "purchase_admin" })
            Assert.Contains(part, latest);

        await migrator.MigrateAsync("20261231183820_SocialModeration");
        var before = await Source();
        Assert.DoesNotContain("room_", before);
        Assert.DoesNotContain("push_", before);
        Assert.Contains("DELETE FROM social_moderation", before);
        await pg.ExecAsync("SELECT marks FROM limiar_purge_personal_data(1)");

        await migrator.MigrateAsync();
        Assert.Equal(latest, await Source());
        await pg.ExecAsync("""
            INSERT INTO users (display_name, device_hash) VALUES ('Feliz_Gato_779', 'x');
            SELECT marks FROM limiar_purge_personal_data(1);
            DELETE FROM users WHERE display_name = 'Feliz_Gato_779'
            """);
    }

    [Fact]
    public async Task Tables_are_exactly_those_of_section_5()
    {
        var tables = await pg.QueryAsync(
            "SELECT tablename FROM pg_tables WHERE schemaname='public' AND tablename <> '__EFMigrationsHistory'", r => r.GetString(0));
        Assert.Equal(new[]
        {
            "ad_sessions", "auth_identities", "chip_ledger", "cosmetics", "daily_rewards_log", "hand_history",
            "house_accounts", "refresh_tokens", "security_flags", "table_escrow", "user_cosmetics", "user_equipped",
            "restore_releases", "server_heartbeat", // P-572 (D-214)
            "users", "wallets",
            "social_history", "friend_codes", "friend_requests", "friendships", "user_blocks", "social_reports", "social_moderation",
            "room_encounters", "room_invites", "room_quotas", "social_mutes", "push_preferences", "push_devices", // S1-T12 (D-325)
            "private_table_entries", "private_pair_daily", "private_bot_daily", // S1-T7b (03 §3.12.8)
            "house_ledger", "wallet_operations", // M4-T2 (D-051)
            "signup_marks", // M4-T33 (D-177)
            "purchase_intents", "purchases", "purchase_settings", // M4-T39 (D-208)
        }.Order(), tables.Order());
    }

    [Fact]
    public async Task Enum_types_have_the_labels_of_section_5()
    {
        var rows = await pg.QueryAsync(
            "SELECT t.typname, string_agg(e.enumlabel, ',' ORDER BY e.enumsortorder) FROM pg_type t JOIN pg_enum e ON e.enumtypid=t.oid GROUP BY t.typname ORDER BY 1",
            r => (r.GetString(0), r.GetString(1)));
        Assert.Equal(new[]
        {
            ("cosmetic_type", "table_theme,card_back,avatar"),
            ("ledger_reason", "signup_grant,daily_login,ad_reward,table_buyin,table_cashout,shop_purchase,crash_refund,admin_adjust,account_deleted,chip_purchase,purchase_refund,purchase_refund_reversed"),
            ("reward_kind", "login,ad"),
            ("room_tier", "rookie,mid,high"),
        }, rows.ToArray());
    }

    // (tabela, coluna, tabela referenciada) — todas NO ACTION (o DDL não declara ON DELETE)
    public static TheoryData<string, string, string> ExpectedForeignKeys => new()
    {
        { "social_history", "owner", "users" }, { "social_history", "peer", "users" },
        { "friend_codes", "user_id", "users" }, { "friend_requests", "sender", "users" }, { "friend_requests", "recipient", "users" },
        { "friendships", "first_user", "users" }, { "friendships", "second_user", "users" },
        { "user_blocks", "blocker", "users" }, { "user_blocks", "blocked", "users" },
        { "social_reports", "reporter", "users" }, { "social_reports", "subject", "users" }, { "social_moderation", "subject", "users" },
        { "room_encounters", "owner", "users" }, { "room_encounters", "peer", "users" }, { "room_invites", "host", "users" }, { "room_quotas", "user_id", "users" },
        { "room_invites", "guest", "users" }, { "social_mutes", "owner", "users" }, { "social_mutes", "peer", "users" },
        { "push_preferences", "user_id", "users" }, { "push_devices", "user_id", "users" },
        { "private_table_entries", "user_id", "users" }, { "private_table_entries", "host_user_id", "users" }, // S1-T7b (03 §3.12.8)
        { "private_pair_daily", "user_low", "users" }, { "private_pair_daily", "user_high", "users" },
        { "private_bot_daily", "user_id", "users" },
        { "auth_identities", "user_id", "users" }, { "refresh_tokens", "user_id", "users" }, { "wallets", "user_id", "users" },
        { "chip_ledger", "user_id", "users" }, { "table_escrow", "user_id", "users" }, { "user_cosmetics", "user_id", "users" },
        { "user_cosmetics", "cosmetic_id", "cosmetics" }, { "user_equipped", "user_id", "users" },
        { "user_equipped", "table_theme_id", "cosmetics" }, { "user_equipped", "card_back_id", "cosmetics" },
        { "user_equipped", "avatar_id", "cosmetics" }, { "daily_rewards_log", "user_id", "users" },
        { "ad_sessions", "user_id", "users" }, { "security_flags", "user_id", "users" },
        { "wallet_operations", "user_id", "users" }, // M4-T2 (D-051)
        { "purchase_intents", "user_id", "users" }, { "purchases", "user_id", "users" }, { "purchases", "presented_by", "users" }, // M4-T39; intent_id não tem FK (SEC-R244-04)
            { "purchases", "swapped_from", "users" }, // P-662 (D-255)
        { "refresh_tokens", "replaced_by", "refresh_tokens" }, // M4-T25 (D-053, D-057): sucessor da rotação
    };

    [Fact]
    public async Task Foreign_keys_are_exactly_those_of_section_5()
    {
        var rows = await pg.QueryAsync("""
            SELECT c.conrelid::regclass::text, a.attname, c.confrelid::regclass::text, c.confdeltype::text
            FROM pg_constraint c JOIN pg_attribute a ON a.attrelid=c.conrelid AND a.attnum = c.conkey[1]
            WHERE c.contype='f' AND c.connamespace='public'::regnamespace
            """, r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        Assert.All(rows, x => Assert.Equal("a", x.Item4));
        Assert.Equal(
            ExpectedForeignKeys.Select(d => ((string)d[0], (string)d[1], (string)d[2])).Order(),
            rows.Select(x => (x.Item1, x.Item2, x.Item3)).Order());
    }
}
