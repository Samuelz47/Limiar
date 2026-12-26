using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Persistence;

/// <summary>
/// Trava de restauração (03 §3.8.6, P-572, D-214): a api não abre num banco que voltou no tempo, senão as contas excluídas depois da
/// cópia voltariam a funcionar antes de a lista ser reaplicada. A cópia da hospedagem traz a VPS inteira de volta, então a comparação
/// é com o relógio: a última batida da api, gravada no banco, contra <c>now()</c>. As regras e o prazo estão em
/// <c>limiar_heartbeat()</c>; quem libera é o operador, com <c>infra/backup/release-restore-hold.sh</c>.
/// <list type="bullet">
/// <item>Na partida (<see cref="StartingAsync"/>, depois da trava de instância e antes do crash recovery e do Kestrel), marca velha
/// derruba a partida sem gravar nada.</item>
/// <item>No ar, bate a cada minuto. Se a batida é recusada (VPS suspensa e retomada, banco trocado por baixo), para a api.</item>
/// </list>
/// Só com <c>Persistence:EnforceProductionProfile</c> ligado: padrão em <c>Production</c> (P-97), e o compose liga também no staging.
/// </summary>
public sealed class RestoreHoldGuard(
    PersistenceOptions options, NpgsqlDataSource dataSource, ILogger<RestoreHoldGuard> log, IHostApplicationLifetime lifetime)
    : BackgroundService, IHostedLifecycleService
{
    /// <summary>Ritmo da batida. Só os testes encurtam.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (options.EnforceProductionProfile != true) return;
        if (await BeatAsync(cancellationToken).ConfigureAwait(false)) return;
        var message = await DescribeAsync(cancellationToken).ConfigureAwait(false);
        log.LogCritical("TRAVA DE RESTAURAÇÃO: {Message}", message);
        throw new InvalidOperationException(message);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.EnforceProductionProfile != true) return;
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    if (await BeatAsync(stoppingToken).ConfigureAwait(false)) continue;
                    log.LogCritical("TRAVA DE RESTAURAÇÃO: {Message} Parando a api",
                        await DescribeAsync(stoppingToken).ConfigureAwait(false));
                    lifetime.StopApplication();
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(ex, "Trava de restauração: batida não gravada; tentando de novo em {Interval}", Interval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task<bool> BeatAsync(CancellationToken ct)
    {
        try
        {
            await using var cmd = dataSource.CreateCommand("SELECT limiar_heartbeat()");
            return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedFunction)
        {
            throw new InvalidOperationException(
                "O banco não tem a trava de restauração (03 §5.3): rode o passo `migrate` do deploy antes de subir a api.", ex);
        }
    }

    private async Task<string> DescribeAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT COALESCE(to_char((SELECT beat_at FROM server_heartbeat) AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS \"UTC\"'), 'nenhuma')");
        var beat = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return $"a última batida da api neste banco é {beat}, e a de agora não é a continuação dela: o banco pode ter voltado no tempo " +
            "(cópia restaurada), com contas já excluídas. A api não abre. Siga \"A api não abre: trava de restauração\" no " +
            "infra/README.md e libere com infra/backup/release-restore-hold.sh (P-572).";
    }

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
