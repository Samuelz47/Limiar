using Limiar.Persistence;
using Limiar.Server.Tables;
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
/// <para>
/// <b>Conferência do ledger de cada mesa recuperada</b> (P-186, M4-T29; como o encerramento da mesa suspensa, P-182): depois
/// das devoluções, o ledger de cada mesa que tinha escrow (Σ débitos − estornos − cash-outs com <c>ref_id</c> = mesa) tem de
/// ter voltado a 0. Diferente disso, a recuperação não acerta a diferença (ex.: a contribuição ao pote de quem saiu no meio
/// da mão anulada, LED-05/P-79; positivo = fichas debitadas que ninguém recebeu de volta) e sai o 4404 da mesa
/// (<see cref="IntegrityLog"/>, 04 A7.3) com o valor, para o ajuste manual. Nada muda no banco; leitura sem resposta só
/// vira log (a partida não depende dela).
/// </para>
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

        var tables = (await ledger.ListEscrowAsync(cancellationToken).ConfigureAwait(false))
            .Select(e => e.TableId).Distinct(StringComparer.Ordinal).ToList();
        Report = await ledger.RecoverEscrowAsync(cancellationToken).ConfigureAwait(false);
        if (Report.Refunded > 0 || Report.Skipped > 0)
            log.LogWarning(
                "Crash recovery: {Refunded} escrows devolvidos ({ToWallets} fichas para carteiras, {ToHouse} para a banca), {Skipped} pulados",
                Report.Refunded, Report.ToWallets, Report.ToHouse, Report.Skipped);
        else
            log.LogInformation("Crash recovery: nenhum escrow pendente");
        await AuditRecoveredTablesAsync(tables, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>P-186: o ledger de cada mesa recuperada voltou a 0? Diferente disso, 4404 da mesa com o valor.</summary>
    private async Task AuditRecoveredTablesAsync(IReadOnlyList<string> tables, CancellationToken cancellationToken)
    {
        var unbalanced = 0;
        foreach (var table in tables)
        {
            long net;
            try
            {
                net = await ledger.GetTableNetAsync(table, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                log.LogCritical(ex, "Crash recovery: ledger da mesa {TableId} não conferido depois da devolução (P-186)", table);
                continue;
            }
            if (net == 0)
                continue;
            unbalanced++;
            IntegrityLog.TableManualAdjust(log, table, net, "crash recovery: o ledger da mesa não voltou a 0 depois de devolver " +
                "todo o escrow; positivo: fichas debitadas que ninguém recebeu de volta (ex.: contribuição ao pote de quem saiu " +
                "no meio da mão anulada)");
        }
        if (tables.Count > 0)
            log.LogInformation("Crash recovery: ledger conferido em {Tables} mesa(s), {Unbalanced} com diferença (P-186)",
                tables.Count, unbalanced);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
