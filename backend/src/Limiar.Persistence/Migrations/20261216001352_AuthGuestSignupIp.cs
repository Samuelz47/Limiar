using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthGuestSignupIp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "signup_ip_hash",
                table: "users",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "signup_net_hash",
                table: "users",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_users_signup_ip",
                table: "users",
                columns: new[] { "signup_ip_hash", "created_at" },
                filter: "signup_ip_hash IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_users_signup_ip",
                table: "users");

            migrationBuilder.DropColumn(
                name: "signup_ip_hash",
                table: "users");

            migrationBuilder.DropColumn(
                name: "signup_net_hash",
                table: "users");
        }
    }
}
