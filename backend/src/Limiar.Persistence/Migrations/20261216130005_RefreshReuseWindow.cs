using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RefreshReuseWindow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "replaced_by",
                table: "refresh_tokens",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "revoked_reason",
                table: "refresh_tokens",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_wallet_operations_table",
                table: "wallet_operations",
                column: "table_id");

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_replaced_by",
                table: "refresh_tokens",
                column: "replaced_by");

            // Tokens revogados antes da D-053 não têm motivo: ficam como "reuse", fora da janela de tolerância (conservador).
            migrationBuilder.Sql("UPDATE refresh_tokens SET revoked_reason = 'reuse' WHERE revoked_at IS NOT NULL AND revoked_reason IS NULL;");

            migrationBuilder.AddCheckConstraint(
                name: "refresh_tokens_revoked_check",
                table: "refresh_tokens",
                sql: "(revoked_reason IS NULL) = (revoked_at IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "refresh_tokens_revoked_reason_check",
                table: "refresh_tokens",
                sql: "revoked_reason IS NULL OR revoked_reason IN ('rotated','replaced','reuse','banned')");

            migrationBuilder.AddForeignKey(
                name: "refresh_tokens_replaced_by_fkey",
                table: "refresh_tokens",
                column: "replaced_by",
                principalTable: "refresh_tokens",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "refresh_tokens_replaced_by_fkey",
                table: "refresh_tokens");

            migrationBuilder.DropIndex(
                name: "ix_wallet_operations_table",
                table: "wallet_operations");

            migrationBuilder.DropIndex(
                name: "ix_refresh_tokens_replaced_by",
                table: "refresh_tokens");

            migrationBuilder.DropCheckConstraint(
                name: "refresh_tokens_revoked_check",
                table: "refresh_tokens");

            migrationBuilder.DropCheckConstraint(
                name: "refresh_tokens_revoked_reason_check",
                table: "refresh_tokens");

            migrationBuilder.DropColumn(
                name: "replaced_by",
                table: "refresh_tokens");

            migrationBuilder.DropColumn(
                name: "revoked_reason",
                table: "refresh_tokens");
        }
    }
}
