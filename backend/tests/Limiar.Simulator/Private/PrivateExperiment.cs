using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Limiar.Bots;

namespace Limiar.Simulator.Private;

/// <summary>Média com meio intervalo de 95% (aproximação normal).</summary>
public sealed record Estimate(double Value, double Margin);

public sealed record Quantiles(double P10, double P50, double P90);

/// <summary>Resumo de um cenário. Perda da banca positiva = fichas que saíram da banca.</summary>
public sealed record ScenarioSummary(
    PrivateScenario Scenario,
    int Matches,
    long Hands,
    Quantiles HandsPerMatch,
    Quantiles BriskMinutes,
    Quantiles CalmMinutes,
    double BriskSecondsPerHand,
    double CalmSecondsPerHand,
    Estimate LossPerMatch,
    double LossMedian,
    long MaxLoss,
    long MaxGain,
    long MaxBankPut,
    double ShareBankLoses,
    Estimate LossPer100Hands,
    Estimate LossPerHourBrisk,
    Estimate LossPerHourCalm,
    double RebuysPerMatch,
    int EndedBotBroke,
    int EndedFewPeople,
    int EndedFewSeats,
    int Capped)
{
    /// <summary>Só em cenário cooperando: perda a mais por partida contra as mesmas seeds sem cooperar (pareada).</summary>
    public Estimate? ExtraLossVsSolo { get; init; }
}

/// <summary>Muitas partidas de um cenário. O resultado depende só das seeds, não da ordem das threads.</summary>
public static class PrivateExperiment
{
    public static MatchResult[] Play(PrivateScenario scenario, BotParameters parameters, IReadOnlyList<ulong> seeds,
        int matchesPerSeed, bool projectionChecks = false, int maxHands = PrivateMatch.DefaultMaxHands)
    {
        var results = new MatchResult[seeds.Count * matchesPerSeed];
        Parallel.For(0, results.Length, i => results[i] =
            new PrivateMatch(scenario, parameters, seeds[i / matchesPerSeed], i % matchesPerSeed, projectionChecks, maxHands).Play());
        return results;
    }

    public static ScenarioSummary Summarize(PrivateScenario scenario, IReadOnlyList<MatchResult> m)
    {
        var losses = m.Select(x => (double)x.BankLoss).ToArray();
        var hands = m.Sum(x => (long)x.Hands);
        return new ScenarioSummary(
            scenario,
            m.Count,
            hands,
            Q(m.Select(x => (double)x.Hands)),
            Q(m.Select(x => x.BriskMs / 60_000.0)),
            Q(m.Select(x => x.CalmMs / 60_000.0)),
            m.Sum(x => x.BriskMs) / 1000.0 / hands,
            m.Sum(x => x.CalmMs) / 1000.0 / hands,
            Mean(losses),
            Q(losses).P50,
            Math.Max(0, m.Max(x => x.BankLoss)),
            Math.Max(0, -m.Min(x => x.BankLoss)),
            m.Max(x => x.BankPut),
            m.Count(x => x.BankLoss > 0) / (double)m.Count,
            Ratio(losses, m.Select(x => x.Hands / 100.0).ToArray()),
            Ratio(losses, m.Select(x => x.BriskMs / 3_600_000.0).ToArray()),
            Ratio(losses, m.Select(x => x.CalmMs / 3_600_000.0).ToArray()),
            m.Average(x => (double)x.HumanRebuys),
            m.Count(x => x.End == MatchEnd.BotBroke),
            m.Count(x => x.End == MatchEnd.FewPeople),
            m.Count(x => x.End == MatchEnd.FewSeats),
            m.Count(x => x.End == MatchEnd.Capped));
    }

    /// <summary>Percentil pelo posto mais próximo.</summary>
    public static Quantiles Q(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        double At(double p) => v[Math.Clamp((int)Math.Ceiling(p * v.Length) - 1, 0, v.Length - 1)];
        return new Quantiles(At(0.10), At(0.50), At(0.90));
    }

    public static Estimate Mean(double[] x) => Ratio(x, [.. Enumerable.Repeat(1.0, x.Length)]);

    /// <summary>Σx / Σy com o intervalo pelo método delta; cada partida é uma observação independente.</summary>
    public static Estimate Ratio(double[] x, double[] y)
    {
        var n = x.Length;
        var sumY = y.Sum();
        var r = x.Sum() / sumY;
        if (n < 2)
            return new Estimate(r, 0);
        var ss = 0.0;
        for (var i = 0; i < n; i++)
        {
            var d = x[i] - r * y[i];
            ss += d * d;
        }
        return new Estimate(r, 1.96 * Math.Sqrt(ss / (n - 1) / n) / (sumY / n));
    }
}

/// <summary><c>Limiar.Simulator private &lt;duration|cooperation&gt;</c> (PRV-28). O modo sem <c>private</c> não muda.</summary>
public static class PrivateCli
{
    public const string Usage = """
        Limiar.Simulator private — experimento da partida privada com fichas (03 §3.12, PRV-28)

          private duration      duração e resultado da banca: 2+2, 3+1 e 4 pessoas
          private cooperation   os cenários de 2 e 3 pessoas, separadas e cooperando de duas formas
          --matches N           partidas por seed e por cenário (padrão 100)
          --seeds A,B,...       seeds (padrão 7001 a 7010)
          --out arquivo         relatório JSON (padrão private-report.json)
          --bots arquivo        bots.json
          --max-hands N         teto de mãos por partida, "alguém sai" (padrão 5000)
          --projection-checks   liga também a INV-12 (projeções do servidor; mais lento)
        """;

    public static IEnumerable<PrivateScenario> Scenarios(bool cooperation)
    {
        int[] rebuys = cooperation ? [0, PrivateScenario.Unlimited] : [0, 1, PrivateScenario.Unlimited];
        int[] replacements = [0, 1, 2, 4];
        foreach (var people in new[] { 2, 3 })
            foreach (var rebuy in rebuys)
                foreach (var r in replacements)
                    foreach (var coop in cooperation ? Enum.GetValues<Cooperation>() : [Cooperation.None])
                        yield return new PrivateScenario(people, true, r, rebuy, coop);
        if (cooperation)
            yield break;

        foreach (var rebuy in rebuys)
        {
            yield return new PrivateScenario(4, false, 0, rebuy);
            foreach (var r in replacements)
                yield return new PrivateScenario(4, true, r, rebuy);
        }
    }

    public static int Run(IReadOnlyList<string> args)
    {
        try
        {
            return Execute(args);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }

    private static int Execute(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args.Contains("--help") || args[0] is not ("duration" or "cooperation"))
        {
            Console.WriteLine(Usage);
            return args.Contains("--help") ? 0 : 2;
        }

        var matches = 100;
        ulong[] seeds = [.. Enumerable.Range(7001, 10).Select(i => (ulong)i)];
        var outPath = "private-report.json";
        string? botsPath = null;
        var projection = false;
        var maxHands = PrivateMatch.DefaultMaxHands;
        for (var i = 1; i < args.Count; i++)
        {
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{args[i]} exige um valor.");
            switch (args[i])
            {
                case "--matches": matches = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--seeds": seeds = [.. Value().Split(',').Select(s => ulong.Parse(s, CultureInfo.InvariantCulture))]; break;
                case "--out": outPath = Value(); break;
                case "--bots": botsPath = Value(); break;
                case "--max-hands": maxHands = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--projection-checks": projection = true; break;
                default:
                    Console.Error.WriteLine($"Opção desconhecida: {args[i]}");
                    return 2;
            }
        }

        var parameters = BotParameters.Load(botsPath ?? Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));
        var clock = Stopwatch.StartNew();
        var summaries = new List<ScenarioSummary>();
        var solo = new Dictionary<PrivateScenario, MatchResult[]>();
        foreach (var scenario in Scenarios(args[0] == "cooperation"))
        {
            // Sem bots e com recompra sem fim, a regra nunca encerra: não há duração para medir.
            if (scenario is { People: 4, HumanRebuys: PrivateScenario.Unlimited })
                continue;
            var results = PrivateExperiment.Play(scenario, parameters, seeds, matches, projection, maxHands);
            var s = PrivateExperiment.Summarize(scenario, results);
            if (scenario.Cooperation == Cooperation.None)
                solo[scenario] = results;
            else
                s = s with
                {
                    ExtraLossVsSolo = PrivateExperiment.Mean(
                        [.. results.Zip(solo[scenario with { Cooperation = Cooperation.None }], (c, a) => (double)(c.BankLoss - a.BankLoss))]),
                };
            summaries.Add(s);
            Console.WriteLine(Line(s));
        }

        var full = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, JsonSerializer.Serialize(
            new { experiment = args[0], matchesPerSeed = matches, seeds, maxHands, projectionChecks = projection, scenarios = summaries },
            new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            }) + "\n");
        Console.WriteLine($"[private] ok: {summaries.Sum(s => s.Matches)} partidas, {summaries.Sum(s => s.Hands)} mãos, " +
                          $"0 violações, durationMs={clock.ElapsedMilliseconds} → {full}");
        return 0;
    }

    private static string Line(ScenarioSummary s)
    {
        var c = s.Scenario;
        var rebuys = c.HumanRebuys == PrivateScenario.Unlimited ? "inf" : c.HumanRebuys.ToString(CultureInfo.InvariantCulture);
        var line = string.Create(CultureInfo.InvariantCulture,
            $"p={c.People} bots={(c.FillWithBots ? 1 : 0)} troca={c.BotReplacements} recompra={rebuys} coop={(int)c.Cooperation}" +
            $" | maos {s.HandsPerMatch.P10:0}/{s.HandsPerMatch.P50:0}/{s.HandsPerMatch.P90:0}" +
            $" | min {s.BriskMinutes.P10:0.0}/{s.BriskMinutes.P50:0.0}/{s.BriskMinutes.P90:0.0}" +
            $" ({s.CalmMinutes.P10:0.0}/{s.CalmMinutes.P50:0.0}/{s.CalmMinutes.P90:0.0})" +
            $" s/mao {s.BriskSecondsPerHand:0.0} ({s.CalmSecondsPerHand:0.0})" +
            $" | banca {s.LossPerMatch.Value:0.0}±{s.LossPerMatch.Margin:0.0} mediana {s.LossMedian:0} max {s.MaxLoss} ganho-max {s.MaxGain} pos {s.MaxBankPut} perde {s.ShareBankLoses:P0}" +
            $" | /100m {s.LossPer100Hands.Value:0}±{s.LossPer100Hands.Margin:0} /h {s.LossPerHourBrisk.Value:0}±{s.LossPerHourBrisk.Margin:0}" +
            $" ({s.LossPerHourCalm.Value:0}±{s.LossPerHourCalm.Margin:0})" +
            $" | fim bot {s.EndedBotBroke} gente {s.EndedFewPeople} lugar {s.EndedFewSeats} teto {s.Capped} recompras {s.RebuysPerMatch:0.00}");
        return s.ExtraLossVsSolo is { } e
            ? line + string.Create(CultureInfo.InvariantCulture, $" | a-mais {e.Value:0.0}±{e.Margin:0.0}")
            : line;
    }
}
