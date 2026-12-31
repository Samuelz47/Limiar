using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SocialModeration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "nickname_locked_until",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "social_suspended_until",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "social_moderation",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "text", nullable: false),
                    undoes = table.Column<long>(type: "bigint", nullable: true),
                    days = table.Column<int>(type: "integer", nullable: true),
                    until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    nickname = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    @operator = table.Column<string>(name: "operator", type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("social_moderation_pkey", x => x.id);
                    table.CheckConstraint("ck_moderation_action", "action IN ('no_action','erase_nickname','suspend_social','undo')");
                    table.CheckConstraint("ck_moderation_undo", "(action = 'undo') = (undoes IS NOT NULL)");
                    table.CheckConstraint("ck_moderation_until", "(action IN ('erase_nickname','suspend_social')) = (until IS NOT NULL)");
                    table.ForeignKey(
                        name: "social_moderation_subject_fkey",
                        column: x => x.subject,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_moderation_created",
                table: "social_moderation",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_moderation_report",
                table: "social_moderation",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "ix_moderation_subject",
                table: "social_moderation",
                column: "subject");

            migrationBuilder.CreateIndex(
                name: "ux_moderation_undoes",
                table: "social_moderation",
                column: "undoes",
                unique: true);

            migrationBuilder.Sql(ModerationFunctions.Up);
            migrationBuilder.Sql(ModerationFunctions.FinalizeDeletion);
            migrationBuilder.Sql(ModerationFunctions.Purge);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SocialFunctions.FinalizeDeletion);
            migrationBuilder.Sql(SocialFunctions.Purge);
            migrationBuilder.Sql(ModerationFunctions.Down);

            migrationBuilder.DropTable(
                name: "social_moderation");

            migrationBuilder.DropColumn(
                name: "nickname_locked_until",
                table: "users");

            migrationBuilder.DropColumn(
                name: "social_suspended_until",
                table: "users");
        }
    }
}
