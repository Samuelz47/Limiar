using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>Compra em dúvida: a conta que apresentou a transação (03 §3.9.9 e §5.2, P-695, D-229).</summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261226120000_PurchasePresenter")]
    public partial class PurchasePresenter : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.PresenterUp);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(PurchaseModel.PresenterDown);
    }
}
