using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountLinkAndDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "refresh_tokens_revoked_reason_check",
                table: "refresh_tokens");

            migrationBuilder.DropIndex(
                name: "IX_auth_identities_user_id",
                table: "auth_identities");

            // SQL à mão: o Npgsql não sabe tirar rótulo de enum, então o Down o deixa e o Up tem de aceitar que ele já exista.
            migrationBuilder.Sql("ALTER TYPE ledger_reason ADD VALUE IF NOT EXISTS 'account_deleted';");

            migrationBuilder.AlterColumn<byte[]>(
                name: "device_hash",
                table: "users",
                type: "bytea",
                nullable: true,
                oldClrType: typeof(byte[]),
                oldType: "bytea");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "deletion_by_code",
                table: "users",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deletion_opened_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deletion_requested_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deletion_scheduled_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deletion_source",
                table: "users",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "created_at",
                table: "refresh_tokens",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.AddColumn<byte[]>(
                name: "device_hash",
                table: "refresh_tokens",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "signup_marks",
                columns: table => new
                {
                    subject_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    blocked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    release_on = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("signup_marks_pkey", x => x.subject_hash);
                    table.CheckConstraint("signup_marks_subject_hash_check", "octet_length(subject_hash) = 32");
                });

            migrationBuilder.CreateIndex(
                name: "ix_users_deletion",
                table: "users",
                columns: new[] { "status", "deletion_scheduled_at" },
                filter: "status <> 'active' OR deletion_scheduled_at IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_deleted",
                table: "users",
                sql: "(status = 'deleted') = (deleted_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_deletion_source",
                table: "users",
                sql: "deletion_source IN ('app','web')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_device",
                table: "users",
                sql: "device_hash IS NOT NULL OR status = 'deleted'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_status",
                table: "users",
                sql: "status IN ('active','banned','deleting','deleted')");

            migrationBuilder.AddCheckConstraint(
                name: "refresh_tokens_revoked_reason_check",
                table: "refresh_tokens",
                sql: "revoked_reason IS NULL OR revoked_reason IN ('rotated','replaced','reuse','banned','ended')");

            migrationBuilder.CreateIndex(
                name: "ux_auth_identities_user_provider",
                table: "auth_identities",
                columns: new[] { "user_id", "provider" },
                unique: true);

            migrationBuilder.Sql(AccountModel.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AccountModel.Down);

            migrationBuilder.DropTable(
                name: "signup_marks");

            migrationBuilder.DropIndex(
                name: "ix_users_deletion",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_deleted",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_deletion_source",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_device",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_status",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "refresh_tokens_revoked_reason_check",
                table: "refresh_tokens");

            migrationBuilder.DropIndex(
                name: "ux_auth_identities_user_provider",
                table: "auth_identities");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "deletion_by_code",
                table: "users");

            migrationBuilder.DropColumn(
                name: "deletion_opened_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "deletion_requested_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "deletion_scheduled_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "deletion_source",
                table: "users");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "refresh_tokens");

            migrationBuilder.DropColumn(
                name: "device_hash",
                table: "refresh_tokens");

            migrationBuilder.AlterColumn<byte[]>(
                name: "device_hash",
                table: "users",
                type: "bytea",
                nullable: false,
                defaultValue: new byte[0],
                oldClrType: typeof(byte[]),
                oldType: "bytea",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "refresh_tokens_revoked_reason_check",
                table: "refresh_tokens",
                sql: "revoked_reason IS NULL OR revoked_reason IN ('rotated','replaced','reuse','banned')");

            migrationBuilder.CreateIndex(
                name: "IX_auth_identities_user_id",
                table: "auth_identities",
                column: "user_id");
        }
    }
}
