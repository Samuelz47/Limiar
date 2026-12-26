using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// O papel restrito da api (<c>limiar_app</c>) num contêiner de teste, criado pelos scripts reais de <c>infra/postgres</c>. É com
/// ele que os testes sobem o <c>Program</c> em <c>Production</c>, onde o perfil de produção é o padrão (P-97) e recusa o superusuário.
/// </summary>
internal static class AppRole
{
    private const string Password = "app-test-0123456789";

    /// <summary>Cria os papéis e aplica o <c>grants.sql</c> em <paramref name="database"/>, que já tem de estar migrado.</summary>
    public static async Task CreateAsync(PostgreSqlContainer container, string database)
    {
        foreach (var file in new[] { "roles.sql", "grants.sql" })
            await container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(RepoRoot(), "infra", "postgres", file)), "/tmp/" + file);
        await PsqlAsync(container, "postgres", "-v", "owner_pw=owner-test-0123456789", "-v", $"app_pw={Password}", "-f", "/tmp/roles.sql");
        await PsqlAsync(container, database, "-c", "GRANT USAGE ON SCHEMA public TO limiar_app", "-f", "/tmp/grants.sql");
    }

    public static string ConnectionString(string superuser) =>
        new NpgsqlConnectionStringBuilder(superuser) { Username = "limiar_app", Password = Password }.ConnectionString;

    private static async Task PsqlAsync(PostgreSqlContainer container, string database, params string[] args)
    {
        var r = await container.ExecAsync(["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", database, .. args]);
        if (r.ExitCode != 0) throw new InvalidOperationException($"psql falhou ({r.ExitCode}): {r.Stderr}");
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "infra", "postgres", "roles.sql"))) return d.FullName;
        throw new DirectoryNotFoundException("infra/postgres/roles.sql não encontrado acima de " + AppContext.BaseDirectory);
    }
}
