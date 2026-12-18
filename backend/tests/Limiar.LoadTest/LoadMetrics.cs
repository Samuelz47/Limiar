using System.Collections.Concurrent;

namespace Limiar.LoadTest;

/// <summary>Amostras de latência em ms, por métrica (<c>ack</c>, <c>event</c>), com o instante em que chegaram.</summary>
public sealed class LatencyRecorder
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<(double AtSec, double Ms)>> _samples = new(StringComparer.Ordinal);
    private readonly Func<double> _nowSec;

    public LatencyRecorder(Func<double> nowSec) => _nowSec = nowSec;

    public void Record(string metric, double ms) =>
        _samples.GetOrAdd(metric, _ => new ConcurrentQueue<(double, double)>()).Enqueue((_nowSec(), ms));

    public IReadOnlyList<double> Values(string metric, double fromSec = double.NegativeInfinity, double toSec = double.PositiveInfinity) =>
        _samples.TryGetValue(metric, out var q) ? [.. q.Where(s => s.AtSec >= fromSec && s.AtSec < toSec).Select(s => s.Ms)] : [];

    public IEnumerable<string> Metrics => _samples.Keys.Order(StringComparer.Ordinal);
}

/// <summary>Uma leitura do RSS da api.</summary>
public readonly record struct RssSample(double AtSec, long Bytes);

/// <summary>Resumo de uma série de latências.</summary>
public sealed record LatencySummary(int Count, double P50, double P95, double P99, double Max)
{
    public static LatencySummary Of(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return new LatencySummary(0, 0, 0, 0, 0);
        var sorted = values.Order().ToArray();
        return new LatencySummary(sorted.Length, Percentile(sorted, 0.50), Percentile(sorted, 0.95), Percentile(sorted, 0.99), sorted[^1]);
    }

    /// <summary>Percentil pelo método do posto mais próximo (o valor observado na posição ⌈p·n⌉).</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        var rank = (int)Math.Ceiling(p * sorted.Count);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
    }
}

/// <summary>Estabilidade do RSS (04 B4: "sem crescimento > 5% nos últimos 15 min").</summary>
public sealed record RssVerdict(long MaxBytes, long WindowStartBytes, long WindowMaxBytes, double GrowthPercent, double WindowSeconds, bool WindowReduced)
{
    /// <summary>
    /// Janela = os últimos <paramref name="window"/> da execução; se a execução for mais curta que 2× a janela, a
    /// segunda metade (e <see cref="WindowReduced"/>). Crescimento = maior leitura da janela sobre a média das leituras
    /// do 1º minuto da janela (uma leitura isolada no começo daria um falso alarme por causa da coleta do GC).
    /// </summary>
    public static RssVerdict Of(IReadOnlyList<RssSample> samples, TimeSpan window)
    {
        if (samples.Count == 0) return new RssVerdict(0, 0, 0, 0, 0, true);
        var end = samples[^1].AtSec;
        var span = end - samples[0].AtSec;
        var reduced = span < 2 * window.TotalSeconds;
        var start = reduced ? samples[0].AtSec + span / 2 : end - window.TotalSeconds;
        var inWindow = samples.Where(s => s.AtSec >= start).ToList();
        var head = inWindow.Where(s => s.AtSec < start + 60).Select(s => (double)s.Bytes).DefaultIfEmpty(inWindow[0].Bytes).Average();
        var windowMax = inWindow.Max(s => s.Bytes);
        var growth = head <= 0 ? 0 : (windowMax - head) / head * 100;
        return new RssVerdict(samples.Max(s => s.Bytes), (long)head, windowMax, Math.Round(growth, 2), Math.Round(end - start, 1), reduced);
    }
}

/// <summary>Critérios de aceite de 04 B4 (limites do DoD da M4-T14).</summary>
public sealed record LoadCriteria(double P95LimitMs = 150, long RssLimitBytes = 800L * 1024 * 1024, double RssGrowthLimitPercent = 5)
{
    /// <param name="checkRssGrowth">
    /// Falso na janela de caos: o processo novo da api começa do zero depois do kill, e o "crescimento" da janela final
    /// é só o aquecimento dele. O teto de RSS continua valendo.
    /// </param>
    public IReadOnlyList<string> Check(LatencySummary events, RssVerdict? rss, long http5xx, bool expectLatency = true, bool checkRssGrowth = true)
    {
        var failures = new List<string>();
        if (expectLatency && events.Count == 0) failures.Add("nenhuma amostra de latência comando→evento");
        if (events.Count > 0 && events.P95 >= P95LimitMs)
            failures.Add($"p95 comando→evento {events.P95:F1} ms ≥ {P95LimitMs} ms");
        if (rss is { } r && r.MaxBytes > 0)
        {
            if (r.MaxBytes >= RssLimitBytes) failures.Add($"RSS máximo {r.MaxBytes / 1048576.0:F0} MB ≥ {RssLimitBytes / 1048576} MB");
            if (checkRssGrowth && r.GrowthPercent > RssGrowthLimitPercent)
                failures.Add($"RSS cresceu {r.GrowthPercent:F1}% na janela final ({r.WindowSeconds:F0} s) > {RssGrowthLimitPercent}%");
        }
        if (http5xx > 0) failures.Add($"{http5xx} resposta(s) 5xx");
        return failures;
    }
}
