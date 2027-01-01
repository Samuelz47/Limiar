using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModerationDeadlines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_moderation_until",
                table: "social_moderation");

            migrationBuilder.AddCheckConstraint(
                name: "ck_moderation_until",
                table: "social_moderation",
                sql: "(action <> 'suspend_social' OR until IS NOT NULL) AND (until IS NULL OR action IN ('erase_nickname','suspend_social'))");

            migrationBuilder.Sql(ModerationFunctions.DeadlinesUp);
            migrationBuilder.Sql(ModerationFunctions.ErasedNicknameUp);
            migrationBuilder.Sql(ModerationFunctions.DeadlinesPurge);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_moderation_until",
                table: "social_moderation");

            migrationBuilder.Sql(RoomFunctions.Purge);
            migrationBuilder.Sql(ModerationFunctions.DeadlinesDown);

            migrationBuilder.AddCheckConstraint(
                name: "ck_moderation_until",
                table: "social_moderation",
                sql: "(action IN ('erase_nickname','suspend_social')) = (until IS NOT NULL)");
        }
    }
}
