using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Persistence;

/// <summary>
/// Perfil de produção do banco (M4-T15, P-86, SEC-M4L-05 e SEC-M4L-07 a): com <c>Persistence:EnforceProductionProfile</c>
/// ligado (padrão fora de <c>Development</c> e <c>Staging</c>, P-97 e P-694; o compose de <c>infra/</c> liga também no staging), a api recusa subir se
/// (1) a migração está ligada na partida
/// (a migração é o passo <c>migrate</c> do deploy, com o <c>limiar_owner</c>), (2) o crash recovery está desligado, ou
/// (3) a conta conectada tem privilégio demais: superusuário/CREATEROLE/CREATEDB/REPLICATION/BYPASSRLS, é (ou herda de) dona
/// de tabela do schema <c>public</c>, ou pode criar objetos nele. Dona das tabelas, a conta poderia desligar o trigger
/// append-only do ledger (<c>ALTER TABLE … DISABLE TRIGGER</c>). Roda em <see cref="IHostedLifecycleService.StartingAsync"/>,
/// antes da migração e do crash recovery (o registro vem antes deles em <c>AddLimiarPostgres</c>).
/// </summary>
public sealed class PersistenceProfileGuard(
    PersistenceOptions options, NpgsqlDataSource dataSource, IHostEnvironment environment, ILogger<PersistenceProfileGuard> log) : IHostedLifecycleService
{
    private const string RoleSql = """
        SELECT r.rolname::text,
               (r.rolsuper OR r.rolcreaterole OR r.rolcreatedb OR r.rolreplication OR r.rolbypassrls) AS privileged,
               EXISTS (SELECT 1 FROM pg_class c
                       WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
                         AND pg_has_role(r.oid, c.relowner, 'USAGE')) AS owns_tables,
               has_schema_privilege(r.oid, 'public', 'CREATE') AS can_create
        FROM pg_roles r WHERE r.rolname = current_user
        """;

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (options.EnforceProductionProfile != true)
        {
            if (environment.IsProductionLike())
                log.LogWarning(
                    "PERFIL DE PRODUÇÃO DO BANCO DESLIGADO por Persistence:EnforceProductionProfile=false em {Environment}: a api não confere " +
                    "a conta conectada, a migração na partida, o crash recovery nem a trava de restauração. Tire a chave para religar (P-97)", environment.EnvironmentName);
            return;
        }

        if (options.MigrateOnStartup)
            throw new InvalidOperationException(
                "Persistence:MigrateOnStartup=true com EnforceProductionProfile: a migração é o passo `migrate` do deploy " +
                "(infra/README.md), com o limiar_owner; a api não migra (SEC-M4L-05).");
        if (!options.RecoverEscrowOnStartup)
            throw new InvalidOperationException(
                "Persistence:RecoverEscrowOnStartup=false com EnforceProductionProfile: sem o crash recovery, fichas ficam presas " +
                "no escrow depois de uma queda (SEC-M4L-07).");

        await using var cmd = dataSource.CreateCommand(RoleSql);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("PostgreSQL: não consegui identificar o papel conectado (pg_roles).");

        var role = reader.GetString(0);
        var problems = new List<string>();
        if (reader.GetBoolean(1)) problems.Add("tem atributo de superusuário/CREATEROLE/CREATEDB/REPLICATION/BYPASSRLS");
        if (reader.GetBoolean(2)) problems.Add("é dona das tabelas do schema public (ou herda de quem é)");
        if (reader.GetBoolean(3)) problems.Add("pode criar objetos no schema public");
        if (problems.Count > 0)
            throw new InvalidOperationException(
                $"PostgreSQL: a api conectou como '{role}', que {string.Join("; ", problems)}. " +
                "Use o papel limiar_app (infra/postgres/roles.sql): dono das tabelas pode desligar o trigger append-only do ledger (SEC-M4L-05).");

        log.LogInformation("PostgreSQL: a api conectou como '{Role}' (sem dono, sem CREATE, sem atributos de superusuário)", role);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
