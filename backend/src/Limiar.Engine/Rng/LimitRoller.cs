namespace Limiar.Engine.Rng;

/// <summary>Sorteio do limite da mão: L = 5 + RandomInt(0..7) (01 §3).</summary>
public static class LimitRoller
{
    public const int Min = 5;
    public const int Max = 12;

    public static int Roll(IRandomSource rng) => Min + rng.NextInt(Max - Min + 1);
}
