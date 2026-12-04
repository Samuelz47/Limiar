namespace Limiar.Engine.Cards;

/// <summary>Cria o baralho ordenado com a composição de 01 §2 (35 cartas, soma 77).</summary>
public static class DeckFactory
{
    public const int Size = 35;

    /// <summary>(valor, cópias) conforme a tabela de 01 §2.</summary>
    public static IReadOnlyList<(sbyte Value, int Copies)> Composition { get; } =
    [
        (-1, 7), (1, 7), (2, 6), (3, 5), (4, 4), (5, 3), (6, 2), (7, 1),
    ];

    public static Card[] CreateOrdered()
    {
        var cards = new Card[Size];
        var i = 0;
        foreach (var (value, copies) in Composition)
            for (var c = 0; c < copies; c++)
                cards[i++] = new Card(value);
        return cards;
    }
}
