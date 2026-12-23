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
/// <b>Escrita ainda em andamento</b> (P-437, SEC-R192-01): antes de listar o escrow, espera terminar o que o processo morto
/// deixou executando no banco, até <see cref="LedgerService.OperationTimeout"/>. Vencido o prazo, registra e segue sem esperar.
/// </para>
/// <para>
/// <b>Conferência do ledger de cada mesa recuperada</b> (P-186, M4-T29; P-256, D-119; como o encerramento da mesa suspensa,
/// P-182): logo depois da última devolução de cada mesa, antes de começar a seguinte, o ledger dela (Σ débitos − estornos −
/// cash-outs com <c>ref_id</c> = mesa) tem de ser igual ao escrow que ainda resta nela, normalmente 0 (P-418: o que resta em
/// escrow não se perdeu e volta depois, então nunca entra no alerta). Diferente disso, a recuperação não acerta a diferença (ex.: a
/// contribuição ao pote de quem saiu no meio da mão anulada, LED-05/P-79; positivo = fichas debitadas que ninguém recebeu de
/// volta) e sai o 4404 da mesa (<see cref="IntegrityLog"/>, 04 A7.3) com o valor, para o ajuste manual. Assim uma recuperação
/// que cai no meio já alertou as mesas que esvaziou; a que ficou pela metade é conferida no boot que a terminar. Se a
/// devolução que falhou tinha gravado (só a resposta se perdeu) e era a última da mesa, a mesa é conferida antes de o erro
/// subir. Nada muda no banco; leitura sem resposta (até <see cref="LedgerService.OperationTimeout"/>) não derruba a
/// partida nem se repete: sai o 4404 da mesa "ledger não conferido", sem valor (P-217, SEC-R155-01).
/// </para>
/// <para>
/// <b>Janela que resta:</b> nada no banco registra que a conferência foi feita, então a mesa fica sem alerta se o processo
/// morre entre o commit da última devolução dela e o log, ou se o commit sem resposta só termina no banco depois da
/// verificação acima (03 §5 regra 4).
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

        // P-437: antes de qualquer listagem, inclusive a de baixo, que decide a mesa a conferir se uma devolução falhar.
        if (!await ledger.WaitForEscrowWritersAsync(cancellationToken).ConfigureAwait(false))
            log.LogWarning("Crash recovery: uma escrita do processo anterior em table_escrow não terminou em {Seconds} s; a recuperação " +
                "segue sem esperar por ela. Se for um fim de mão, um assento pode sair pelo stack de antes da mão e outro pelo de " +
                "depois; nesse caso sai o 4404 da mesa com a diferença (P-437)", ledger.OperationTimeout.TotalSeconds);

        var tables = (await ledger.ListEscrowAsync(cancellationToken).ConfigureAwait(false))
            .Select(e => e.TableId).Distinct(StringComparer.Ordinal).ToList();
        var audited = new HashSet<string>(StringComparer.Ordinal);
        var (unbalanced, unanswered) = (0, 0);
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
            log.LogInformation("Crash recovery: ledger conferido em {Tables} mesa(s), {Unbalanced} com diferença, " +
                "{Unanswered} sem resposta (P-186, P-217)", audited.Count - unanswered, unbalanced, unanswered);

        async Task AuditAsync(string table)
        {
            if (!audited.Add(table))
                return;
            switch (await AuditTableAsync(table).ConfigureAwait(false))
            {
                case null: unanswered++; break;
                case not 0: unbalanced++; break;
            }
        }
    }

    /// <summary>
    /// P-186, P-418: o ledger da mesa recuperada é igual ao escrow que resta nela (os dois lidos na mesma consulta)? Diferente
    /// disso, 4404 da mesa com <c>ledger − escrow</c>. Sem resposta (<c>null</c>): 4404 "ledger não conferido", sem valor
    /// (P-217). Devolve a diferença. Nunca lança.
    /// Não segue o cancelamento da partida: a mesa já não tem escrow, então nenhum outro boot a conferiria.
    /// </summary>
    private async Task<long?> AuditTableAsync(string table)
    {
        LedgerTableAudit audit;
        try
        {
            using var timeout = new CancellationTokenSource(ledger.OperationTimeout);
            audit = await ledger.AuditTableAsync(table, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            IntegrityLog.TableNotAudited(log, table, "crash recovery: o escrow da mesa foi devolvido e a leitura do ledger dela " +
                "ficou sem resposta; o próximo boot não a confere", ex);
            return null;
        }
        if (audit.EscrowTotal != 0)
            log.LogWarning("Crash recovery: a mesa {TableId} ainda tem {Escrow} fichas em escrow; não faltam e não se ajustam: voltam " +
                "no próximo pedido do jogador ou, as de bot, no próximo boot (P-418)", table, audit.EscrowTotal);
        var missing = audit.LedgerNet - audit.EscrowTotal;
        if (missing != 0)
            IntegrityLog.TableManualAdjust(log, table, missing, "crash recovery: o ledger da mesa não bate com o escrow que resta " +
                "nela depois das devoluções; positivo: fichas debitadas que ninguém recebeu de volta (ex.: contribuição ao pote " +
                "de quem saiu no meio da mão anulada)");
        return missing;
    }

    /// <summary>
    /// P-256: depois de uma devolução que falhou, a mesa ficou sem escrow (a última devolução gravou e a resposta se perdeu)?
    /// Com escrow restante, o próximo boot a termina e confere. Sem resposta, a mesa pode ter ficado sem conferência: 4404
    /// "ledger não conferido", sem valor (P-217). Nunca lança: o erro que sobe é o da devolução.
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
            IntegrityLog.TableNotAudited(log, table, "crash recovery: a devolução da mesa falhou e não deu para saber se ela " +
                "ficou sem escrow; se ficou, o próximo boot não a confere; se não ficou, o próximo boot a termina e confere", ex);
            return false;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
