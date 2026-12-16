using System;
using Limiar.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LedgerOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "house_ledger",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.SerialColumn),
                    tier = table.Column<RoomTier>(type: "room_tier", nullable: false),
                    delta = table.Column<long>(type: "bigint", nullable: false),
                    balance_after = table.Column<long>(type: "bigint", nullable: false),
                    reason = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ref_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("house_ledger_pkey", x => x.id);
                    table.UniqueConstraint("house_ledger_idempotency_key_key", x => x.idempotency_key);
                    table.CheckConstraint("house_ledger_delta_check", "delta <> 0");
                    table.CheckConstraint("house_ledger_reason_check", "reason IN ('bot_buyin','bot_rebuy','bot_cashout','crash_refund')");
                });

            migrationBuilder.CreateTable(
                name: "wallet_operations",
                columns: table => new
                {
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    owner_type = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tier = table.Column<RoomTier>(type: "room_tier", nullable: false),
                    table_id = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    seat = table.Column<short>(type: "smallint", nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    balance_after = table.Column<long>(type: "bigint", nullable: false),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("wallet_operations_pkey", x => x.idempotency_key);
                    table.CheckConstraint("wallet_operations_amount_check", "amount >= 0");
                    table.CheckConstraint("wallet_operations_kind_check", "kind IN ('buyin','topup','revert','cashout','crash')");
                    table.CheckConstraint("wallet_operations_owner_check", "(owner_type = 'user') = (user_id IS NOT NULL)");
                    table.CheckConstraint("wallet_operations_seat_check", "seat BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "wallet_operations_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_ledger_ref",
                table: "chip_ledger",
                column: "ref_id");

            migrationBuilder.CreateIndex(
                name: "ix_house_ledger_ref",
                table: "house_ledger",
                column: "ref_id");

            migrationBuilder.CreateIndex(
                name: "IX_wallet_operations_user_id",
                table: "wallet_operations",
                column: "user_id");

            // P-71 (D-049): append-only imposto no banco.
            migrationBuilder.Sql(LedgerModel.AppendOnlyUp);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(LedgerModel.AppendOnlyDown);

            migrationBuilder.DropTable(
                name: "house_ledger");

            migrationBuilder.DropTable(
                name: "wallet_operations");

            migrationBuilder.DropIndex(
                name: "ix_ledger_ref",
                table: "chip_ledger");
        }
    }
}
