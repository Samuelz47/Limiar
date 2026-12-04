namespace Limiar.Engine.Cards;

/// <summary>Entrega o baralho de uma mão. O índice 0 é a próxima carta a ser comprada.</summary>
public interface IDeckProvider
{
    IReadOnlyList<Card> NewDeck();
}
