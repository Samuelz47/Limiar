namespace Limiar.Server.Hubs;

/// <summary>Decisão do rate limit para um comando.</summary>
public enum RateLimitDecision
{
    Allowed,
    /// <summary>Recusado com <c>RATE_LIMITED</c>; a conexão continua.</summary>
    Limited,
    /// <summary>Recusado e é o excesso que fecha a conexão (03 §3.3).</summary>
    Disconnect,
}

/// <summary>
/// Rate limit de uma conexão (03 §3.3, HUB-03): no máximo <c>CommandsPerSecond</c> comandos aceitos em qualquer
/// janela deslizante de 1 s. Cada comando recusado conta como um <b>excesso</b>; o <c>ExcessesBeforeDisconnect</c>-ésimo
/// excesso dentro de <c>ExcessWindow</c> (60 s) fecha a conexão. Toda chamada de método do hub conta, inclusive
/// <c>Resync</c> e <c>SyncClock</c>. Thread-safe; o tempo vem do <see cref="TimeProvider"/> injetado.
/// </summary>
public sealed class ConnectionRateLimiter
{
    private const long WindowMs = 1000;

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly int _perSecond;
    private readonly int _maxExcesses;
    private readonly long _excessWindowMs;
    private readonly Queue<long> _accepted = new();
    private readonly Queue<long> _excesses = new();

    public ConnectionRateLimiter(TimeProvider time, LimiarHubOptions options)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.CommandsPerSecond, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ExcessesBeforeDisconnect, 1);
        _time = time;
        _perSecond = options.CommandsPerSecond;
        _maxExcesses = options.ExcessesBeforeDisconnect;
        _excessWindowMs = (long)options.ExcessWindow.TotalMilliseconds;
    }

    public RateLimitDecision TryAcquire()
    {
        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        lock (_gate)
        {
            while (_accepted.Count > 0 && now - _accepted.Peek() >= WindowMs) _accepted.Dequeue();
            if (_accepted.Count < _perSecond)
            {
                _accepted.Enqueue(now);
                return RateLimitDecision.Allowed;
            }

            return RegisterExcess(now);
        }
    }

    /// <summary>Recusa decidida fora daqui (limite do usuário, <see cref="HubLimits.Commands"/>): conta como excesso desta conexão.</summary>
    public RateLimitDecision Exceeded()
    {
        lock (_gate) return RegisterExcess(_time.GetUtcNow().ToUnixTimeMilliseconds());
    }

    private RateLimitDecision RegisterExcess(long now)
    {
        while (_excesses.Count > 0 && now - _excesses.Peek() >= _excessWindowMs) _excesses.Dequeue();
        _excesses.Enqueue(now);
        return _excesses.Count >= _maxExcesses ? RateLimitDecision.Disconnect : RateLimitDecision.Limited;
    }
}
