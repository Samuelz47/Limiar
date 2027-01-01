using System.Security.Cryptography;
using Limiar.Bots;
using Limiar.Engine.Rng;
using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Hubs;
using Limiar.Server.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Matchmaking;

public static class MatchmakingServiceCollectionExtensions
{
    /// <summary>
    /// Registra <see cref="Matchmaker"/>, <see cref="TableRegistry"/>, carteira e escrow em memória (M2) e as
    /// dependências das mesas. Precisa de <see cref="LimiarConfig"/> registrado. Tudo com <c>TryAdd</c>: quem
    /// registrar antes o próprio <see cref="ITableEventSink"/> (Projector, M2-T4), <see cref="IMatchmakingListener"/>
    /// (M2-T6), <see cref="IClock"/>, <see cref="IWalletService"/>/<see cref="IEscrowStore"/> (PostgreSQL, M4)
    /// substitui o padrão. Sem eles: eventos descartados, nenhum ouvinte, <see cref="SystemClock"/>.
    /// </summary>
    public static IServiceCollection AddLimiarMatchmaking(
        this IServiceCollection services,
        Action<MatchmakingOptions>? configure = null,
        Action<InMemoryWalletOptions>? configureWallet = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IClock>(sp => new SystemClock(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddSingleton<TableRegistry>();
        services.TryAddSingleton(_ => new SeatNames(RandomNumberGenerator.GetBytes(32))); // o Program registra o do segredo (M4-T35)
        services.TryAddSingleton<ITableEventSink>(NullTableEventSink.Instance);
        services.TryAddSingleton<IMatchmakingListener>(NullMatchmakingListener.Instance);

        services.TryAddSingleton<InMemoryEscrowStore>();
        services.TryAddSingleton<IEscrowStore>(sp => sp.GetRequiredService<InMemoryEscrowStore>());
        services.TryAddSingleton(sp =>
        {
            var options = new InMemoryWalletOptions { InitialBalance = sp.GetRequiredService<LimiarConfig>().Economy.SignupBonus };
            configureWallet?.Invoke(options);
            return new InMemoryWalletService(sp.GetRequiredService<InMemoryEscrowStore>(), options);
        });
        services.TryAddSingleton<IWalletService>(sp => sp.GetRequiredService<InMemoryWalletService>());

        services.TryAddSingleton(sp =>
        {
            var config = sp.GetRequiredService<LimiarConfig>();
            var hub = sp.GetService<IOptions<LimiarHubOptions>>()?.Value ?? new LimiarHubOptions(); // tetos da fila (P-03 b)
            return new TableActorServices(
                sp.GetRequiredService<IClock>(),
                new CryptoRandomSource(),
                new CryptoRandomSource(),
                new BotPolicy(config.Bots),
                RandomNumberGenerator.GetBytes(32), // segredo do BotSeed: novo a cada processo
                sp.GetRequiredService<ITableEventSink>(),
                sp.GetService<ILoggerFactory>()?.CreateLogger("Limiar.Tables"))
            {
                ClientInboxPerPlayer = hub.TableInboxPerPlayer,
                ClientInboxPerTable = hub.TableInboxPerTable,
            };
        });

        services.TryAddSingleton(sp =>
        {
            var config = sp.GetRequiredService<LimiarConfig>();
            var options = new MatchmakingOptions();
            configure?.Invoke(options);
            return new Matchmaker(new MatchmakerServices(
                config.Economy,
                config.Bots.ProfileWeights,
                sp.GetRequiredService<IWalletService>(),
                sp.GetRequiredService<IEscrowStore>(),
                sp.GetRequiredService<TableRegistry>(),
                sp.GetRequiredService<TableActorServices>(),
                sp.GetRequiredService<SeatNames>(),
                new CryptoRandomSource(),
                sp.GetRequiredService<IMatchmakingListener>(),
                options,
                InstanceLease: sp.GetService<InstanceLock>(), // só com banco (SEC-M4L2-06)
                PrivateTables: sp.GetService<PrivateTableOptions>(), // só com a chave ligada (03 §3.12.3)
                NicknamePolicy: sp.GetService<INicknamePolicy>()));
        });
        services.TryAddSingleton<IPrivateTables>(sp => sp.GetRequiredService<Matchmaker>());
        return services;
    }
}
