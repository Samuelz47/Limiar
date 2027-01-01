using Limiar.Bots;
using Limiar.Persistence;
using Limiar.Server.Api;
using Limiar.Server.Config;
using Limiar.Server.Purchases;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Limiar.Server.Security.Jobs;

/// <summary>Resultado de uma rodada (para log e testes).</summary>
public sealed record SecurityJobsRun(int Hands, int Candidates, int Inserted, int BadSummaries);

/// <summary>
/// Jobs anti-colusão e anti-farming de 04 A5 (M4-T13): de hora em hora, dentro da própria api (regra de ouro 11: sem
/// broker nem processo novo; a api é instância única pela <c>InstanceLock</c>, então não há duas rodadas ao mesmo tempo).
/// Cada rodada lê 7 dias de <c>hand_history</c> reduzidos a <see cref="HandFacts"/>, aplica as regras e grava em
/// <c>security_flags</c>. <b>Nenhum ban automático</b>: só a fila de revisão manual. Falha numa rodada é logada e a próxima
/// tenta de novo; nunca derruba a api.
/// </summary>
public sealed partial class SecurityJobsService(
    PgSecurityJobStore store,
    SsvSignalCollector ssv,
    SecurityJobsOptions options,
    StrengthWeights weights,
    TimeProvider time,
    ILogger<SecurityJobsService>? log = null,
    TransferSuspect? transfers = null,
    PrivateSignalOptions? privateSignals = null) : BackgroundService
{
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;
    private DateTimeOffset _ssvWindowStart = time.GetUtcNow();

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

    /// <summary>Uma rodada completa: todas as regras de A5 até <c>agora</c>.</summary>
    public async Task<SecurityJobsRun> RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var bad = 0;
        var hands = await store.ReadHandFactsAsync(now - AntiAbuseRules.AfkWindow, now, weights, (id, ex) =>
        {
            bad++;
            BadSummary(_log, id, ex.GetType().Name);
        }, ct);
        var groups = await store.ReadAccountGroupsAsync(now - AntiAbuseRules.GuestFarmWindow, now, options.GuestFarmMaxAccounts, ct);

        var candidates = new List<FlagCandidate>();
        candidates.AddRange(AntiAbuseRules.ChipDumping(hands, now, options));
        candidates.AddRange(AntiAbuseRules.SoftPlay(hands, now, options));
        candidates.AddRange(AntiAbuseRules.AfkFarming(hands, now, options));
        candidates.AddRange(AntiAbuseRules.GuestFarm(groups, options));

        if (transfers is not null) candidates.AddRange(await transfers.FindAsync(now, null, ct)); // repasse de ficha comprada (M4-T39)

        if (privateSignals is not null)
        {
            var privateHands = await store.ReadPrivateHandsAsync(now - PrivateMatchRules.Week, now, (id, ex) =>
            {
                bad++;
                BadSummary(_log, id, ex.GetType().Name);
            }, ct);
            candidates.AddRange(PrivateMatchRules.Find(privateHands, now, privateSignals));
        }

        var window = ssv.Drain();
        var ssvFlags = SsvSignalCollector.ToFlags(window, _ssvWindowStart, now).ToList();
        candidates.AddRange(ssvFlags);

        int inserted;
        try { inserted = await store.InsertNewAsync(candidates, now, ct); }
        catch
        {
            ssv.Restore(window); // a contagem do SSV não se perde se o banco falhar; vai na próxima rodada
            throw;
        }
        _ssvWindowStart = now;

        if (privateSignals is not null)
        {
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var bankNet = await store.ReadPrivateBankNetAsync(today, ct);
            if (-bankNet >= privateSignals.BankDailyLossAlert)
            {
                var bankFlag = new FlagCandidate(PrivateMatchRules.BankLoss, null, $"bank:{today:yyyy-MM-dd}", TimeSpan.FromHours(24),
                    new Dictionary<string, object?>
                    {
                        ["rule"] = "03 §3.12.8 resultado da banca privada",
                        ["dayUtc"] = today.ToString("yyyy-MM-dd"),
                        ["bankNet"] = bankNet,
                        ["bankLoss"] = -bankNet,
                        ["limit"] = privateSignals.BankDailyLossAlert,
                    });
                var bankInserted = await store.InsertNewAsync([bankFlag], now, ct);
                inserted += bankInserted;
                if (bankInserted > 0) PrivateBankDailyLoss(_log, today.ToString("yyyy-MM-dd"), bankNet, -bankNet, privateSignals.BankDailyLossAlert);
            }
        }

        RunCompleted(_log, hands.Count, candidates.Count, inserted);
        return new SecurityJobsRun(hands.Count, candidates.Count, inserted, bad);
    }

    [LoggerMessage(EventId = 4301, EventName = "SecurityJobsRun", Level = LogLevel.Information,
        Message = "Jobs de 04 A5: {Hands} mãos lidas, {Candidates} candidatos, {Inserted} flags novas")]
    private static partial void RunCompleted(ILogger logger, int hands, int candidates, int inserted);

    [LoggerMessage(EventId = 4302, EventName = "SecurityJobsFailed", Level = LogLevel.Error,
        Message = "Jobs de 04 A5: rodada falhou; a próxima tenta de novo")]
    private static partial void RunFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4303, EventName = "SecurityJobsBadSummary", Level = LogLevel.Warning,
        Message = "Jobs de 04 A5: resumo ilegível da mão {HandId} ({Error}); mão pulada")]
    private static partial void BadSummary(ILogger logger, Guid handId, string error);

    [LoggerMessage(EventId = 4815, EventName = "PrivateBankDailyLoss", Level = LogLevel.Critical,
        Message = "ALERTA BANCA PRIVADA: resultado em {DayUtc} chegou a {BankNet} fichas (perda de {BankLoss}, limite {Limit})")]
    private static partial void PrivateBankDailyLoss(ILogger logger, string dayUtc, long bankNet, long bankLoss, long limit);
}

public static class SecurityJobsServiceCollectionExtensions
{
    /// <summary>
    /// O coletor do SSV sempre existe (o endpoint conta nele com ou sem banco). O job só entra com
    /// <c>ConnectionStrings:Limiar</c> e <c>SecurityJobs:Enabled</c> (padrão: ligado).
    /// </summary>
    public static IServiceCollection AddSecurityJobs(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<SsvSignalCollector>();

        var cs = configuration.GetConnectionString(PersistenceConnection.Name);
        var options = configuration.GetSection(SecurityJobsOptions.Section).Get<SecurityJobsOptions>() ?? new SecurityJobsOptions();
        if (string.IsNullOrWhiteSpace(cs) || !options.Enabled) return services;
        if (options.Interval <= TimeSpan.Zero) throw new InvalidOperationException("SecurityJobs:Interval deve ser positivo.");

        services.AddSingleton(options);
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.TryAddSingleton(sp => new PgSecurityJobStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton(sp => new SecurityJobsService(
            sp.GetRequiredService<PgSecurityJobStore>(),
            sp.GetRequiredService<SsvSignalCollector>(),
            options,
            sp.GetRequiredService<LimiarConfig>().Bots.Strength,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ILogger<SecurityJobsService>>(),
            sp.GetService<TransferSuspect>(),
            sp.GetService<PrivateSignalOptions>()));
        services.AddHostedService(sp => sp.GetRequiredService<SecurityJobsService>());
        return services;
    }
}
