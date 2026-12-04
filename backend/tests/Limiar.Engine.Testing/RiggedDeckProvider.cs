using Limiar.Engine.Cards;

namespace Limiar.Engine.Testing;

/// <summary>Baralho "armado": devolve exatamente as cartas dadas, na ordem de compra.</summary>
public sealed class RiggedDeckProvider(params sbyte[] values) : IDeckProvider
{
    public IReadOnlyList<Card> NewDeck() => values.Select(v => new Card(v)).ToArray();
}
