using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Tests.Pots;

/// <summary>POT-06 (<c>04</c>): propriedades de conservação sobre contribuições aleatórias.</summary>
public class PotPropertyTests
{
    /// <summary>Mão gerada: contribuições coerentes com o fim de uma rodada (aposta não paga já devolvida).</summary>
    public sealed record Scenario(PotContributor[] Contributors, Dictionary<int, int> Ranks, int[] ActionOrder)
    {
        public override string ToString() =>
            $"contrib=[{string.Join(", ", Contributors.Select(c => $"{c.Seat}:{c.HandContrib}{(c.Folded ? "F" : "")}{(c.AllIn ? "A" : "")}"))}] " +
            $"ranks=[{string.Join(", ", Ranks.Select(r => $"{r.Key}:{r.Value}"))}] order=[{string.Join(", ", ActionOrder)}]";
    }

    // kind: 0 = ativo no nível máximo, 1 = all-in (1..max), 2 = desistente (0..max)
    private static Gen<(int Kind, int Fraction, int Rank)> PlayerGen =>
        from kind in Gen.Choose(0, 2)
        from fraction in Gen.Choose(0, 1000)
        from rank in Gen.Choose(1, 3)
        select (kind, fraction, rank);

    private static Gen<Scenario> ScenarioGen =>
        from n in Gen.Choose(2, 6)
        from max in Gen.Choose(1, 5_000)
        from players in PlayerGen.ArrayOf(n)
        from button in Gen.Choose(0, n - 1)
        from anchorAllIn in Gen.Elements(true, false)
        select Make(max, players, button, anchorAllIn);

    private static Scenario Make(int max, (int Kind, int Fraction, int Rank)[] players, int button, bool anchorAllIn)
    {
        var contributors = new PotContributor[players.Length];
        var ranks = new Dictionary<int, int>();
        for (var seat = 0; seat < players.Length; seat++)
        {
            var (kind, fraction, rank) = players[seat];
            contributors[seat] = seat == 0
                // Âncora: pelo menos um não desistente no nível máximo.
                ? new PotContributor(0, max, Folded: false, AllIn: anchorAllIn)
                : kind switch
                {
                    0 => new PotContributor(seat, max, false, false),
                    1 => new PotContributor(seat, Math.Max(1, (long)max * fraction / 1000), false, true),
                    _ => new PotContributor(seat, (long)max * fraction / 1000, true, false),
                };
            if (!contributors[seat].Folded)
                ranks[seat] = rank;
        }

        var order = Enumerable.Range(1, players.Length).Select(i => (button + i) % players.Length).ToArray();
        return new Scenario(contributors, ranks, order);
    }

    [Property(MaxTest = 10_000)]
    public Property POT_06_pots_and_payouts_conserve_chips() =>
        Prop.ForAll(ScenarioGen.ToArbitrary(), s =>
        {
            var pots = PotBuilder.Build(s.Contributors);
            var result = PotDistributor.Distribute(pots, s.Ranks, s.ActionOrder);

            var contribSum = s.Contributors.Sum(c => c.HandContrib);
            var potSum = pots.Sum(p => p.Amount);
            var payoutSum = result.Payouts.Sum(p => p.Amount);
            var folded = s.Contributors.Where(c => c.Folded).Select(c => c.Seat).ToHashSet();

            return potSum == contribSum                                              // INV-03
                && payoutSum == potSum                                               // INV-03
                && pots.All(p => p.Amount > 0 && !p.EligibleSeats.IsEmpty)           // INV-04
                && pots.All(p => p.EligibleSeats.All(seat => !folded.Contains(seat)))
                && result.Payouts.All(p => p.Amount > 0 && !folded.Contains(p.Seat))
                && pots.Zip(pots.Skip(1)).All(pair =>                                // potes aninhados e decrescentes
                       pair.Second.EligibleSeats.All(pair.First.EligibleSeats.Contains)
                       && pair.Second.EligibleSeats.Length < pair.First.EligibleSeats.Length);
        });

    [Property(MaxTest = 10_000)]
    public Property POT_06_odd_chips_differ_by_at_most_one_and_favor_action_order() =>
        Prop.ForAll(ScenarioGen.ToArbitrary(), s =>
        {
            var result = PotDistributor.Distribute(PotBuilder.Build(s.Contributors), s.Ranks, s.ActionOrder);

            return result.Awards.All(award =>
            {
                var amounts = award.Winners.Select(w => w.Amount).ToArray();
                var orderIdx = award.Winners.Select(w => Array.IndexOf(s.ActionOrder, w.Seat)).ToArray();
                return amounts.Sum() == award.Amount
                    && amounts.Max() - amounts.Min() <= 1
                    && amounts.Zip(amounts.Skip(1)).All(p => p.First >= p.Second)
                    && orderIdx.Zip(orderIdx.Skip(1)).All(p => p.First < p.Second);
            });
        });
}
