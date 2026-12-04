namespace Limiar.Engine.Cards;

/// <summary>Carta sem naipe: só o valor (−1, 1..7). Ver 01 §2.</summary>
public readonly record struct Card(sbyte Value)
{
    public override string ToString() => Value.ToString();
}
