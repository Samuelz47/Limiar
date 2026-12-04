using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Events;

/// <summary>
/// Início de um turno (03 §3.6 <c>TurnStarted</c>). Vai para a mesa toda; <c>Legal</c> só é entregue ao
/// jogador da vez (os demais recebem <c>null</c>). <c>Legal</c> depende só de fichas, nunca de cartas.
/// </summary>
public sealed record TurnStarted(
    long TurnId, int Seat, HandPhase Phase, int? BettingRound, long DeadlineMs, LegalActions? Legal) : DomainEvent;

/// <summary>
/// Ação de aposta aplicada (03 §3.6 <c>BetPlaced</c>). Público. <c>PotTotal</c> = Σ <c>handContrib</c>
/// (antes + apostas, inclusive a rodada em curso). <c>Auto</c> = ação de timeout (01 §7).
/// </summary>
public sealed record BetPlaced(
    int Seat, BetAction Action, long ChipsAdded, long RoundContrib, long Stack, long CurrentBet, long PotTotal,
    bool Auto) : DomainEvent;

/// <summary>
/// Fim da rodada de apostas (03 §3.6 <c>BettingRoundEnded</c>). Público. <c>UncalledReturned</c> é a aposta
/// não paga devolvida antes do <c>BuildPots</c>; <c>Skipped</c> = rodada pulada (≤ 1 jogador com fichas).
/// </summary>
public sealed record BettingRoundEnded(
    int Round, ImmutableArray<SeatAmount> UncalledReturned, ImmutableArray<Pot> Pots, bool Skipped) : DomainEvent;
