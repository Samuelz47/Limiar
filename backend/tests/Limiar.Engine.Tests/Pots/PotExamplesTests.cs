using System.Collections.Immutable;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Tests.Pots;

/// <summary>Exemplos literais de <c>01</c> §10 e testes POT-01..POT-05 de <c>04</c>.</summary>
public class PotExamplesTests
{
    private const int A = 0, B = 1, C = 2, D = 3, E = 4;

    private static PotContributor Active(int seat, long contrib) => new(seat, contrib, Folded: false, AllIn: false);
    private static PotContributor AllIn(int seat, long contrib) => new(seat, contrib, Folded: false, AllIn: true);
    private static PotContributor Folded(int seat, long contrib) => new(seat, contrib, Folded: true, AllIn: false);

    private static void AssertPot(Pot pot, long amount, params int[] eligible)
    {
        Assert.Equal(amount, pot.Amount);
        Assert.Equal(eligible, pot.EligibleSeats.ToArray());
    }

    private static long PayoutOf(PotDistribution d, int seat) =>
        d.Payouts.Where(p => p.Seat == seat).Sum(p => p.Amount);

    [Fact]
    public void POT_01_four_players_two_all_ins()
    {
        // Ante 10, L = 10. Stacks: A 60, B 160, C 400, D 400.
        var initial = new Dictionary<int, long> { [A] = 60, [B] = 160, [C] = 400, [D] = 400 };
        var contributors = new[] { AllIn(A, 60), AllIn(B, 160), Active(C, 260), Active(D, 260) };

        var pots = PotBuilder.Build(contributors);

        Assert.Equal(3, pots.Length);
        AssertPot(pots[0], 240, A, B, C, D);
        AssertPot(pots[1], 300, B, C, D);
        AssertPot(pots[2], 200, C, D);
        Assert.Equal(740, pots.Sum(p => p.Amount));

        // A = 10 (válida), B = 9, C = 12 (estourou), D = 7 → A > B > D > C.
        var ranks = new Dictionary<int, int> { [A] = 1, [B] = 2, [D] = 3, [C] = 4 };
        var result = PotDistributor.Distribute(pots, ranks, [A, B, C, D]);

        Assert.Equal([new SeatAmount(A, 240)], result.Awards[0].Winners.ToArray());
        Assert.Equal([new SeatAmount(B, 300)], result.Awards[1].Winners.ToArray());
        Assert.Equal([new SeatAmount(D, 200)], result.Awards[2].Winners.ToArray());
        Assert.Equal(
            [new SeatAmount(A, 240), new SeatAmount(B, 300), new SeatAmount(D, 200)],
            result.Payouts.ToArray());

        // Stacks finais: A 240, B 300, C 140, D 340 → soma 1.020.
        var final = contributors.ToDictionary(
            c => c.Seat,
            c => initial[c.Seat] - c.HandContrib + PayoutOf(result, c.Seat));
        Assert.Equal(240, final[A]);
        Assert.Equal(300, final[B]);
        Assert.Equal(140, final[C]);
        Assert.Equal(340, final[D]);
        Assert.Equal(1_020, final.Values.Sum());
    }

    [Fact]
    public void POT_02_five_players_fold_odd_chip_and_all_busted_pot()
    {
        // Ante 5, L = 8. Botão = E → primeiro a agir é A.
        var contributors = new[] { AllIn(A, 45), AllIn(B, 120), Active(C, 200), Active(D, 200), Folded(E, 25) };

        var pots = PotBuilder.Build(contributors);

        Assert.Equal(3, pots.Length);
        AssertPot(pots[0], 205, A, B, C, D);
        AssertPot(pots[1], 225, B, C, D);
        AssertPot(pots[2], 160, C, D);
        Assert.Equal(590, pots.Sum(p => p.Amount));

        // A = 8 (4 cartas), B = 8 (4 cartas), C = 10 (estourou), D = 9 (estourou) → A = B > C > D.
        var ranks = new Dictionary<int, int> { [A] = 1, [B] = 1, [C] = 2, [D] = 3 };
        var result = PotDistributor.Distribute(pots, ranks, [A, B, C, D, E]);

        Assert.Equal([new SeatAmount(A, 103), new SeatAmount(B, 102)], result.Awards[0].Winners.ToArray());
        Assert.Equal([new SeatAmount(B, 225)], result.Awards[1].Winners.ToArray());
        Assert.Equal([new SeatAmount(C, 160)], result.Awards[2].Winners.ToArray());
        Assert.Equal(
            [new SeatAmount(A, 103), new SeatAmount(B, 327), new SeatAmount(C, 160)],
            result.Payouts.ToArray());
        Assert.Equal(0, PayoutOf(result, D));
        Assert.Equal(0, PayoutOf(result, E));
        Assert.Equal(590, result.Payouts.Sum(p => p.Amount));
    }

    [Fact]
    public void POT_03_uncalled_bet_is_returned_before_BuildPots()
    {
        // Antes das Apostas 2: A all-in com 50 (na rodada 1); B, C, D com 50 cada.
        // Apostas 2: C aposta 300; D (stack 120) dá all-in de 120; B desiste.
        var round2 = new[] { new SeatAmount(A, 0), new SeatAmount(B, 0), new SeatAmount(C, 300), new SeatAmount(D, 120) };

        var uncalled = UncalledBet.Compute(round2);

        Assert.Equal(new SeatAmount(C, 180), uncalled);

        var contributors = new[] { AllIn(A, 50), Folded(B, 50), Active(C, 50 + 300 - 180), AllIn(D, 50 + 120) };
        var pots = PotBuilder.Build(contributors);

        Assert.Equal(2, pots.Length);
        AssertPot(pots[0], 200, A, C, D);
        // O paralelo final entre C e D fica com 120 de cada (170 − 50 do nível de A).
        AssertPot(pots[1], 240, C, D);
        Assert.Equal(contributors.Sum(c => c.HandContrib), pots.Sum(p => p.Amount));
    }

    [Fact]
    public void POT_04_odd_chips_with_three_tied_go_in_action_order()
    {
        // Botão no assento 2 → ordem de ação 3, 4, 5, 0, 1, 2. Empatados: 1, 4, 5.
        int[] order = [3, 4, 5, 0, 1, 2];
        var ranks = new Dictionary<int, int> { [1] = 1, [4] = 1, [5] = 1, [3] = 2 };

        var result = PotDistributor.Distribute([new Pot(100, [1, 3, 4, 5])], ranks, order);

        Assert.Equal(
            [new SeatAmount(4, 34), new SeatAmount(5, 33), new SeatAmount(1, 33)],
            result.Awards[0].Winners.ToArray());

        var withTwoOddChips = PotDistributor.Distribute([new Pot(101, [1, 3, 4, 5])], ranks, order);
        Assert.Equal(
            [new SeatAmount(4, 34), new SeatAmount(5, 34), new SeatAmount(1, 33)],
            withTwoOddChips.Awards[0].Winners.ToArray());
    }

    [Fact]
    public void POT_05_equal_all_in_levels_produce_a_single_pot_per_level()
    {
        var pots = PotBuilder.Build([AllIn(A, 50), AllIn(B, 50), Active(C, 200), Active(D, 200)]);

        Assert.Equal(2, pots.Length);
        AssertPot(pots[0], 200, A, B, C, D);
        AssertPot(pots[1], 300, C, D);
    }

    [Fact]
    public void POT_05_consecutive_pots_with_same_eligible_are_merged()
    {
        var merged = PotBuilder.MergeConsecutive(
        [
            new Pot(100, [0, 1, 2]),
            new Pot(40, [0, 1, 2]),
            new Pot(60, [1, 2]),
            new Pot(10, [0, 1, 2]), // mesmo conjunto do 1º, mas não consecutivo: não mescla
        ]);

        Assert.Equal(
            [new Pot(140, [0, 1, 2]), new Pot(60, [1, 2]), new Pot(10, [0, 1, 2])],
            merged.ToArray());
    }

    [Fact]
    public void Win_by_forfeit_gives_everything_to_the_last_player()
    {
        // B ficou sozinho; a aposta não paga dele já foi devolvida (30 = maior contribuição dos desistentes).
        var pots = PotBuilder.Build([Folded(A, 30), Active(B, 30), Folded(C, 10), Folded(D, 10)]);

        Assert.Single(pots);
        AssertPot(pots[0], 80, B);

        var result = PotDistributor.Distribute(pots, new Dictionary<int, int> { [B] = 1 }, [A, B, C, D]);
        Assert.Equal([new SeatAmount(B, 80)], result.Payouts.ToArray());
    }

    [Fact]
    public void BET_10_short_ante_all_in_is_eligible_only_for_main_pot()
    {
        // Ante 10; A só tinha 4.
        var pots = PotBuilder.Build([AllIn(A, 4), Active(B, 10), Active(C, 10), Active(D, 10)]);

        Assert.Equal(2, pots.Length);
        AssertPot(pots[0], 16, A, B, C, D);
        AssertPot(pots[1], 18, B, C, D);
    }
}
