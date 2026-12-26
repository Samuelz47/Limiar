using System.Reflection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Limiar.Persistence.Migrations
{
    /// <summary>Seed dos cosméticos da loja (02 §4): só dados, o modelo não muda. Fonte: <c>Seed/cosmetics.sql</c>.</summary>
    [DbContext(typeof(LimiarDbContext))]
    [Migration("20261216150000_ShopSeed")]
    public partial class ShopSeed : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ReadSeed());
        }

        internal static string ReadSeed()
        {
            using var s = typeof(ShopSeed).Assembly.GetManifestResourceStream("Limiar.Persistence.Seed.cosmetics.sql")
                ?? throw new InvalidOperationException("Recurso Seed/cosmetics.sql ausente.");
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sem desfazer: o catálogo pode ter posse de usuários (FK).
        }
    }
}
