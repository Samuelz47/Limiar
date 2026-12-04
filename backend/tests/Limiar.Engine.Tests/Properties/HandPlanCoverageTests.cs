using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using FsCheck.Fluent;
using Xunit.Abstractions;

namespace Limiar.Engine.Tests.Properties;

/// <summary>
/// Guarda do gerador (M1-T13): os roteiros precisam alcançar as situações difíceis do motor, senão as
/// propriedades passam "por não testar nada". Conta, em 3.000 mãos, quantas atingiram cada situação.
/// </summary>
public class HandPlanCoverageTests(ITestOutputHelper output)
{
    [Fact]
    public void Generator_reaches_the_hard_situations()
    {
        var counts = new SortedDictionary<string, int>();
        void Hit(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;

        foreach (var plan in HandPlans.PlanGen.Sample(3_000, 50))
        {
            var trace = HandPlans.Run(plan);
            var events = trace.Steps.Where(s => s.Result.Ok).SelectMany(s => s.Result.Events).Concat(trace.Start.Events).ToList();
            var end = trace.Final;

            Hit(end.Phase == HandPhase.Showdown ? "end: Showdown" : "end: Payout (W.O.)");
            if (events.OfType<BettingRoundEnded>().Any(e => e.Skipped)) Hit("round skipped");
            if (events.OfType<BettingRoundEnded>().Any(e => !e.UncalledReturned.IsEmpty)) Hit("uncalled bet returned");
            if (end.Pots.Length > 1) Hit("side pots (> 1 pot)");
            if (events.OfType<AntesPosted>().Any(a => a.Posted.Any(p => p.AllIn))) Hit("all-in on ante");
            if (events.OfType<BetPlaced>().Any(b => b.Action == BetAction.AllIn)) Hit("all-in bet");
            if (events.OfType<BetPlaced>().Any(b => b.Action == BetAction.Raise)) Hit("raise");
            if (events.OfType<BetPlaced>().Any(b => b.Action == BetAction.Fold)) Hit("fold");
            if (events.OfType<BetPlaced>().Any(b => b.Auto)) Hit("betting timeout");
            if (events.OfType<PlayerHit>().Any()) Hit("hit");
            if (events.OfType<PlayerStayed>().Any(s => s.Auto)) Hit("hit-phase timeout");
            if (events.OfType<HitPhaseEnded>().Any(e => e.Reason == HitPhaseEndReason.DeckEmpty)) Hit("deck empty");
            if (events.OfType<CardsRevealed>().Any(r => r.Reveals.Any(x => x.Auto))) Hit("reveal timeout");
            if (end.Players.Values.Any(p => !p.Folded && p.Initial.Concat(p.Hits).Sum(c => c.Value) > end.Limit)) Hit("bust at the end");
            foreach (var code in trace.Steps.Where(s => !s.Result.Ok).Select(s => s.Result.Error!.Value).Distinct())
                Hit($"error {code}");
        }

        foreach (var (key, n) in counts)
            output.WriteLine($"{n,5}  {key}");

        string[] required =
        [
            "end: Showdown", "end: Payout (W.O.)", "round skipped", "uncalled bet returned", "side pots (> 1 pot)",
            "all-in on ante", "all-in bet", "raise", "fold", "betting timeout", "hit", "hit-phase timeout",
            "deck empty", "reveal timeout", "bust at the end",
            "error WrongPhase", "error NotInHand", "error StaleTurn", "error InvalidSlot", "error NotYourTurn",
            "error IllegalAction", "error InvalidAmount",
        ];
        var missing = required.Where(k => counts.GetValueOrDefault(k) < 5).ToList();
        Assert.True(missing.Count == 0, "situações pouco alcançadas pelo gerador: " + string.Join(", ", missing));
    }
}
