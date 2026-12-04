using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Limiar.Bots;

/// <summary>
/// Parâmetros dos bots, 1:1 com <c>backend/src/Limiar.Server/config/bots.json</c> (esquema em
/// <c>bots.schema.json</c>, valores de 01 §9). Os valores são do Game Designer; aqui só se lê e valida.
/// </summary>
public sealed record BotParameters(
    int Version,
    ProfileWeights ProfileWeights,
    ThinkTime ThinkTimeMs,
    double NoiseEpsilon,
    StrengthWeights Strength,
    RevealParameters Reveal,
    DrawParameters Draw,
    BettingParameters Betting)
{
    public const int SupportedVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
    };

    /// <summary>Lê e valida o conteúdo de <c>bots.json</c>. Lança <see cref="FormatException"/> se algo estiver fora do esquema.</summary>
    public static BotParameters FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        BotParameters? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<BotParameters>(json, Options);
        }
        catch (JsonException e)
        {
            throw new FormatException($"bots.json inválido: {e.Message}", e);
        }
        if (parsed is null)
            throw new FormatException("bots.json vazio.");
        parsed.Validate();
        return parsed;
    }

    /// <summary>Lê <c>bots.json</c> do disco.</summary>
    public static BotParameters Load(string path) => FromJson(File.ReadAllText(path));

    /// <summary>Parâmetros de compras do perfil.</summary>
    public DrawProfile DrawFor(BotProfile profile) => profile switch
    {
        BotProfile.Conservative => Draw.Conservative,
        BotProfile.Aggressive => Draw.Aggressive,
        BotProfile.Bluffer => Draw.Bluffer,
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null),
    };

    /// <summary>Parâmetros de apostas do perfil.</summary>
    public BettingProfile BettingFor(BotProfile profile) => profile switch
    {
        BotProfile.Conservative => Betting.Conservative,
        BotProfile.Aggressive => Betting.Aggressive,
        BotProfile.Bluffer => Betting.Bluffer,
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null),
    };

    /// <summary>Mesmas restrições de <c>bots.schema.json</c> (o servidor não depende de validador de schema).</summary>
    private void Validate()
    {
        Require(Version == SupportedVersion, $"version deve ser {SupportedVersion}");
        Prob(ProfileWeights.Conservative, "profileWeights.conservative");
        Prob(ProfileWeights.Aggressive, "profileWeights.aggressive");
        Prob(ProfileWeights.Bluffer, "profileWeights.bluffer");
        Require(ProfileWeights.Conservative + ProfileWeights.Aggressive + ProfileWeights.Bluffer > 0,
            "profileWeights precisa somar > 0");
        Require(ThinkTimeMs.Min >= 0 && ThinkTimeMs.Min <= ThinkTimeMs.Max, "thinkTimeMs: 0 ≤ min ≤ max");
        Prob(NoiseEpsilon, "noiseEpsilon");
        Prob(Strength.WeightTotalRatio, "strength.weightTotalRatio");
        Prob(Strength.WeightBeat, "strength.weightBeat");

        Require(Reveal.Conservative.Rule == "median", "reveal.conservative.rule deve ser \"median\"");
        Require(Reveal.Aggressive.Rule == "highest", "reveal.aggressive.rule deve ser \"highest\"");
        Require(Reveal.Bluffer.Rule == "bluffer", "reveal.bluffer.rule deve ser \"bluffer\"");
        Prob(Reveal.Bluffer.HideThreshold, "reveal.bluffer.hideThreshold");
        Prob(Reveal.Bluffer.InvertChance, "reveal.bluffer.invertChance");

        foreach (var (name, d) in new[] { ("conservative", Draw.Conservative), ("aggressive", Draw.Aggressive), ("bluffer", Draw.Bluffer) })
        {
            Prob(d.BustThreshold, $"draw.{name}.bustThreshold");
            Prob(d.EstBonus, $"draw.{name}.estBonus");
        }
        Require(Draw.OverLimitHit.MaxOver >= 0, "draw.overLimitHit.maxOver ≥ 0");
        Prob(Draw.OverLimitHit.MinPNeg, "draw.overLimitHit.minPNeg");

        foreach (var (name, b) in new[] { ("conservative", Betting.Conservative), ("aggressive", Betting.Aggressive), ("bluffer", Betting.Bluffer) })
        {
            Require(!b.Bet.IsDefaultOrEmpty, $"betting.{name}.bet precisa de ≥ 1 faixa");
            foreach (var tier in b.Bet)
            {
                Prob(tier.MinH, $"betting.{name}.bet[].minH");
                Require(tier.PotFraction > 0, $"betting.{name}.bet[].potFraction > 0");
            }
            Prob(b.Raise.MinH, $"betting.{name}.raise.minH");
            Require(b.Raise.Multiplier > 1, $"betting.{name}.raise.multiplier > 1");
            Require(b.CallMargin is >= -1 and <= 1, $"betting.{name}.callMargin em [-1, 1]");
            Prob(b.AllInMinH, $"betting.{name}.allInMinH");
            if (b.BluffBet is { } bb)
            {
                Prob(bb.MaxH, $"betting.{name}.bluffBet.maxH");
                Prob(bb.Chance, $"betting.{name}.bluffBet.chance");
                Require(bb.PotFraction > 0, $"betting.{name}.bluffBet.potFraction > 0");
            }
            if (b.BluffRaise is { } br)
            {
                Prob(br.MaxH, $"betting.{name}.bluffRaise.maxH");
                Prob(br.Chance, $"betting.{name}.bluffRaise.chance");
                Require(br.MaxActiveOpponents >= 1, $"betting.{name}.bluffRaise.maxActiveOpponents ≥ 1");
                Require(br.Multiplier > 1, $"betting.{name}.bluffRaise.multiplier > 1");
            }
        }
        Prob(Betting.AllInStackCommitFraction, "betting.allInStackCommitFraction");
    }

    private static void Prob(double value, string name) =>
        Require(value is >= 0 and <= 1, $"{name} deve estar em [0, 1] (veio {value})");

    private static void Require(bool ok, string message)
    {
        if (!ok)
            throw new FormatException($"bots.json inválido: {message}.");
    }
}

/// <summary>Pesos do sorteio de perfil (01 §9.1: 40/30/30).</summary>
public sealed record ProfileWeights(double Conservative, double Aggressive, double Bluffer);

/// <summary>Atraso uniforme antes de enviar a intenção (01 §9.1: 2.000–4.000 ms). Usado pelo <c>TableActor</c>, não pela política.</summary>
public sealed record ThinkTime(int Min, int Max);

/// <summary>Pesos de <c>H = a × clamp(T/L) + b × média(Beat_i)</c> (01 §9.2: 0,4 e 0,6).</summary>
public sealed record StrengthWeights(double WeightTotalRatio, double WeightBeat);

/// <summary>Escolha da carta revelada por perfil (01 §9.3).</summary>
public sealed record RevealParameters(RevealRule Conservative, RevealRule Aggressive, BlufferRevealRule Bluffer);

public sealed record RevealRule(string Rule);

public sealed record BlufferRevealRule(string Rule, double HideThreshold, double InvertChance);

/// <summary>Compras por perfil + regra comum de "estourado perto do limite" (01 §9.3).</summary>
public sealed record DrawParameters(DrawProfile Conservative, DrawProfile Aggressive, DrawProfile Bluffer, OverLimitHit OverLimitHit);

/// <summary>Hit se <c>P_bust ≤ BustThreshold</c> (+ <c>EstBonus</c> se algum oponente parece válido e acima de <c>T</c>).</summary>
public sealed record DrawProfile(double BustThreshold, double EstBonus);

/// <summary><c>T &gt; L</c>: Hit se <c>T − L ≤ MaxOver</c> e <c>P_neg ≥ MinPNeg</c>.</summary>
public sealed record OverLimitHit(int MaxOver, double MinPNeg);

/// <summary>Apostas por perfil (01 §9.3) + limiar de comprometimento que vira all-in.</summary>
public sealed record BettingParameters(
    BettingProfile Conservative,
    BettingProfile Aggressive,
    BettingProfile Bluffer,
    double AllInStackCommitFraction);

/// <summary>
/// Parâmetros de aposta de um perfil. <c>Bet</c>: faixas <c>H ≥ MinH → Bet PotFraction × pote</c>;
/// vale a faixa de maior <c>MinH</c> atingida. <c>BluffBet</c>/<c>BluffRaise</c> só existem no Blefador.
/// </summary>
public sealed record BettingProfile(
    ImmutableArray<BetTier> Bet,
    RaiseRule Raise,
    double CallMargin,
    double AllInMinH,
    BluffBet? BluffBet = null,
    BluffRaise? BluffRaise = null);

public sealed record BetTier(double MinH, double PotFraction);

public sealed record RaiseRule(double MinH, double Multiplier);

public sealed record BluffBet(double MaxH, double Chance, double PotFraction);

public sealed record BluffRaise(double MaxH, double Chance, int MaxActiveOpponents, double Multiplier);
