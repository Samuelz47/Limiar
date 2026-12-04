using Limiar.Engine.Pots;

namespace Limiar.Engine.Tests.Pots;

/// <summary>Dinheiro morto de quem saiu da mão acima da maior contribuição viva (D-016, 01 §10).</summary>
public class PotDeadMoneyTests
{
    [Fact]
    public void Folded_top_contribution_goes_to_the_last_live_pot()
    {
        var pots = PotBuilder.Build([new(0, 110, true, false), new(1, 10, true, false), new(2, 10, true, false), new(3, 10, false, false)]);
        Assert.Equal([new Pot(140, [3])], pots.ToArray());
    }

    [Fact]
    public void Dead_money_above_side_pots_joins_the_highest_live_pot()
    {
        var pots = PotBuilder.Build([new(0, 300, true, false), new(1, 200, false, false), new(2, 100, false, true)]);
        Assert.Equal([new Pot(300, [1, 2]), new Pot(300, [1])], pots.ToArray());
        Assert.Equal(600, pots.Sum(p => p.Amount));
    }
}
