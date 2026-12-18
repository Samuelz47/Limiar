using Limiar.LoadTest;

namespace Limiar.Server.Tests.Headless;

/// <summary>
/// M4-T14: as contas do <c>Limiar.LoadTest</c> que decidem o aceite de 04 B4 (percentil, estabilidade do RSS,
/// critérios). A carga em si não roda no CI (console separado; roteiro em docs/qa/load-report.md).
/// </summary>
public sealed class LoadMetricsTests
{
    [Fact]
    public void Percentile_is_nearest_rank()
    {
        var values = Enumerable.Range(1, 100).Select(i => (double)i).ToArray();
        Assert.Equal(50, LatencySummary.Percentile(values, 0.50));
        Assert.Equal(95, LatencySummary.Percentile(values, 0.95));
        Assert.Equal(100, LatencySummary.Percentile(values, 1.0));
        Assert.Equal(7, LatencySummary.Percentile([7.0], 0.95));

        var s = LatencySummary.Of([5, 1, 3, 2, 4]);
        Assert.Equal((5, 3.0, 5.0, 5.0, 5.0), (s.Count, s.P50, s.P95, s.P99, s.Max));
        Assert.Equal(0, LatencySummary.Of([]).Count);
    }

    [Fact]
    public void Recorder_filters_by_metric_and_time_window()
    {
        var now = 0.0;
        var r = new LatencyRecorder(() => now);
        r.Record("event", 10);
        now = 61;
        r.Record("event", 20);
        r.Record("ack", 1);
        Assert.Equal([10.0, 20.0], r.Values("event"));
        Assert.Equal([20.0], r.Values("event", 60, 120));
        Assert.Empty(r.Values("nada"));
        Assert.Equal(["ack", "event"], r.Metrics);
    }

    [Fact]
    public void Rss_growth_uses_the_last_window_against_its_first_minute()
    {
        const long Mb = 1024 * 1024;
        // 30 min a 5 s: estável em 300 MB nos primeiros 15 min (aquecimento até 400 não conta), depois 400 → 440 MB.
        var samples = new List<RssSample>();
        for (var t = 0; t <= 1800; t += 5)
        {
            var mb = t < 900 ? 300 + t / 9 : 400 + (t - 900) * 40 / 900;
            samples.Add(new RssSample(t, mb * Mb));
        }
        var v = RssVerdict.Of(samples, TimeSpan.FromMinutes(15));
        Assert.False(v.WindowReduced);
        Assert.Equal(900, v.WindowSeconds);
        Assert.Equal(440 * Mb, v.WindowMaxBytes);
        Assert.InRange(v.GrowthPercent, 9.5, 10.5); // ≈ 440 / 401 − 1
        Assert.NotEmpty(new LoadCriteria().Check(new LatencySummary(1, 1, 1, 1, 1), v, 0));

        // Execução curta (menor que 2 × janela): usa a 2ª metade e avisa.
        var shortRun = RssVerdict.Of([new RssSample(0, 100 * Mb), new RssSample(60, 100 * Mb), new RssSample(120, 102 * Mb)], TimeSpan.FromMinutes(15));
        Assert.True(shortRun.WindowReduced);
        Assert.Equal(60, shortRun.WindowSeconds);
    }

    [Fact]
    public void Criteria_match_04_B4()
    {
        var c = new LoadCriteria();
        var good = new LatencySummary(1000, 3, 149.9, 200, 400);
        var rss = new RssVerdict(799L * 1024 * 1024, 700L * 1024 * 1024, 735L * 1024 * 1024, 5.0, 900, false);
        Assert.Empty(c.Check(good, rss, http5xx: 0));

        Assert.Single(c.Check(good with { P95 = 150 }, rss, 0));
        Assert.Single(c.Check(good, rss with { MaxBytes = 800L * 1024 * 1024 }, 0));
        Assert.Single(c.Check(good, rss with { GrowthPercent = 5.01 }, 0));
        Assert.Empty(c.Check(good, rss with { GrowthPercent = 19.3 }, 0, checkRssGrowth: false)); // caos: api reiniciou
        Assert.Single(c.Check(good, rss with { MaxBytes = 801L * 1024 * 1024, GrowthPercent = 19.3 }, 0, checkRssGrowth: false));
        Assert.Single(c.Check(good, rss, http5xx: 1));
        Assert.Single(c.Check(new LatencySummary(0, 0, 0, 0, 0), rss, 0));
    }

    [Fact]
    public void VmRss_is_parsed_from_proc_status()
    {
        Assert.Equal(123456L * 1024, RssProbe.ParseVmRss("Name:\tdotnet\nVmPeak:\t 999 kB\nVmRSS:\t  123456 kB\nThreads:\t20\n"));
        Assert.Null(RssProbe.ParseVmRss("Name:\tdotnet\n"));
    }
}
