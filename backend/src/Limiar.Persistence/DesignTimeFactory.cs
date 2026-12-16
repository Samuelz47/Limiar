using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Limiar.Persistence;

/// <summary>Só para `dotnet ef` (design-time). A string de conexão é fictícia: gerar migração não conecta.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<LimiarDbContext>
{
    public LimiarDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("LIMIAR_DESIGN_CONNECTION")
                 ?? "Host=localhost;Database=limiar_design;Username=design;Password=design";
        return new LimiarDbContext(LimiarDbContext.BuildOptions(LimiarDbContext.CreateDataSource(cs)));
    }
}
