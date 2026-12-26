using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>Trava de restauração (03 §5.3, P-572, D-214).</summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261225200000_RestoreHold")]
    public partial class RestoreHold : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(RestoreModel.Up);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(RestoreModel.Down);
    }
}
