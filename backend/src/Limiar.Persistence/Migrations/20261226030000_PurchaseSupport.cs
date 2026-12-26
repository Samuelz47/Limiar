using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>Compra em dúvida na Apple: creditar ou liberar (03 §3.9.9 e §5.2, P-659, D-218).</summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261226030000_PurchaseSupport")]
    public partial class PurchaseSupport : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.SupportUp);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.SupportDown);
    }
}
