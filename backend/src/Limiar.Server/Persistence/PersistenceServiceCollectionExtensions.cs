using Limiar.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Persistence;

/// <summary>Opções do PostgreSQL (<c>Persistence:*</c>).</summary>
public sealed class PersistenceOptions
{
    public const string Section = "Persistence";
    public const string ConnectionStringName = "Limiar";

    /// <summary>Aplica as migrações do EF no boot, antes do crash recovery. Padrão: desligado (a infra aplica).</summary>
    public bool MigrateOnStartup { get; set; }

    /// <summary>
    /// Crash recovery no boot (03 §5 regra 4). Padrão: ligado, e assim tem de ficar em staging/produção (04 A6). Só os
    /// testes que sobem o <c>Program</c> com um banco fictício (sem PostgreSQL) desligam.
    /// </summary>
    public bool RecoverEscrowOnStartup { get; set; } = true;

    /// <summary>
    /// Perfil de produção do banco (M4-T15, P-86, SEC-M4L-05/07): a api recusa subir com <see cref="MigrateOnStartup"/> ligado,
    /// com o crash recovery desligado, ou conectada como superusuário/dona das tabelas (<see cref="PersistenceProfileGuard"/>).
    /// Liga também a trava de restauração (<see cref="RestoreHoldGuard"/>). Sem valor (ou vazio), vale <c>false</c> em
    /// <c>Development</c> e <c>Staging</c> e <c>true</c> em qualquer outro ambiente, inclusive um nome errado (P-97, P-694,
    /// <see cref="Resolve"/>); o compose de <c>infra/</c> liga em staging e produção. Desligar fora daqueles dois exige <c>false</c>
    /// explícito e deixa aviso no log a cada partida.
    /// </summary>
    public bool? EnforceProductionProfile { get; set; }

    /// <summary>Preenche o padrão que depende do ambiente.</summary>
    internal PersistenceOptions Resolve(IHostEnvironment environment)
    {
        EnforceProductionProfile ??= environment.IsProductionLike();
        return this;
    }
}

internal static class EnvironmentNames
{
    /// <summary>Tudo que não é <c>Development</c> nem <c>Staging</c>: um nome errado (<c>Prod</c>) falha para o lado seguro (P-694).</summary>
    public static bool IsProductionLike(this IHostEnvironment environment) => !(environment.IsDevelopment() || environment.IsStaging());

    /// <summary><c>Development</c>, <c>Staging</c> ou <c>Production</c>. Outro nome sobe com um aviso no log.</summary>
    public static bool IsKnown(this IHostEnvironment environment) => environment.IsProduction() || !environment.IsProductionLike();
}

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// M4-T2: carteira, escrow e ledger no PostgreSQL quando há <c>ConnectionStrings:Limiar</c>; sem ela, nada muda e
    /// valem os padrões em memória do <c>AddLimiarMatchmaking</c> (dev/testes). Chamar <b>depois</b> de registrar o
    /// <see cref="ITableEventSink"/> e o <see cref="IWalletBalanceReader"/> (que são decorado e trocado aqui) e
    /// <b>antes</b> do <c>AddLimiarMatchmaking</c> (que usa <c>TryAdd</c>). Registra também o crash recovery no boot e o
    /// <see cref="PersistenceWorker"/> do <c>hand_history</c> e a retenção dele (<see cref="HandHistoryRetentionService"/>).
    /// </summary>
    public static IServiceCollection AddLimiarPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var cs = configuration.GetConnectionString(PersistenceOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(cs)) return services;

        var options = configuration.GetSection(PersistenceOptions.Section).Get<PersistenceOptions>() ?? new PersistenceOptions();
        services.AddSingleton(sp => options.Resolve(sp.GetRequiredService<IHostEnvironment>()));
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs)); // o mesmo do auth guest (M4-T3)
        // Antes do crash recovery (que pode migrar): o guard confere o perfil de produção e a conta conectada (M4-T15).
        services.AddHostedService<PersistenceProfileGuard>();
        // P-572: banco que voltou no tempo não abre. Depois da trava de instância (que entra na frente) e antes do crash recovery.
        services.AddHostedService<RestoreHoldGuard>();
        services.AddSingleton(sp => new LedgerService(sp.GetRequiredService<NpgsqlDataSource>(), privateGate: sp.GetService<IPrivateEntryGate>()));
        services.AddSingleton<PgWalletService>();
        services.AddSingleton<IWalletService>(sp => sp.GetRequiredService<PgWalletService>());
        services.AddSingleton<IEscrowStore, PgEscrowStore>();
        services.Replace(ServiceDescriptor.Singleton<IWalletBalanceReader, PgWalletBalanceReader>());

        services.AddSingleton<EscrowRecoveryService>();
        services.AddHostedService(sp => sp.GetRequiredService<EscrowRecoveryService>());
        services.AddSingleton<PersistenceWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<PersistenceWorker>());
        services.AddHandHistoryRetention(configuration); // P-80: retenção de 30 dias (03 §5)

        // hand_history: o sink externo (Projector) passa a ser decorado pelo HandHistorySink.
        var sink = services.LastOrDefault(d => d.ServiceType == typeof(ITableEventSink))
                   ?? throw new InvalidOperationException("AddLimiarPostgres: registre o ITableEventSink antes.");
        services.Remove(sink);
        services.AddSingleton<ITableEventSink>(sp => new HandHistorySink(
            Resolve<ITableEventSink>(sp, sink),
            sp.GetRequiredService<PersistenceWorker>(),
            sp.GetRequiredService<TableRegistry>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<HandHistorySink>()));
        services.TryAddSingleton<TableRegistry>();
        return services;
    }

    private static void AddHandHistoryRetention(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(HandHistoryRetentionOptions.Section).Get<HandHistoryRetentionOptions>()
                      ?? new HandHistoryRetentionOptions();
        options.Validate();
        services.AddSingleton(options);
        services.AddSingleton(sp => new HandHistoryRetentionService(
            sp.GetRequiredService<NpgsqlDataSource>(),
            options,
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<ILogger<HandHistoryRetentionService>>()));
        services.AddHostedService(sp => sp.GetRequiredService<HandHistoryRetentionService>());
    }

    private static T Resolve<T>(IServiceProvider sp, ServiceDescriptor d) where T : class =>
        (T)(d.ImplementationInstance
            ?? d.ImplementationFactory?.Invoke(sp)
            ?? ActivatorUtilities.CreateInstance(sp, d.ImplementationType!));
}
