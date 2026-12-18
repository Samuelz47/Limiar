using Limiar.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Persistence.Tests;

/// <summary>Um PostgreSQL 17 descartável por classe de teste; o esquema vem só das migrações (do zero).</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Mesma versão do infra/ (docker-compose do M4-T15 usa postgres:17-alpine).
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public PostgreSqlContainer Container => _container;

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = LimiarDbContext.CreateDataSource(_container.GetConnectionString());
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public LimiarDbContext NewContext() => new(LimiarDbContext.BuildOptions(DataSource));

    public async Task DisposeAsync()
    {
        if (DataSource is not null) await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }

    public async Task<int> ExecAsync(string sql)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        return await cmd.ExecuteNonQueryAsync();
    }
}
