using Limiar.Engine.Cards;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Cards;

public class DeckTests
{
    private static readonly sbyte[] Values = [-1, 1, 2, 3, 4, 5, 6, 7];
    private static readonly int[] Copies = [7, 7, 6, 5, 4, 3, 2, 1];

    [Fact] // DECK-01
    public void DECK_01_composition_is_35_cards_sum_77()
    {
        var deck = DeckFactory.CreateOrdered();
        Assert.Equal(35, deck.Length);
        Assert.Equal(77, deck.Sum(c => c.Value));
        for (var i = 0; i < Values.Length; i++)
            Assert.Equal(Copies[i], deck.Count(c => c.Value == Values[i]));
    }

    [Fact]
    public void Shuffled_deck_keeps_composition()
    {
        var deck = new ShuffledDeckProvider(new SeededRandomSource(1)).NewDeck();
        Assert.Equal(35, deck.Count);
        Assert.Equal(77, deck.Sum(c => c.Value));
        Assert.Equal(7, deck.Count(c => c.Value == -1));
    }

    [Fact]
    public void Same_seed_same_deck_and_hands_are_reshuffled()
    {
        var a = new ShuffledDeckProvider(new SeededRandomSource(42));
        var b = new ShuffledDeckProvider(new SeededRandomSource(42));
        var a1 = a.NewDeck();
        Assert.Equal(a1, b.NewDeck());
        Assert.NotEqual(a1, a.NewDeck());
    }

    [Fact] // DECK-02: qui-quadrado posição × valor, 1e6 embaralhamentos
    public void DECK_02_shuffle_is_uniform()
    {
        const int n = 1_000_000;
        var provider = new ShuffledDeckProvider(new SeededRandomSource(20261204));
        var idx = new int[256];
        for (var i = 0; i < Values.Length; i++) idx[(byte)Values[i]] = i;
        var counts = new long[35, 8];
        for (var s = 0; s < n; s++)
        {
            var deck = provider.NewDeck();
            for (var p = 0; p < 35; p++) counts[p, idx[(byte)deck[p].Value]]++;
        }
        double chi2 = 0;
        for (var p = 0; p < 35; p++)
            for (var v = 0; v < 8; v++)
            {
                var expected = (double)n * Copies[v] / 35;
                var d = counts[p, v] - expected;
                chi2 += d * d / expected;
            }
        const double df = 34 * 7;
        // Wilson–Hilferty: quantil 0,99 do qui-quadrado (z = 2,3263).
        var critical = df * Math.Pow(1 - 2 / (9 * df) + 2.3263 * Math.Sqrt(2 / (9 * df)), 3);
        Assert.True(chi2 < critical, $"chi2={chi2:F1} >= crítico={critical:F1}");
    }

    [Fact]
    public void Rigged_deck_returns_values_in_order()
    {
        var deck = new RiggedDeckProvider(3, -1, 7).NewDeck();
        Assert.Equal(new[] { 3, -1, 7 }, deck.Select(c => (int)c.Value));
    }
}
