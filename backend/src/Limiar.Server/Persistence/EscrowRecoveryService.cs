using Limiar.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Persistence;

/// <summary>
/// Crash recovery no boot (03 §5 regra 4, LED-05): devolve todo escrow restante ao dono (<c>crash_refund</c>) antes de o
/// servidor aceitar conexões. Roda em <see cref="IHostedLifecycleService.StartingAsync"/>, que o host chama antes do
/// <c>StartAsync</c> de qualquer serviço (inclusive o que abre o Kestrel), então nenhuma mesa nova existe ainda.
/// Com <c>Persistence:MigrateOnStartup = true</c>, aplica as migrações antes. Falha aqui derruba a partida: subir com
/// escrow de mesa morta deixaria fichas presas e o usuário em <c>ALREADY_SEATED</c>.
/// </summary>
public sealed class EscrowRecoveryService(
    LedgerService ledger, NpgsqlDataSource dataSource, PersistenceOptions options, ILogger<EscrowRecoveryService> log)
    : IHostedLifecycleService
{
    public LedgerRecoveryReport? Report { get; private set; }

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (options.MigrateOnStartup)
        {
            await using var db = new LimiarDbContext(LimiarDbContext.BuildOptions(dataSource));
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            log.LogInformation("PostgreSQL: migrações aplicadas");
        }

        if (!options.RecoverEscrowOnStartup)
        {
            log.LogWarning("Crash recovery desligado (Persistence:RecoverEscrowOnStartup=false): só para testes");
            return;
        }

        Report = await ledger.RecoverEscrowAsync(cancellationToken).ConfigureAwait(false);
        if (Report.Refunded > 0 || Report.Skipped > 0)
            log.LogWarning(
                "Crash recovery: {Refunded} escrows devolvidos ({ToWallets} fichas para carteiras, {ToHouse} para a banca), {Skipped} pulados",
                Report.Refunded, Report.ToWallets, Report.ToHouse, Report.Skipped);
        else
            log.LogInformation("Crash recovery: nenhum escrow pendente");
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
