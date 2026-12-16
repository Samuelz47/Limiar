using System;
using Limiar.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:Enum:cosmetic_type", "table_theme,card_back,avatar")
                .Annotation("Npgsql:Enum:ledger_reason", "signup_grant,daily_login,ad_reward,table_buyin,table_cashout,shop_purchase,crash_refund,admin_adjust")
                .Annotation("Npgsql:Enum:reward_kind", "login,ad")
                .Annotation("Npgsql:Enum:room_tier", "rookie,mid,high");

            migrationBuilder.CreateTable(
                name: "cosmetics",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    sku = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    type = table.Column<CosmeticType>(type: "cosmetic_type", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    rarity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    price = table.Column<long>(type: "bigint", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("cosmetics_pkey", x => x.id);
                    table.UniqueConstraint("cosmetics_sku_key", x => x.sku);
                    table.CheckConstraint("cosmetics_price_check", "price >= 0");
                });

            migrationBuilder.CreateTable(
                name: "hand_history",
                columns: table => new
                {
                    hand_id = table.Column<Guid>(type: "uuid", nullable: false),
                    table_id = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    tier = table.Column<RoomTier>(type: "room_tier", nullable: false),
                    hand_number = table.Column<long>(type: "bigint", nullable: false),
                    limit_value = table.Column<short>(type: "smallint", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    summary = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("hand_history_pkey", x => x.hand_id);
                });

            migrationBuilder.CreateTable(
                name: "house_accounts",
                columns: table => new
                {
                    tier = table.Column<RoomTier>(type: "room_tier", nullable: false),
                    balance = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("house_accounts_pkey", x => x.tier);
                });

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    display_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    device_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false, defaultValue: "active"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("users_pkey", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ad_sessions",
                columns: table => new
                {
                    nonce = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot = table.Column<short>(type: "smallint", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("ad_sessions_pkey", x => x.nonce);
                    table.ForeignKey(
                        name: "ad_sessions_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "auth_identities",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    provider_subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("auth_identities_pkey", x => x.id);
                    table.UniqueConstraint("auth_identities_provider_provider_subject_key", x => new { x.provider, x.provider_subject });
                    table.ForeignKey(
                        name: "auth_identities_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "chip_ledger",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delta = table.Column<long>(type: "bigint", nullable: false),
                    balance_after = table.Column<long>(type: "bigint", nullable: false),
                    reason = table.Column<LedgerReason>(type: "ledger_reason", nullable: false),
                    ref_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("chip_ledger_pkey", x => x.id);
                    table.UniqueConstraint("chip_ledger_idempotency_key_key", x => x.idempotency_key);
                    table.CheckConstraint("chip_ledger_balance_after_check", "balance_after >= 0");
                    table.CheckConstraint("chip_ledger_delta_check", "delta <> 0");
                    table.ForeignKey(
                        name: "chip_ledger_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "daily_rewards_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reward_date = table.Column<DateOnly>(type: "date", nullable: false),
                    kind = table.Column<RewardKind>(type: "reward_kind", nullable: false),
                    slot = table.Column<short>(type: "smallint", nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    streak_day = table.Column<short>(type: "smallint", nullable: true),
                    ad_transaction_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("daily_rewards_log_pkey", x => x.id);
                    table.UniqueConstraint("daily_rewards_log_user_id_reward_date_kind_slot_key", x => new { x.user_id, x.reward_date, x.kind, x.slot });
                    table.CheckConstraint("daily_rewards_log_check", "kind = 'ad' OR slot = 1");
                    table.CheckConstraint("daily_rewards_log_slot_check", "slot BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "daily_rewards_log_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "refresh_tokens",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("refresh_tokens_pkey", x => x.id);
                    table.UniqueConstraint("refresh_tokens_token_hash_key", x => x.token_hash);
                    table.ForeignKey(
                        name: "refresh_tokens_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "security_flags",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    details = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("security_flags_pkey", x => x.id);
                    table.ForeignKey(
                        name: "security_flags_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "table_escrow",
                columns: table => new
                {
                    table_id = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    seat = table.Column<short>(type: "smallint", nullable: false),
                    owner_type = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tier = table.Column<RoomTier>(type: "room_tier", nullable: false),
                    stack = table.Column<long>(type: "bigint", nullable: false),
                    hand_number = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("table_escrow_pkey", x => new { x.table_id, x.seat });
                    table.CheckConstraint("table_escrow_owner_check", "(owner_type = 'user') = (user_id IS NOT NULL)");
                    table.CheckConstraint("table_escrow_seat_check", "seat BETWEEN 0 AND 5");
                    table.CheckConstraint("table_escrow_stack_check", "stack >= 0");
                    table.ForeignKey(
                        name: "table_escrow_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "user_cosmetics",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cosmetic_id = table.Column<short>(type: "smallint", nullable: false),
                    acquired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("user_cosmetics_pkey", x => new { x.user_id, x.cosmetic_id });
                    table.ForeignKey(
                        name: "user_cosmetics_cosmetic_id_fkey",
                        column: x => x.cosmetic_id,
                        principalTable: "cosmetics",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "user_cosmetics_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "user_equipped",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    table_theme_id = table.Column<short>(type: "smallint", nullable: false),
                    card_back_id = table.Column<short>(type: "smallint", nullable: false),
                    avatar_id = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("user_equipped_pkey", x => x.user_id);
                    table.ForeignKey(
                        name: "user_equipped_avatar_id_fkey",
                        column: x => x.avatar_id,
                        principalTable: "cosmetics",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "user_equipped_card_back_id_fkey",
                        column: x => x.card_back_id,
                        principalTable: "cosmetics",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "user_equipped_table_theme_id_fkey",
                        column: x => x.table_theme_id,
                        principalTable: "cosmetics",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "user_equipped_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "wallets",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    balance = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("wallets_pkey", x => x.user_id);
                    table.CheckConstraint("wallets_balance_check", "balance >= 0");
                    table.ForeignKey(
                        name: "wallets_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ad_sessions_user_id",
                table: "ad_sessions",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_auth_identities_user_id",
                table: "auth_identities",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_user_time",
                table: "chip_ledger",
                columns: new[] { "user_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "daily_rewards_log_ad_transaction_id_key",
                table: "daily_rewards_log",
                column: "ad_transaction_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hand_history_time",
                table: "hand_history",
                column: "ended_at");

            migrationBuilder.CreateIndex(
                name: "IX_refresh_tokens_user_id",
                table: "refresh_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_security_flags_user_id",
                table: "security_flags",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_escrow_user",
                table: "table_escrow",
                column: "user_id",
                unique: true,
                filter: "user_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_user_cosmetics_cosmetic_id",
                table: "user_cosmetics",
                column: "cosmetic_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_equipped_avatar_id",
                table: "user_equipped",
                column: "avatar_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_equipped_card_back_id",
                table: "user_equipped",
                column: "card_back_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_equipped_table_theme_id",
                table: "user_equipped",
                column: "table_theme_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_device",
                table: "users",
                column: "device_hash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ad_sessions");

            migrationBuilder.DropTable(
                name: "auth_identities");

            migrationBuilder.DropTable(
                name: "chip_ledger");

            migrationBuilder.DropTable(
                name: "daily_rewards_log");

            migrationBuilder.DropTable(
                name: "hand_history");

            migrationBuilder.DropTable(
                name: "house_accounts");

            migrationBuilder.DropTable(
                name: "refresh_tokens");

            migrationBuilder.DropTable(
                name: "security_flags");

            migrationBuilder.DropTable(
                name: "table_escrow");

            migrationBuilder.DropTable(
                name: "user_cosmetics");

            migrationBuilder.DropTable(
                name: "user_equipped");

            migrationBuilder.DropTable(
                name: "wallets");

            migrationBuilder.DropTable(
                name: "cosmetics");

            migrationBuilder.DropTable(
                name: "users");
        }
    }
}
