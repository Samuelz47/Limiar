using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Social : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "nickname",
                table: "users",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "nickname_next_change_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "previous_nickname",
                table: "users",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "previous_nickname_until",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "rules_accepted_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "friend_codes",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    address = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("friend_codes_pkey", x => x.user_id);
                    table.CheckConstraint("ck_friend_code", "code COLLATE \"C\" ~ '^[0-9A-HJKMNP-TV-Z]{10}$'");
                    table.ForeignKey(
                        name: "friend_codes_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "friend_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    sender = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient = table.Column<Guid>(type: "uuid", nullable: true),
                    address = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    hidden = table.Column<bool>(type: "boolean", nullable: false),
                    rotated = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("friend_requests_pkey", x => x.id);
                    table.CheckConstraint("ck_request_expiry", "expires_at > created_at");
                    table.CheckConstraint("ck_request_pair", "sender <> recipient");
                    table.CheckConstraint("ck_request_receipt", "recipient IS NOT NULL OR hidden");
                    table.CheckConstraint("ck_request_rotated", "hidden OR NOT rotated");
                    table.ForeignKey(
                        name: "friend_requests_recipient_fkey",
                        column: x => x.recipient,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "friend_requests_sender_fkey",
                        column: x => x.sender,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "friendships",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    first_user = table.Column<Guid>(type: "uuid", nullable: false),
                    second_user = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("friendships_pkey", x => x.id);
                    table.CheckConstraint("ck_friendship_pair", "first_user < second_user");
                    table.ForeignKey(
                        name: "friendships_first_user_fkey",
                        column: x => x.first_user,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "friendships_second_user_fkey",
                        column: x => x.second_user,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "social_history",
                columns: table => new
                {
                    owner = table.Column<Guid>(type: "uuid", nullable: false),
                    relation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    peer = table.Column<Guid>(type: "uuid", nullable: false),
                    request = table.Column<bool>(type: "boolean", nullable: false),
                    refused = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("social_history_pkey", x => new { x.owner, x.relation_id });
                    table.CheckConstraint("ck_history_pair", "owner <> peer");
                    table.ForeignKey(
                        name: "social_history_owner_fkey",
                        column: x => x.owner,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "social_history_peer_fkey",
                        column: x => x.peer,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "social_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    reporter = table.Column<Guid>(type: "uuid", nullable: true),
                    subject = table.Column<Guid>(type: "uuid", nullable: true),
                    nickname = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    previous_nickname = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("social_reports_pkey", x => x.id);
                    table.CheckConstraint("ck_report_anonymous", "subject IS NOT NULL OR nickname IS NULL AND previous_nickname IS NULL");
                    table.CheckConstraint("ck_report_pair", "reporter <> subject");
                    table.CheckConstraint("ck_report_reason", "reason IN ('offensive_name','harassment','other')");
                    table.ForeignKey(
                        name: "social_reports_reporter_fkey",
                        column: x => x.reporter,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "social_reports_subject_fkey",
                        column: x => x.subject,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "user_blocks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    blocker = table.Column<Guid>(type: "uuid", nullable: false),
                    blocked = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("user_blocks_pkey", x => x.id);
                    table.CheckConstraint("ck_block_pair", "blocker <> blocked");
                    table.ForeignKey(
                        name: "user_blocks_blocked_fkey",
                        column: x => x.blocked,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "user_blocks_blocker_fkey",
                        column: x => x.blocker,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_users_previous_nickname",
                table: "users",
                column: "previous_nickname_until",
                filter: "previous_nickname_until IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_friend_codes_address",
                table: "friend_codes",
                column: "address",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_friend_codes_code",
                table: "friend_codes",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_requests_expiry",
                table: "friend_requests",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_requests_recipient",
                table: "friend_requests",
                columns: new[] { "recipient", "hidden" });

            migrationBuilder.CreateIndex(
                name: "ux_requests_address",
                table: "friend_requests",
                columns: new[] { "sender", "address" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_requests_pair",
                table: "friend_requests",
                columns: new[] { "sender", "recipient" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_friendships_second",
                table: "friendships",
                column: "second_user");

            migrationBuilder.CreateIndex(
                name: "ux_friendships_pair",
                table: "friendships",
                columns: new[] { "first_user", "second_user" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_history_expiry",
                table: "social_history",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_history_peer",
                table: "social_history",
                column: "peer");

            migrationBuilder.CreateIndex(
                name: "ix_history_refused",
                table: "social_history",
                columns: new[] { "owner", "peer" },
                filter: "refused");

            migrationBuilder.CreateIndex(
                name: "ix_reports_created",
                table: "social_reports",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_reports_pair",
                table: "social_reports",
                columns: new[] { "reporter", "subject", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_reports_subject",
                table: "social_reports",
                column: "subject");

            migrationBuilder.CreateIndex(
                name: "ix_blocks_blocked",
                table: "user_blocks",
                column: "blocked");

            migrationBuilder.CreateIndex(
                name: "ux_blocks_pair",
                table: "user_blocks",
                columns: new[] { "blocker", "blocked" },
                unique: true);

            migrationBuilder.Sql(SocialFunctions.FinalizeDeletion);
            migrationBuilder.Sql(SocialFunctions.Purge);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PurchaseModel.SwapFinalize);
            migrationBuilder.Sql(PurchaseModel.PurchasePurgePersonal);

            migrationBuilder.DropTable(
                name: "friend_codes");

            migrationBuilder.DropTable(
                name: "friend_requests");

            migrationBuilder.DropTable(
                name: "friendships");

            migrationBuilder.DropTable(
                name: "social_history");

            migrationBuilder.DropTable(
                name: "social_reports");

            migrationBuilder.DropTable(
                name: "user_blocks");

            migrationBuilder.DropIndex(
                name: "ix_users_previous_nickname",
                table: "users");

            migrationBuilder.DropColumn(
                name: "nickname",
                table: "users");

            migrationBuilder.DropColumn(
                name: "nickname_next_change_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "previous_nickname",
                table: "users");

            migrationBuilder.DropColumn(
                name: "previous_nickname_until",
                table: "users");

            migrationBuilder.DropColumn(
                name: "rules_accepted_at",
                table: "users");
        }
    }
}
