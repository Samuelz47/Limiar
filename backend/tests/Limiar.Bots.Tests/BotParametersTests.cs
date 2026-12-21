using System.Text.Json.Nodes;
using static Limiar.Bots.Tests.BotKit;

namespace Limiar.Bots.Tests;

/// <summary>A política lê os parâmetros de <c>bots.json</c> (M1-T11 DoD), que batem com 01 §9.3.</summary>
public class BotParametersTests
{
    private static readonly string RealJson = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    [Fact]
    public void Loads_the_real_bots_json_with_the_values_of_01()
    {
        var p = Params;
        Assert.Equal(1, p.Version);
        Assert.Equal(new ProfileWeights(0.40, 0.30, 0.30), p.ProfileWeights);
        Assert.Equal(new ThinkTime(2000, 4000), p.ThinkTimeMs);
        Assert.Equal(0.05, p.NoiseEpsilon);
        Assert.Equal(new StrengthWeights(0.4, 0.59), p.Strength);
        Assert.Equal(new BlufferRevealRule("bluffer", 0.60, 0.20), p.Reveal.Bluffer);
        Assert.Equal(new DrawProfile(0.27, 0.05), p.DrawFor(BotProfile.Aggressive));
        Assert.Equal(new OverLimitHit(2, 0.15), p.Draw.OverLimitHit);

        var aggressive = p.BettingFor(BotProfile.Aggressive);
        Assert.Equal([new BetTier(0.90, 0.5), new BetTier(0.72, 0.375)], aggressive.Bet.ToArray());
        Assert.Equal(new RaiseRule(0.95, 2.0), aggressive.Raise);
        Assert.Equal(0.30, aggressive.CallMargin);
        Assert.Null(aggressive.BluffBet);

        var bluffer = p.BettingFor(BotProfile.Bluffer);
        Assert.Equal(new BluffBet(0.35, 0.25, 0.375), bluffer.BluffBet);
        Assert.Equal(new BluffRaise(0.35, 0.15, 2, 2.0), bluffer.BluffRaise);
        Assert.Equal(1.00, p.BettingFor(BotProfile.Conservative).AllInMinH);
        Assert.Equal(0.50, p.Betting.AllInStackCommitFraction);
    }

    [Fact] // Mudar o arquivo muda o bot: o limiar vem do JSON, não do código
    public void Policy_follows_the_file_not_hardcoded_numbers()
    {
        var json = JsonNode.Parse(RealJson)!;
        json["betting"]!["conservative"]!["bet"]![0]!["minH"] = 0.80; // H = 0,749 deixa de bastar
        var p = BotParameters.FromJson(json.ToJsonString());
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals);

        var d = new BotPolicy(p).Decide(Context(state, 0, BotProfile.Conservative))!;

        Assert.Equal(Engine.Betting.BetAction.Check, ((Engine.Betting.PlaceBet)d.Command).Action);
    }

    [Theory]
    [InlineData("version", "2")]
    [InlineData("noiseEpsilon", "1.5")]
    [InlineData("noiseEpsilon", "null")]
    [InlineData("thinkTimeMs", """{ "min": 4000, "max": 2000 }""")]
    [InlineData("strength", """{ "weightTotalRatio": 0.4 }""")]
    public void Rejects_values_outside_the_schema(string property, string value)
    {
        var json = JsonNode.Parse(RealJson)!;
        json[property] = JsonNode.Parse(value);

        Assert.Throws<FormatException>(() => BotParameters.FromJson(json.ToJsonString()));
    }

    [Fact]
    public void Rejects_bad_nested_values()
    {
        var json = JsonNode.Parse(RealJson)!;
        json["betting"]!["aggressive"]!["raise"]!["multiplier"] = 1.0;
        Assert.Throws<FormatException>(() => BotParameters.FromJson(json.ToJsonString()));

        json = JsonNode.Parse(RealJson)!;
        json["betting"]!["bluffer"]!["bet"] = new JsonArray();
        Assert.Throws<FormatException>(() => BotParameters.FromJson(json.ToJsonString()));

        json = JsonNode.Parse(RealJson)!;
        json["reveal"]!["conservative"]!["rule"] = "highest";
        Assert.Throws<FormatException>(() => BotParameters.FromJson(json.ToJsonString()));

        Assert.Throws<FormatException>(() => BotParameters.FromJson("{ not json"));
        Assert.Throws<FormatException>(() => BotParameters.FromJson("null"));
    }
}
