using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Persistence.Tests;

/// <summary>
/// P-127: o passo `migrate` do deploy aplica o script idempotente do EF com o psql. Um migrationBuilder.Sql sem ';' final
/// vira erro de sintaxe dentro do bloco DO $EF$. Aqui o mesmo script é gerado e aplicado pelo psql, duas vezes, num banco vazio.
/// </summary>
public sealed class MigrateScriptTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public Task InitializeAsync() => _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();

    [Fact]
    public async Task Script_idempotente_roda_no_psql_duas_vezes()
    {
        await using var ds = LimiarDbContext.CreateDataSource(_container.GetConnectionString());
        await using var db = new LimiarDbContext(LimiarDbContext.BuildOptions(ds));
        var script = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        var path = Path.Combine(Path.GetTempPath(), $"schema-{Guid.NewGuid():N}.sql");
        await File.WriteAllTextAsync(path, script);
        try
        {
            await _container.CopyAsync(path, "/tmp/schema.sql");
        }
        finally { File.Delete(path); }

        for (var run = 1; run <= 2; run++)
        {
            var r = await _container.ExecAsync(["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", "postgres", "-f", "/tmp/schema.sql"]);
            Assert.True(r.ExitCode == 0, $"execução {run} do script falhou:\n{r.Stderr}");
        }

        await using var conn = await ds.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM \"__EFMigrationsHistory\"", conn);
        Assert.Equal(db.Database.GetMigrations().Count(), Convert.ToInt32(await cmd.ExecuteScalarAsync()));
    }
}
