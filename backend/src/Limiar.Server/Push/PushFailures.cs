using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Push;

/// <summary>Lista fixa: nenhum texto do provedor vira contador nem log.</summary>
public enum PushFailure
{
    QueueFull, Malformed, Expired, RateLimited, ProviderError, Unauthorized, LoginRefused, Rejected, InvalidToken, Timeout, Network, Unexpected,
}

/// <summary>Falhas e descartes por provedor e código. Cada tentativa que falha conta uma vez.</summary>
internal sealed class PushFailures(TimeProvider time, ILogger? log)
{
    internal const long LogIntervalMs = 60_000;
    private static readonly int Codes = Enum.GetValues<PushFailure>().Length;
    private readonly ILogger _log = log ?? NullLogger.Instance;
    private readonly long[] _counts = new long[2 * Codes], _nextLogMs = new long[2 * Codes];

    private static int Index(PushPlatform platform, PushFailure code) => (int)platform * Codes + (int)code;

    internal long Count(PushPlatform platform, PushFailure code) => Interlocked.Read(ref _counts[Index(platform, code)]);

    internal void Add(PushPlatform platform, PushFailure code)
    {
        var i = Index(platform, code);
        var total = Interlocked.Increment(ref _counts[i]);
        if (code == PushFailure.InvalidToken) return; // rotina: o aplicativo saiu do aparelho

        // No máximo 1 linha por minuto, por provedor e código, para uma falha não esconder outra.
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();
        var next = Volatile.Read(ref _nextLogMs[i]);
        if (now >= next && Interlocked.CompareExchange(ref _nextLogMs[i], now + LogIntervalMs, next) == next)
            _log.LogWarning("Push {Platform}: falha {Code}, {Total} desde o início", platform, code, total);
    }
}
