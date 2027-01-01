using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PrivateMatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_private",
                table: "hand_history",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "private_bot_daily",
                columns: table => new
                {
                    day_utc = table.Column<DateOnly>(type: "date", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hands = table.Column<int>(type: "integer", nullable: false),
                    net_vs_bots = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("private_bot_daily_pkey", x => new { x.day_utc, x.user_id });
                    table.CheckConstraint("ck_private_bot_hands", "hands > 0");
                    table.ForeignKey(
                        name: "private_bot_daily_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "private_pair_daily",
                columns: table => new
                {
                    day_utc = table.Column<DateOnly>(type: "date", nullable: false),
                    user_low = table.Column<Guid>(type: "uuid", nullable: false),
                    user_high = table.Column<Guid>(type: "uuid", nullable: false),
                    hands = table.Column<int>(type: "integer", nullable: false),
                    flow_low_to_high = table.Column<long>(type: "bigint", nullable: false),
                    flow_high_to_low = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("private_pair_daily_pkey", x => new { x.day_utc, x.user_low, x.user_high });
                    table.CheckConstraint("ck_private_pair_flow", "flow_low_to_high >= 0 AND flow_high_to_low >= 0");
                    table.CheckConstraint("ck_private_pair_hands", "hands > 0");
                    table.CheckConstraint("ck_private_pair_order", "user_low < user_high");
                    table.ForeignKey(
                        name: "private_pair_daily_user_high_fkey",
                        column: x => x.user_high,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "private_pair_daily_user_low_fkey",
                        column: x => x.user_low,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "private_table_entries",
                columns: table => new
                {
                    table_id = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_via = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("private_table_entries_pkey", x => new { x.table_id, x.user_id });
                    table.CheckConstraint("ck_private_entry_via", "entry_via IN ('host','link','invite')");
                    table.ForeignKey(
                        name: "private_table_entries_host_user_id_fkey",
                        column: x => x.host_user_id,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "private_table_entries_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_wallet_operations_exits",
                table: "wallet_operations",
                columns: new[] { "user_id", "created_at" },
                filter: "kind IN ('cashout','crash')");

            migrationBuilder.CreateIndex(
                name: "ix_hand_history_private",
                table: "hand_history",
                column: "ended_at",
                filter: "is_private");

            migrationBuilder.CreateIndex(
                name: "ix_private_bot_user",
                table: "private_bot_daily",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_private_pair_high",
                table: "private_pair_daily",
                column: "user_high");

            migrationBuilder.CreateIndex(
                name: "ix_private_pair_low",
                table: "private_pair_daily",
                column: "user_low");

            migrationBuilder.CreateIndex(
                name: "ix_private_entries_host",
                table: "private_table_entries",
                column: "host_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_private_entries_time",
                table: "private_table_entries",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_private_entries_user",
                table: "private_table_entries",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.Sql(PrivateMatchModel.Purge);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ModerationFunctions.DeadlinesPurge);

            migrationBuilder.DropTable(
                name: "private_bot_daily");

            migrationBuilder.DropTable(
                name: "private_pair_daily");

            migrationBuilder.DropTable(
                name: "private_table_entries");

            migrationBuilder.DropIndex(
                name: "ix_wallet_operations_exits",
                table: "wallet_operations");

            migrationBuilder.DropIndex(
                name: "ix_hand_history_private",
                table: "hand_history");

            migrationBuilder.DropColumn(
                name: "is_private",
                table: "hand_history");
        }
    }
}
