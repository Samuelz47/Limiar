using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>
    /// Versos novos (02 §4, P-750, D-238): entram Eclipse e Portal, e Ondas passa a se chamar Maré. Só dados: aplica de novo
    /// <c>Seed/cosmetics.sql</c>, que é idempotente.
    /// </summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261226200000_NewCardBacks")]
    public partial class NewCardBacks : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(ShopSeed.ReadSeed());

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sem desfazer: o catálogo pode ter posse de usuários (FK).
        }
    }
}
