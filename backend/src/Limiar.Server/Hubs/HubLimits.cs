using Microsoft.Extensions.Options;

namespace Limiar.Server.Hubs;

/// <summary>
/// Limites por usuário e por IP do hub (P-03 a, P-08; números em <see cref="LimiarHubOptions"/>). Singleton: valem somados
/// entre as conexões do usuário e não zeram na reconexão, ao contrário do <see cref="ConnectionRateLimiter"/>.
/// </summary>
public sealed class HubLimits
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private readonly KeyedRateLimiter _rebuysPerSecond;
    private readonly KeyedRateLimiter _rebuysPerMinute;

    public HubLimits(TimeProvider time, IOptions<LimiarHubOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var o = options.Value;
        Commands = new(time, o.UserCommandBurst, o.UserCommandsPerSecond, Second, o.LimiterMaxKeys);
        ConnectsPerUser = new(time, o.ConnectsPerMinutePerUser, o.ConnectsPerMinutePerUser, Minute, o.LimiterMaxKeys);
        ConnectsPerIp = new(time, o.ConnectsPerMinutePerIp, o.ConnectsPerMinutePerIp, Minute, o.LimiterMaxKeys);
        _rebuysPerSecond = new(time, o.RebuysPerSecond, o.RebuysPerSecond, Second, o.LimiterMaxKeys);
        _rebuysPerMinute = new(time, o.RebuysPerMinute, o.RebuysPerMinute, Minute, o.LimiterMaxKeys);
    }

    /// <summary>Comandos do usuário, somadas as conexões.</summary>
    public KeyedRateLimiter Commands { get; }

    /// <summary>Conexões abertas pelo usuário.</summary>
    public KeyedRateLimiter ConnectsPerUser { get; }

    /// <summary>Conexões abertas de um IP (IPv6: /64).</summary>
    public KeyedRateLimiter ConnectsPerIp { get; }

    /// <summary><c>Rebuy</c> do usuário (SEC-T8-04): os dois limites, o curto primeiro.</summary>
    public bool TryRebuy(string userId) =>
        _rebuysPerSecond.TryAcquire(userId).Allowed && _rebuysPerMinute.TryAcquire(userId).Allowed;
}
