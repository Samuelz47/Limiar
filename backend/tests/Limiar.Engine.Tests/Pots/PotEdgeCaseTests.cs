using System.Collections.Immutable;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Tests.Pots;

/// <summary>Casos de borda e validação de <c>Engine/Pots</c> (cobertura de 100%).</summary>
public class PotEdgeCaseTests
{
    [Fact]
    public void Build_with_no_contributors_returns_no_pots()
    {
        Assert.Empty(PotBuilder.Build([]));
    }

    [Fact]
    public void Build_with_only_zero_contributions_returns_no_pots()
    {
        Assert.Empty(PotBuilder.Build([new(0, 0, false, true), new(1, 0, false, false)]));
    }

    [Fact]
    public void Build_rejects_negative_contribution()
    {
        Assert.Throws<ArgumentException>(() => PotBuilder.Build([new(0, -1, false, false)]));
    }

    [Fact]
    public void Build_rejects_repeated_seat()
    {
        Assert.Throws<ArgumentException>(() => PotBuilder.Build([new(0, 10, false, false), new(0, 10, false, false)]));
    }

    [Fact]
    public void Build_rejects_null()
    {
        Assert.Throws<ArgumentNullException>(() => PotBuilder.Build(null!));
        Assert.Throws<ArgumentNullException>(() => PotBuilder.MergeConsecutive(null!));
    }

    [Fact]
    public void Build_defensive_chips_above_every_eligible_go_to_last_pot()
    {
        // Folded com mais do que qualquer elegível (não deve ocorrer depois da aposta não paga): 01 §10, ramo defensivo.
        var pots = PotBuilder.Build([new(0, 60, false, true), new(1, 100, true, false), new(2, 60, false, false)]);

        Assert.Equal([new Pot(220, [0, 2])], pots.ToArray());
    }

    [Fact]
    public void Build_throws_when_everyone_folded()
    {
        Assert.Throws<InvalidOperationException>(() => PotBuilder.Build([new(0, 10, true, false), new(1, 10, true, false)]));
    }

    [Fact]
    public void Uncalled_returns_null_when_top_is_matched_or_nothing_was_bet()
    {
        Assert.Null(UncalledBet.Compute([]));
        Assert.Null(UncalledBet.Compute([new(0, 0), new(1, 0)]));
        Assert.Null(UncalledBet.Compute([new(0, 100), new(1, 100), new(2, 40)]));
    }

    [Fact]
    public void Uncalled_counts_folded_contributions_and_handles_any_order()
    {
        // A aposta 100, B paga 100, C aumenta para 300, A e B desistem → C recebe 200 de volta.
        Assert.Equal(new SeatAmount(2, 200), UncalledBet.Compute([new(0, 100), new(1, 100), new(2, 300)]));
        Assert.Equal(new SeatAmount(2, 200), UncalledBet.Compute([new(2, 300), new(0, 100), new(1, 50)]));
        // Só um jogador colocou fichas: volta tudo.
        Assert.Equal(new SeatAmount(3, 40), UncalledBet.Compute([new(0, 0), new(3, 40)]));
    }

    [Fact]
    public void Uncalled_rejects_negative_and_null()
    {
        Assert.Throws<ArgumentException>(() => UncalledBet.Compute([new(0, -5)]));
        Assert.Throws<ArgumentNullException>(() => UncalledBet.Compute(null!));
    }

    [Fact]
    public void Distribute_with_no_pots_pays_nothing()
    {
        var result = PotDistributor.Distribute([], new Dictionary<int, int>(), [0, 1]);

        Assert.Empty(result.Awards);
        Assert.Empty(result.Payouts);
    }

    [Fact]
    public void Distribute_ranks_only_among_eligible_of_each_pot()
    {
        // O assento 0 é o melhor, mas só é elegível ao principal.
        Pot[] pots = [new(90, [0, 1, 2]), new(40, [1, 2])];
        var ranks = new Dictionary<int, int> { [0] = 1, [1] = 3, [2] = 2 };

        var result = PotDistributor.Distribute(pots, ranks, [0, 1, 2]);

        Assert.Equal(0, result.Awards[0].Index);
        Assert.Equal(1, result.Awards[1].Index);
        Assert.Equal(40, result.Awards[1].Amount);
        Assert.Equal([1, 2], result.Awards[1].EligibleSeats.ToArray());
        Assert.Equal([new SeatAmount(0, 90), new SeatAmount(2, 40)], result.Payouts.ToArray());
    }

    [Fact]
    public void Distribute_rejects_invalid_input()
    {
        var ranks = new Dictionary<int, int> { [0] = 1, [1] = 2 };
        int[] order = [0, 1];

        Assert.Throws<ArgumentNullException>(() => PotDistributor.Distribute(null!, ranks, order));
        Assert.Throws<ArgumentNullException>(() => PotDistributor.Distribute([], null!, order));
        Assert.Throws<ArgumentNullException>(() => PotDistributor.Distribute([], ranks, null!));
        Assert.Throws<ArgumentException>(() => PotDistributor.Distribute([], ranks, [0, 0]));
        Assert.Throws<ArgumentException>(() => PotDistributor.Distribute([new Pot(0, [0])], ranks, order));
        Assert.Throws<ArgumentException>(() => PotDistributor.Distribute([new Pot(10, [])], ranks, order));
        Assert.Throws<ArgumentException>(() => PotDistributor.Distribute([new Pot(10, default)], ranks, order));
        Assert.Throws<ArgumentException>(() => PotDistributor.Distribute([new Pot(10, [0, 2])], ranks, [0, 1, 2]));
        Assert.Throws<ArgumentException>(() => PotDistributor.Distribute([new Pot(10, [0, 1])], ranks, [0]));
    }

    [Fact]
    public void Pot_equality_compares_eligible_seats_by_value()
    {
        var a = new Pot(10, ImmutableArray.Create(0, 1));
        var b = new Pot(10, ImmutableArray.Create(0, 1));

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new Pot(10, [0, 2]));
        Assert.NotEqual(a, new Pot(11, [0, 1]));
        Assert.False(a.Equals(null));
    }
}
