using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RoomsAndPush : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "push_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    platform = table.Column<string>(type: "text", nullable: false),
                    environment = table.Column<string>(type: "text", nullable: false),
                    token = table.Column<string>(type: "text", nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    device_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("push_devices_pkey", x => x.id);
                    table.CheckConstraint("ck_push_environment", "environment = 'production' OR environment = 'sandbox' AND platform = 'ios'");
                    table.CheckConstraint("ck_push_platform", "platform IN ('android','ios')");
                    table.CheckConstraint("ck_push_token", "octet_length(token) BETWEEN 1 AND 4096 AND octet_length(token_hash) = 32");
                    table.ForeignKey(
                        name: "push_devices_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "push_preferences",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invites_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    show_nickname = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("push_preferences_pkey", x => x.user_id);
                    table.ForeignKey(
                        name: "push_preferences_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "room_encounters",
                columns: table => new
                {
                    owner = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    peer = table.Column<Guid>(type: "uuid", nullable: false),
                    entered = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("room_encounters_pkey", x => new { x.owner, x.member_id });
                    table.CheckConstraint("ck_encounter_pair", "owner <> peer");
                    table.ForeignKey(
                        name: "room_encounters_owner_fkey",
                        column: x => x.owner,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "room_encounters_peer_fkey",
                        column: x => x.peer,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "room_invites",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host = table.Column<Guid>(type: "uuid", nullable: false),
                    guest = table.Column<Guid>(type: "uuid", nullable: true),
                    delivered = table.Column<bool>(type: "boolean", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("room_invites_pkey", x => x.id);
                    table.CheckConstraint("ck_invite_closed", "(outcome IS NULL) = (closed_at IS NULL)");
                    table.CheckConstraint("ck_invite_delivered", "guest IS NOT NULL OR NOT delivered");
                    table.CheckConstraint("ck_invite_outcome", "outcome IN ('accepted','declined','canceled')");
                    table.CheckConstraint("ck_invite_pair", "host <> guest");
                    table.ForeignKey(
                        name: "room_invites_guest_fkey",
                        column: x => x.guest,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "room_invites_host_fkey",
                        column: x => x.host,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "room_quotas",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    rooms = table.Column<int>(type: "integer", nullable: false),
                    links = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("room_quotas_pkey", x => x.user_id);
                    table.CheckConstraint("ck_room_quota", "rooms >= 0 AND links >= 0");
                    table.ForeignKey(
                        name: "room_quotas_user_id_fkey",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "social_mutes",
                columns: table => new
                {
                    owner = table.Column<Guid>(type: "uuid", nullable: false),
                    peer = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("social_mutes_pkey", x => new { x.owner, x.peer });
                    table.CheckConstraint("ck_mute_pair", "owner <> peer");
                    table.ForeignKey(
                        name: "social_mutes_owner_fkey",
                        column: x => x.owner,
                        principalTable: "users",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "social_mutes_peer_fkey",
                        column: x => x.peer,
                        principalTable: "users",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ix_push_last_used",
                table: "push_devices",
                column: "last_used_at");

            migrationBuilder.CreateIndex(
                name: "ix_push_user",
                table: "push_devices",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_push_token",
                table: "push_devices",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_encounters_expiry",
                table: "room_encounters",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_encounters_owner",
                table: "room_encounters",
                columns: new[] { "owner", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_encounters_peer",
                table: "room_encounters",
                column: "peer");

            migrationBuilder.CreateIndex(
                name: "ix_invites_created",
                table: "room_invites",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_invites_guest",
                table: "room_invites",
                columns: new[] { "guest", "expires_at" });

            migrationBuilder.CreateIndex(
                name: "ix_invites_host",
                table: "room_invites",
                columns: new[] { "host", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_room_quotas_since",
                table: "room_quotas",
                column: "since");

            migrationBuilder.CreateIndex(
                name: "ix_mutes_peer",
                table: "social_mutes",
                column: "peer");

            migrationBuilder.Sql(RoomFunctions.FinalizeDeletion);
            migrationBuilder.Sql(RoomFunctions.Purge);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ModerationFunctions.FinalizeDeletion);
            migrationBuilder.Sql(ModerationFunctions.Purge);

            migrationBuilder.DropTable(
                name: "push_devices");

            migrationBuilder.DropTable(
                name: "push_preferences");

            migrationBuilder.DropTable(
                name: "room_encounters");

            migrationBuilder.DropTable(
                name: "room_invites");

            migrationBuilder.DropTable(
                name: "room_quotas");

            migrationBuilder.DropTable(
                name: "social_mutes");
        }
    }
}
