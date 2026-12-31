using Limiar.Persistence;

namespace Limiar.Server.Auth;

/// <summary>
/// Ritmo da limpeza diária, em <c>AccountRetention:*</c>. Os <b>prazos</b> não ficam aqui: estão na função
/// <c>limiar_purge_personal_data</c>, do <c>limiar_owner</c>, para uma api comprometida não os encurtar (03 §3.8.8, D-197).
/// </summary>
public sealed class AccountRetentionOptions
{
    public const string Section = "AccountRetention";

    /// <summary>Linhas de cada tipo por lote (cada lote é uma transação).</summary>
    public int BatchSize { get; set; } = 500;

    public TimeSpan BatchPause { get; set; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Atraso da 1ª rodada depois do boot: um deploy por dia não deixa a limpeza sem rodar.</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(15);

    public void Validate()
    {
        if (BatchSize is < 1 or > 10_000 || BatchPause < TimeSpan.Zero || BatchPause > TimeSpan.FromMinutes(1)
            || Interval < TimeSpan.FromMinutes(1) || Interval > TimeSpan.FromDays(1) || InitialDelay < TimeSpan.Zero || InitialDelay > TimeSpan.FromHours(6))
            throw new InvalidOperationException(
                $"{Section}: BatchSize de 1 a 10000, BatchPause até 1 min, Interval de 1 min a 1 dia e InitialDelay até 6 h.");
    }
}

/// <summary>Limpeza diária dos dados pessoais com prazo (03 §3.8.8), em lotes. Falha é logada e a próxima rodada tenta de novo.</summary>
public sealed partial class AccountRetentionService(
    PgAccountStore store, AccountRetentionOptions options, TimeProvider time, ILogger<AccountRetentionService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(options.InitialDelay, time, stoppingToken);
            using var timer = new PeriodicTimer(options.Interval, time);
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { RunFailed(log, ex); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public async Task<PurgeResult> RunOnceAsync(CancellationToken ct = default)
    {
        var total = new PurgeResult(0, 0, 0, 0, 0);
        while (true)
        {
            var batch = await store.PurgeAsync(options.BatchSize, ct);
            total += batch;
            if (!batch.MoreSocial && batch.Largest < options.BatchSize) break;
            await Task.Delay(options.BatchPause, time, ct);
        }
        if (total.Total > 0) Purged(log, total.SignupHashes, total.RefreshKeys, total.AdSessions, total.Flags, total.Marks, total.Purchases);
        return total;
    }

    [LoggerMessage(EventId = 4741, EventName = "PersonalDataPurged", Level = LogLevel.Information,
        Message = "Limpeza diária: {SignupHashes} contas sem os hashes de IP, {RefreshKeys} chaves vencidas, {AdSessions} sessões de anúncio, {Flags} flags e {Marks} marcas de bônus apagadas; {Purchases} linhas de compra")]
    private static partial void Purged(ILogger logger, int signupHashes, int refreshKeys, int adSessions, int flags, int marks, int purchases);

    [LoggerMessage(EventId = 4742, EventName = "PersonalDataPurgeFailed", Level = LogLevel.Error,
        Message = "Limpeza diária: rodada falhou; a próxima tenta de novo")]
    private static partial void RunFailed(ILogger logger, Exception ex);
}
