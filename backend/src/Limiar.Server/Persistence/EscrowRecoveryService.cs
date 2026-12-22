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
/// <b>Conferência do ledger de cada mesa recuperada</b> (P-186, M4-T29; P-256, D-119; como o encerramento da mesa suspensa,
/// P-182): logo depois da última devolução de cada mesa, antes de começar a seguinte, o ledger dela (Σ débitos − estornos −
/// cash-outs com <c>ref_id</c> = mesa) tem de ter voltado a 0. Diferente disso, a recuperação não acerta a diferença (ex.: a
/// contribuição ao pote de quem saiu no meio da mão anulada, LED-05/P-79; positivo = fichas debitadas que ninguém recebeu de
/// volta) e sai o 4404 da mesa (<see cref="IntegrityLog"/>, 04 A7.3) com o valor, para o ajuste manual. Assim uma recuperação
/// que cai no meio já alertou as mesas que esvaziou; a que ficou pela metade é conferida no boot que a terminar. Se a
/// devolução que falhou tinha gravado (só a resposta se perdeu) e era a última da mesa, a mesa é conferida antes de o erro
/// subir. Nada muda no banco; leitura sem resposta (até <see cref="LedgerService.OperationTimeout"/>) só vira log.
/// </para>
/// <para>
/// <b>Janela que resta:</b> nada no banco registra que a conferência foi feita, então a mesa fica sem alerta se o processo
/// morre entre o commit da última devolução dela e o log, se essa leitura fica sem resposta (log <c>Critical</c>), ou se o
/// commit sem resposta só termina no banco depois da verificação acima (03 §5 regra 4).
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
        var audited = new HashSet<string>(StringComparer.Ordinal);
        var unbalanced = 0;
        try
        {
            Report = await ledger.RecoverEscrowAsync(AuditAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // As devoluções vão em série: só a primeira mesa ainda não conferida pode ter tido a última gravada sem resposta.
            if (tables.Find(t => !audited.Contains(t)) is { } inDoubt && await IsEmptiedAsync(inDoubt).ConfigureAwait(false))
                await AuditAsync(inDoubt).ConfigureAwait(false);
            throw; // o erro da devolução derruba a partida
        }

        if (Report.Refunded > 0 || Report.Skipped > 0)
            log.LogWarning(
                "Crash recovery: {Refunded} escrows devolvidos ({ToWallets} fichas para carteiras, {ToHouse} para a banca), {Skipped} pulados",
                Report.Refunded, Report.ToWallets, Report.ToHouse, Report.Skipped);
        else
            log.LogInformation("Crash recovery: nenhum escrow pendente");
        if (audited.Count > 0)
            log.LogInformation("Crash recovery: ledger conferido em {Tables} mesa(s), {Unbalanced} com diferença (P-186)",
                audited.Count, unbalanced);

        async Task AuditAsync(string table)
        {
            if (audited.Add(table) && await AuditTableAsync(table).ConfigureAwait(false))
                unbalanced++;
        }
    }

    /// <summary>
    /// P-186: o ledger da mesa recuperada voltou a 0? Diferente disso, 4404 da mesa com o valor (<c>true</c>). Nunca lança.
    /// Não segue o cancelamento da partida: a mesa já não tem escrow, então nenhum outro boot a conferiria.
    /// </summary>
    private async Task<bool> AuditTableAsync(string table)
    {
        long net;
        try
        {
            using var timeout = new CancellationTokenSource(ledger.OperationTimeout);
            net = await ledger.GetTableNetAsync(table, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.LogCritical(ex, "Crash recovery: ledger da mesa {TableId} não conferido depois da devolução (P-186)", table);
            return false;
        }
        if (net == 0)
            return false;
        IntegrityLog.TableManualAdjust(log, table, net, "crash recovery: o ledger da mesa não voltou a 0 depois de devolver " +
            "todo o escrow; positivo: fichas debitadas que ninguém recebeu de volta (ex.: contribuição ao pote de quem saiu " +
            "no meio da mão anulada)");
        return true;
    }

    /// <summary>
    /// P-256: depois de uma devolução que falhou, a mesa ficou sem escrow (a última devolução gravou e a resposta se perdeu)?
    /// Com escrow restante, o próximo boot a termina e confere. Nunca lança: o erro que sobe é o da devolução.
    /// </summary>
    private async Task<bool> IsEmptiedAsync(string table)
    {
        try
        {
            using var timeout = new CancellationTokenSource(ledger.OperationTimeout);
            var escrow = await ledger.ListEscrowAsync(timeout.Token).ConfigureAwait(false);
            return !escrow.Exists(e => e.TableId == table);
        }
        catch (Exception ex)
        {
            log.LogCritical(ex, "Crash recovery: a devolução da mesa {TableId} falhou e não deu para saber se ela ficou sem escrow; " +
                "se ficou, o ledger dela não será conferido no próximo boot (P-256)", table);
            return false;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
