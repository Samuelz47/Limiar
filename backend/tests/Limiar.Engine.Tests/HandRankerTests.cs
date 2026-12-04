using Limiar.Engine.Showdown;

namespace Limiar.Engine.Tests;

public class HandRankerTests
{
    private static IReadOnlyList<int> Win(int limit, params (int Seat, int T, int N)[] p) =>
        HandRanker.Winners(p.Select(x => (x.Seat, new HandScore(x.T, x.N))).ToList(), limit);

    [Fact] // RANK-01: exemplo 4 de 01
    public void Rank01_saved_by_minus_one_wins_on_card_count()
    {
        var x = HandScore.From(new[] { 3, 2, 2, -1 });
        var y = HandScore.From(new[] { 4, 1, 1 });
        Assert.Equal(6, x.Total);
        Assert.False(x.IsBust(6));
        Assert.True(HandRanker.Compare(x, y, 6) > 0);
        Assert.Equal(new[] { 0 }, Win(6, (0, 6, 4), (1, 6, 3)));
    }

    [Fact] // RANK-02
    public void Rank02_valid_three_beats_bust_one_over()
    {
        Assert.Equal(new[] { 1 }, Win(8, (0, 9, 3), (1, 3, 2)));
        Assert.True(HandRanker.Compare(new(3, 2), new(9, 5), 8) > 0);
    }

    [Fact] // RANK-03
    public void Rank03_all_bust_highest_total_wins_then_cards_then_split()
    {
        Assert.Equal(new[] { 0 }, Win(8, (0, 10, 3), (1, 9, 4)));
        Assert.Equal(new[] { 1 }, Win(8, (0, 10, 3), (1, 10, 4)));
        Assert.Equal(new[] { 0, 1 }, Win(8, (0, 10, 4), (1, 10, 4)));
    }

    [Fact] // RANK-04
    public void Rank04_equal_total_and_cards_split_in_input_order()
    {
        Assert.Equal(new[] { 2, 0 }, Win(8, (2, 7, 3), (1, 6, 3), (0, 7, 3)));
    }

    [Fact] // RANK-05
    public void Rank05_negative_total_is_valid_and_loses_to_any_higher_valid()
    {
        var neg = HandScore.From(new[] { -1, -1, 1 });
        Assert.Equal(-1, neg.Total);
        Assert.False(neg.IsBust(0));
        Assert.True(HandRanker.Compare(new(0, 2), neg, 8) > 0);
        Assert.Equal(new[] { 1 }, Win(8, (0, -1, 3), (1, 0, 2)));
    }

    [Fact] // exemplo 1 de 01 §10 (A=10, B=9, C=12 estourou, D=7)
    public void Example1_main_and_side_pots()
    {
        Assert.Equal(new[] { 0 }, Win(10, (0, 10, 4), (1, 9, 4), (2, 12, 4), (3, 7, 4)));
        Assert.Equal(new[] { 1 }, Win(10, (1, 9, 4), (2, 12, 4), (3, 7, 4)));
        Assert.Equal(new[] { 3 }, Win(10, (2, 12, 4), (3, 7, 4)));
    }

    [Fact] // exemplo 2 de 01 §10
    public void Example2_tie_and_all_bust_pot()
    {
        Assert.Equal(new[] { 0, 1 }, Win(8, (0, 8, 4), (1, 8, 4), (2, 10, 4), (3, 9, 4)));
        Assert.Equal(new[] { 1 }, Win(8, (1, 8, 4), (2, 10, 4), (3, 9, 4)));
        Assert.Equal(new[] { 2 }, Win(8, (2, 10, 4), (3, 9, 4)));
    }

    [Fact]
    public void No_eligible_returns_empty()
    {
        Assert.Empty(Win(8));
    }
}
