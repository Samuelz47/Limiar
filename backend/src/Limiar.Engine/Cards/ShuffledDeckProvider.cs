using Limiar.Engine.Rng;

namespace Limiar.Engine.Cards;

/// <summary>Baralho completo embaralhado com Fisher-Yates a cada mão (01 §2).</summary>
public sealed class ShuffledDeckProvider(IRandomSource rng) : IDeckProvider
{
    public IReadOnlyList<Card> NewDeck()
    {
        var cards = DeckFactory.CreateOrdered();
        for (var i = cards.Length - 1; i > 0; i--)
        {
            var j = rng.NextInt(i + 1);
            (cards[i], cards[j]) = (cards[j], cards[i]);
        }
        return cards;
    }
}
