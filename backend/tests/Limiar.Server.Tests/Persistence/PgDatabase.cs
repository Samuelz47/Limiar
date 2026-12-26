using Limiar.Persistence;
using Limiar.Server.Wallet;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// Um PostgreSQL 17 descartável para todos os testes da coleção <c>pg</c> (mesma imagem da M4-T1). O esquema vem só das
/// migrações, aplicadas uma vez num banco-modelo; cada teste ganha um banco novo copiado dele (<see cref="CreateAsync"/>),
/// então nenhum teste vê saldo, banca ou chave de outro.
/// </summary>
public sealed class PgContainerFixture : IAsyncLifetime
{
    private const string Template = "limiar_template";
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly SemaphoreSlim _create = new(1, 1);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await AdminAsync($"CREATE DATABASE {Template}");
        await using (var ds = LimiarDbContext.CreateDataSource(ConnectionString(Template)))
        await using (var db = new LimiarDbContext(LimiarDbContext.BuildOptions(ds)))
            await db.Database.MigrateAsync();
        await AppRole.CreateAsync(_container, Template); // os grants vão junto na cópia do modelo
        NpgsqlConnection.ClearAllPools(); // o modelo não pode ter conexões abertas na cópia
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database }.ConnectionString;

    /// <summary>Banco novo, já migrado (cópia do modelo).</summary>
    public async Task<PgDatabase> CreateAsync()
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await _create.WaitAsync();
        try { await AdminAsync($"CREATE DATABASE {name} TEMPLATE {Template}"); }
        finally { _create.Release(); }
        return new PgDatabase(ConnectionString(name));
    }

    /// <summary>Banco novo e vazio (sem migração): devolve a string de conexão.</summary>
    public async Task<string> CreateEmptyAsync()
    {
        var name = "e_" + Guid.NewGuid().ToString("N");
        await AdminAsync($"CREATE DATABASE {name}");
        return ConnectionString(name);
    }

    private async Task AdminAsync(string sql)
    {
        await using var c = new NpgsqlConnection(ConnectionString("postgres"));
        await c.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, c);
        await cmd.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("pg")]
public sealed class PgCollection : ICollectionFixture<PgContainerFixture>;

/// <summary>Um banco de teste com o ledger e os adaptadores Pg, mais atalhos para criar contas e somar fichas.</summary>
public sealed class PgDatabase(string connectionString) : IAsyncDisposable
{
    public string ConnectionString { get; } = connectionString;
    /// <summary>O mesmo banco com o papel da api: para subir o <c>Program</c> em <c>Production</c> (P-97).</summary>
    public string AppConnectionString => AppRole.ConnectionString(ConnectionString);
    public NpgsqlDataSource DataSource { get; } = LimiarDbContext.CreateDataSource(connectionString);
    public LedgerService Ledger => _ledger ??= new LedgerService(DataSource);
    public PgWalletService Wallet => _wallet ??= new PgWalletService(Ledger);
    public PgEscrowStore Escrow => _escrow ??= new PgEscrowStore(Ledger);

    private LedgerService? _ledger;
    private PgWalletService? _wallet;
    private PgEscrowStore? _escrow;

    /// <summary>Cria usuário + carteira com <paramref name="balance"/> (lançado como <c>signup_grant</c>). Devolve o id (uuid "D").</summary>
    public async Task<string> NewUserAsync(long balance, Guid? id = null)
    {
        var uid = id ?? Guid.NewGuid();
        await ExecAsync($"""
            INSERT INTO users (id, display_name, device_hash) VALUES ('{uid}', 'u_{uid.ToString("N")[..8]}', '\x{uid:N}'::bytea);
            INSERT INTO wallets (user_id, balance) VALUES ('{uid}', {balance});
            """);
        if (balance > 0)
            await ExecAsync($"""
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key)
                VALUES ('{uid}', {balance}, {balance}, 'signup_grant', 'signup:{uid}')
                """);
        return uid.ToString("D");
    }

    /// <summary>Ajusta o saldo pelo ledger (<c>admin_adjust</c>), como um ajuste manual faria.</summary>
    public async Task SetBalanceAsync(string userId, long balance)
    {
        var delta = balance - await ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'");
        if (delta == 0) return;
        await ExecAsync($"""
            UPDATE wallets SET balance = {balance} WHERE user_id = '{userId}';
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key)
            VALUES ('{userId}', {delta}, {balance}, 'admin_adjust', 'adjust:{Guid.NewGuid():N}');
            """);
    }

    /// <summary>Σ concedido às contas (cadastro + ajustes): a conservação compara com isto (regra de ouro 6).</summary>
    public Task<long> GrantedAsync() =>
        ScalarAsync("SELECT COALESCE(SUM(delta), 0)::bigint FROM chip_ledger WHERE reason IN ('signup_grant', 'admin_adjust')");

    /// <summary>Σ carteiras + Σ escrow + Σ bancas.</summary>
    public Task<long> ChipsInSystemAsync() => ScalarAsync("""
        SELECT (SELECT COALESCE(SUM(balance), 0) FROM wallets)::bigint
             + (SELECT COALESCE(SUM(stack), 0) FROM table_escrow)::bigint
             + (SELECT COALESCE(SUM(balance), 0) FROM house_accounts)::bigint
        """);

    /// <summary>Lançamentos de mesa (sem cadastro/ajuste), no formato do ledger em memória.</summary>
    public async Task<IReadOnlyList<LedgerEntry>> TableLedgerAsync()
    {
        await using var cmd = DataSource.CreateCommand("""
            SELECT 'user:' || user_id::text, delta, balance_after, reason::text, ref_id, idempotency_key, created_at, id FROM chip_ledger
              WHERE reason NOT IN ('signup_grant', 'admin_adjust')
            UNION ALL
            SELECT 'house:' || tier::text, delta, balance_after, reason, ref_id, idempotency_key, created_at, id FROM house_ledger
            ORDER BY 7, 8
            """);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<LedgerEntry>();
        while (await r.ReadAsync())
            list.Add(new LedgerEntry(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        return list;
    }

    public async Task<long> ScalarAsync(string sql)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        return await cmd.ExecuteScalarAsync() is { } v and not DBNull ? Convert.ToInt64(v) : 0;
    }

    public async Task<int> ExecAsync(string sql)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        return await cmd.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync() => await DataSource.DisposeAsync();
}
