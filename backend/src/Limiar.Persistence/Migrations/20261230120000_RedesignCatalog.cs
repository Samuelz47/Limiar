using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>
    /// Catálogo do redesign (02 §4, D-300): entram as mesas Jade e Nascente, e Dragão e Fênix saem de venda. Só dados. A
    /// posse e o avatar equipado de quem já os tem não mudam.
    /// </summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261230120000_RedesignCatalog")]
    public partial class RedesignCatalog : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ShopSeed.ReadSeed());
            // o `;` é obrigatório: o script idempotente do deploy põe isto dentro de um IF
            migrationBuilder.Sql("UPDATE cosmetics SET active = false WHERE sku IN ('avatar_dragon', 'avatar_phoenix');");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sem desfazer: o catálogo pode ter posse de usuários (FK).
        }
    }
}
