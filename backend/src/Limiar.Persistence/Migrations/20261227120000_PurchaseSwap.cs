using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>Troca da conta de um crédito manual feito na conta errada (03 §3.9.9 e §5.2, P-662, D-255).</summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261227120000_PurchaseSwap")]
    public partial class PurchaseSwap : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.SwapUp);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.SwapDown);
    }
}
