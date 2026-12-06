using System.Globalization;
using System.Security.Cryptography;
using Limiar.Bots;
using Limiar.Engine.Table;

namespace Limiar.Simulator;

/// <summary>
/// Opções de linha de comando (04 B3.1). Exemplo:
/// <code>
/// dotnet run --project backend/tests/Limiar.Simulator -- --hands 10000 --seed 42 --tables 8 --players 4-6 \
///   --tier rookie --profiles conservative:0.4,aggressive:0.3,bluffer:0.3 --churn 0.02 --afk-rate 0.01 --out sim-report.json
/// </code>
/// </summary>
public sealed record SimOptions
{
    public int Hands { get; init; } = 10_000;
    public ulong Seed { get; init; } = 42;
    /// <summary><c>--seed random</c>: a seed sai do CSPRNG e é registrada no log (04 B3.4, mínimo por PR).</summary>
    public bool RandomSeed { get; init; }
    public int Tables { get; init; } = 8;
    public int MinPlayers { get; init; } = 4;
    public int MaxPlayers { get; init; } = 6;
    public string Tier { get; init; } = "rookie";
    /// <summary><c>null</c> = pesos de <c>bots.json</c> (<c>profileWeights</c>).</summary>
    public ProfileWeights? Profiles { get; init; }
    public double Churn { get; init; } = 0.02;
    public double AfkRate { get; init; } = 0.01;
    public string Out { get; init; } = "sim-report.json";
    /// <summary>Pasta do <c>failure-&lt;seed&gt;-&lt;hand&gt;.json</c>; padrão = pasta do <see cref="Out"/>.</summary>
    public string? FailureDir { get; init; }
    public string? BotsPath { get; init; }
    /// <summary>Falha (código 1) se o tempo de parede passar disso (04 B3.4: &lt; 60 s no CI).</summary>
    public long? MaxDurationMs { get; init; }
    /// <summary>INV-12: confere PROJ-01/02 sobre o JSON do <c>Projector</c> do servidor (padrão ligado).</summary>
    public bool ProjectionChecks { get; init; } = true;
    /// <summary>Gancho de teste do próprio simulador: força uma violação na mão global N (prova o dump de falha).</summary>
    public int? InjectViolationAtHand { get; init; }

    /// <summary>Faixas de sala de 02 §2 (o simulador não lê <c>economy.json</c>, que ainda não existe: M4-T12).</summary>
    public TableConfig TableConfig => Tier switch
    {
        "rookie" => new TableConfig(Ante: 10, MinBuyIn: 200, MaxBuyIn: 1_000),
        "mid" => new TableConfig(Ante: 50, MinBuyIn: 1_000, MaxBuyIn: 5_000),
        "high" => new TableConfig(Ante: 250, MinBuyIn: 5_000, MaxBuyIn: 25_000),
        _ => throw new ArgumentException($"--tier desconhecido: {Tier} (rookie | mid | high)."),
    };

    public const string Usage = """
        Limiar.Simulator — bot-vs-bot com invariantes INV-01..INV-12 (docs/04 B3)

          --hands N             mãos no total, somando as mesas (padrão 10000)
          --seed S|random       seed (ulong) ou 'random' (CSPRNG, registrada no log) (padrão 42)
          --tables N            mesas simultâneas (padrão 8)
          --players A-B         jogadores por mesa, 4..6 (padrão 4-6)
          --tier T              rookie | mid | high (02 §2) (padrão rookie)
          --profiles P:w,...    pesos dos perfis (padrão: profileWeights de bots.json)
          --churn p             prob. por mão de um assento sair e outro entrar (padrão 0.02)
          --afk-rate p          prob. de um jogador não agir num turno (padrão 0.01)
          --out arquivo         relatório (padrão sim-report.json)
          --failure-dir pasta   onde gravar failure-<seed>-<hand>.json (padrão: pasta do --out)
          --bots arquivo        bots.json (padrão: config/bots.json ao lado do executável)
          --no-projection-checks  desliga a INV-12 (projeções do servidor; padrão ligada)
          --max-duration-ms N   falha se o tempo de parede passar de N ms
        """;

    public static SimOptions Parse(IReadOnlyList<string> args)
    {
        var o = new SimOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var key = args[i];
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{key} exige um valor.");

            o = key switch
            {
                "--hands" => o with { Hands = PositiveInt(Value(), key) },
                "--seed" => Value() is var s && s == "random"
                    ? o with { Seed = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)), RandomSeed = true }
                    : o with { Seed = ulong.Parse(s, CultureInfo.InvariantCulture) },
                "--tables" => o with { Tables = PositiveInt(Value(), key) },
                "--players" => ParsePlayers(o, Value()),
                "--tier" => o with { Tier = Value() },
                "--profiles" => o with { Profiles = ParseProfiles(Value()) },
                "--churn" => o with { Churn = Probability(Value(), key) },
                "--afk-rate" => o with { AfkRate = Probability(Value(), key) },
                "--out" => o with { Out = Value() },
                "--failure-dir" => o with { FailureDir = Value() },
                "--bots" => o with { BotsPath = Value() },
                "--max-duration-ms" => o with { MaxDurationMs = PositiveInt(Value(), key) },
                "--no-projection-checks" => o with { ProjectionChecks = false },
                "--inject-violation-at-hand" => o with { InjectViolationAtHand = PositiveInt(Value(), key) },
                _ => throw new ArgumentException($"Opção desconhecida: {key}"),
            };
        }

        _ = o.TableConfig; // valida o tier
        return o;
    }

    private static SimOptions ParsePlayers(SimOptions o, string value)
    {
        var parts = value.Split('-');
        var min = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var max = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : min;
        if (parts.Length > 2 || min < 4 || max > 6 || min > max)
            throw new ArgumentException("--players deve ser A-B com 4 ≤ A ≤ B ≤ 6 (01 §4).");
        return o with { MinPlayers = min, MaxPlayers = max };
    }

    private static ProfileWeights ParseProfiles(string value)
    {
        double c = 0, a = 0, b = 0;
        foreach (var item in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = item.Split(':');
            if (kv.Length != 2)
                throw new ArgumentException($"--profiles: item inválido '{item}' (esperado perfil:peso).");
            var w = Probability(kv[1], "--profiles");
            switch (kv[0].Trim())
            {
                case "conservative": c = w; break;
                case "aggressive": a = w; break;
                case "bluffer": b = w; break;
                default: throw new ArgumentException($"--profiles: perfil desconhecido '{kv[0]}'.");
            }
        }
        if (c + a + b <= 0)
            throw new ArgumentException("--profiles precisa somar > 0.");
        return new ProfileWeights(c, a, b);
    }

    private static int PositiveInt(string value, string key)
    {
        var v = int.Parse(value, CultureInfo.InvariantCulture);
        return v > 0 ? v : throw new ArgumentException($"{key} deve ser > 0.");
    }

    private static double Probability(string value, string key)
    {
        var v = double.Parse(value, CultureInfo.InvariantCulture);
        return v is >= 0 and <= 1 ? v : throw new ArgumentException($"{key} deve estar em [0, 1].");
    }
}
