using System.Collections.Immutable;
using Limiar.Engine.Cards;

namespace Limiar.Engine.Hand;

/// <summary>
/// Estado de um assento dentro da mão (03 §2.3). Imutável.
/// <c>ChosenSlot</c> é a escolha pendente durante <see cref="HandPhase.ChoosingReveal"/>;
/// <c>RevealedSlot</c> só é preenchido na revelação simultânea.
/// </summary>
public sealed record PlayerHand(
    int Seat,
    long Stack,
    ImmutableArray<Card> Initial,
    int? ChosenSlot,
    int? RevealedSlot,
    bool RevealAuto,
    ImmutableArray<Card> Hits,
    bool Folded,
    bool Stayed,
    bool AllIn,
    long HandContrib,
    long RoundContrib);

/// <summary>
/// Estado completo e imutável de uma mão (03 §2.3). <c>Deck</c> é o restante (índice 0 = topo).
/// <c>ActionOrder</c> começa no primeiro a agir e segue no sentido horário (01 §4).
/// Campos de apostas (<c>BettingState</c>) e potes entram com M1-T4 e M1-T6.
/// </summary>
public sealed record HandState(
    Guid HandId,
    long HandNumber,
    long Ante,
    int ButtonSeat,
    int Limit,
    ImmutableArray<Card> Deck,
    ImmutableArray<int> ActionOrder,
    ImmutableDictionary<int, PlayerHand> Players,
    HandPhase Phase,
    int? BettingRound,
    int? ToActSeat,
    long TurnId,
    long TurnDeadlineMs)
{
    public int FirstToActSeat => ActionOrder[0];

    /// <summary>Jogadores na ordem de ação.</summary>
    public IEnumerable<PlayerHand> PlayersInOrder => ActionOrder.Select(s => Players[s]);

    /// <summary>Σ stacks + Σ contribuições da mão (base do invariante de conservação, regra de ouro 6).</summary>
    public long TotalChips => Players.Values.Sum(p => p.Stack + p.HandContrib);
}
