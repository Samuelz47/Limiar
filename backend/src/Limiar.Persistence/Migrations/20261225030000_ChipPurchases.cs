using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>
    /// Compra de fichas (03 §5.2, M4-T39). O <c>Down</c> deixa os três rótulos no <c>ledger_reason</c>: o PostgreSQL não tira rótulo.
    /// </summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261225030000_ChipPurchases")]
    public partial class ChipPurchases : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var reason in new[] { "chip_purchase", "purchase_refund", "purchase_refund_reversed" })
                migrationBuilder.Sql($"ALTER TYPE ledger_reason ADD VALUE IF NOT EXISTS '{reason}';");
            migrationBuilder.Sql(PurchaseModel.Up);
        }

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.Down);
    }
}
