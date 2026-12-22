namespace Limiar.Server.Hubs;

/// <summary>Resultado de <see cref="KeyedRateLimiter.TryAcquire"/>.</summary>
/// <param name="Allowed">O pedido cabe no limite (e foi contado).</param>
/// <param name="RetryAfter">Quando recusado: em quanto tempo o próximo pedido cabe.</param>
/// <param name="ShouldLog">Recusa que merece linha de log: a 1ª da chave em <see cref="KeyedRateLimiter.LogInterval"/> (o volume é do cliente).</param>
public readonly record struct RateVerdict(bool Allowed, TimeSpan RetryAfter = default, bool ShouldLog = false);

/// <summary>
/// Token bucket por chave (usuário ou IP), compartilhado entre conexões e que sobrevive à reconexão (P-03 a, SEC-T12-03):
/// <c>burst</c> pedidos de uma vez e, depois, 1 a cada <c>per / tokens</c>. Pedido recusado não gasta nada. Guarda por chave só
/// o instante em que o balde volta a ficar cheio (GCRA), então uma chave cheia não tem informação e pode ser esquecida.
/// <para>
/// <b>Memória</b>: as chaves cheias saem numa varredura a cada <see cref="SweepInterval"/>, e há no máximo <c>maxKeys</c>. Com
/// o teto atingido por chaves ainda em uso, chave <b>nova</b> é recusada: expulsar uma viva zeraria o limite de alguém.
/// </para>
/// Thread-safe; o tempo vem do <see cref="TimeProvider"/> injetado.
/// </summary>
public sealed class KeyedRateLimiter
{
    public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(60);

    /// <summary>Com o teto atingido, a varredura fora de hora roda no máximo uma vez por este intervalo.</summary>
    private static readonly TimeSpan FullSweepInterval = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly long _interval; // ticks por pedido
    private readonly long _tolerance; // (burst − 1) × _interval
    private readonly int _maxKeys;
    private long _lastSweep;

    public KeyedRateLimiter(TimeProvider time, int burst, int tokens, TimeSpan per, int maxKeys)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThan(burst, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(tokens, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(per, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxKeys, 1);
        _time = time;
        _interval = Math.Max(1, per.Ticks / tokens);
        _tolerance = checked((burst - 1) * _interval);
        _maxKeys = maxKeys;
        _lastSweep = Now;
    }

    /// <summary>Chaves guardadas (testes e diagnóstico).</summary>
    public int Count
    {
        get { lock (_gate) return _buckets.Count; }
    }

    private long Now => _time.GetUtcNow().UtcTicks;

    public RateVerdict TryAcquire(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_gate)
        {
            var now = Now;
            if (now - _lastSweep >= SweepInterval.Ticks) Sweep(now);
            if (!_buckets.TryGetValue(key, out var bucket))
            {
                if (_buckets.Count >= _maxKeys && now - _lastSweep >= FullSweepInterval.Ticks) Sweep(now);
                if (_buckets.Count >= _maxKeys) return new RateVerdict(false, FullSweepInterval);
                _buckets[key] = bucket = new Bucket();
            }

            // O mínimo protege de um relógio que voltou: nunca mais devedor que um balde vazio.
            var fullAt = Math.Clamp(bucket.FullAt, now, now + _tolerance + _interval);
            var wait = fullAt - now - _tolerance;
            if (wait <= 0)
            {
                bucket.FullAt = fullAt + _interval;
                return new RateVerdict(true);
            }
            bucket.FullAt = fullAt;
            var log = now >= bucket.NextLogAt;
            if (log) bucket.NextLogAt = now + LogInterval.Ticks;
            return new RateVerdict(false, TimeSpan.FromTicks(wait), log);
        }
    }

    private void Sweep(long now)
    {
        _lastSweep = now;
        foreach (var (key, bucket) in _buckets)
            if (bucket.FullAt <= now) _buckets.Remove(key); // remover durante a enumeração é permitido no Dictionary
    }

    private sealed class Bucket
    {
        public long FullAt;
        public long NextLogAt;
    }
}
