using Limiar.Server.Security.Jobs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Limiar.Server.Persistence;

/// <summary>Retenção do <c>hand_history</c> (03 §5), em <c>HandHistoryRetention:*</c>.</summary>
public sealed class HandHistoryRetentionOptions
{
    public const string Section = "HandHistoryRetention";

    /// <summary>A maior janela que os jobs de 04 A5 leem: a retenção nunca fica abaixo dela.</summary>
    public static readonly int MinRetentionDays = (int)new[]
    {
        AntiAbuseRules.PairWindow, AntiAbuseRules.AfkWindow, AntiAbuseRules.GuestFarmWindow,
    }.Max().TotalDays;

    /// <summary>Dias de <c>ended_at</c> que ficam no banco.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>Linhas por <c>DELETE</c> (cada lote é uma transação).</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>Pausa entre dois lotes, para a gravação das mãos passar na frente.</summary>
    public TimeSpan BatchPause { get; set; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Atraso da 1ª rodada depois do boot.</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Recusa a partida: um valor errado apagaria demais ou derrubaria o host pelo timer.</summary>
    public void Validate()
    {
        Require(RetentionDays >= MinRetentionDays && RetentionDays <= 3650, nameof(RetentionDays),
            $"deve ficar entre {MinRetentionDays} (maior janela dos jobs de 04 A5) e 3650 dias");
        Require(BatchSize is > 0 and <= 10_000, nameof(BatchSize), "deve ficar entre 1 e 10000");
        Require(BatchPause >= TimeSpan.Zero && BatchPause <= TimeSpan.FromMinutes(1), nameof(BatchPause), "deve ficar entre 0 e 1 minuto");
        Require(Interval > TimeSpan.Zero && Interval <= TimeSpan.FromDays(1), nameof(Interval), "deve ser positivo e de no máximo 1 dia");
        Require(InitialDelay >= TimeSpan.Zero && InitialDelay <= TimeSpan.FromDays(1), nameof(InitialDelay), "deve ficar entre 0 e 1 dia");

        static void Require(bool ok, string name, string rule)
        {
            if (!ok) throw new InvalidOperationException($"{Section}:{name} {rule}.");
        }
    }
}

/// <summary>
/// P-80: apaga de hora em hora, dentro da api, as mãos com <c>ended_at</c> há mais de 30 dias (a mão no limite fica). Apaga em
/// lotes pequenos pelo <c>ix_hand_history_time</c>. Falha é logada e a próxima rodada tenta de novo; nunca derruba a api. O
/// log leva só a contagem.
/// </summary>
public sealed partial class HandHistoryRetentionService(
    NpgsqlDataSource dataSource,
    HandHistoryRetentionOptions options,
    TimeProvider time,
    ILogger<HandHistoryRetentionService>? log = null) : BackgroundService
{
    // O corte usa o relógio da api, e o trigger do banco (P-432, D-154) recusa mão com menos de 168 horas pelo relógio dele.
    // Sem o segundo limite, com a api adiantada e RetentionDays no mínimo, o lote pegaria uma mão protegida e falharia
    // inteiro a cada rodada. now() é o mesmo na seleção e no trigger (um só comando).
    private const string DeleteBatch = """
        DELETE FROM hand_history WHERE hand_id = ANY(ARRAY(
            SELECT hand_id FROM hand_history WHERE ended_at < LEAST($1, now() - interval '168 hours')
            ORDER BY ended_at LIMIT $2))
        """;

    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(options.InitialDelay, time, stoppingToken);
            using var timer = new PeriodicTimer(options.Interval, time);
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception ex) { RunFailed(_log, ex); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>Uma rodada: lotes até não sobrar mão vencida. Devolve quantas linhas foram apagadas.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var cutoff = time.GetUtcNow().ToUniversalTime().AddDays(-options.RetentionDays);
        var total = 0;
        while (true)
        {
            int deleted;
            await using (var cmd = dataSource.CreateCommand(DeleteBatch))
            {
                cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = cutoff });
                cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = options.BatchSize });
                deleted = await cmd.ExecuteNonQueryAsync(ct);
            }
            total += deleted;
            if (deleted < options.BatchSize) break;
            await Task.Delay(options.BatchPause, time, ct);
        }
        if (total > 0) Purged(_log, total);
        return total;
    }

    [LoggerMessage(EventId = 4601, EventName = "HandHistoryPurged", Level = LogLevel.Information,
        Message = "Retenção do hand_history: {Deleted} mãos apagadas")]
    private static partial void Purged(ILogger logger, int deleted);

    [LoggerMessage(EventId = 4602, EventName = "HandHistoryPurgeFailed", Level = LogLevel.Error,
        Message = "Retenção do hand_history: rodada falhou; a próxima tenta de novo")]
    private static partial void RunFailed(ILogger logger, Exception ex);
}
