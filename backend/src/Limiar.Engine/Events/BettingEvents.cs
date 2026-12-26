using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Events;

/// <summary>
/// Ação de aposta aplicada (03 §3.6 <c>BetPlaced</c>). Público. <c>PotTotal</c> = Σ <c>handContrib</c>
/// (antes + apostas, inclusive a rodada em curso). <c>Auto</c> = ação de timeout (01 §7).
/// </summary>
public sealed record BetPlaced(
    int Seat, BetAction Action, long ChipsAdded, long RoundContrib, long Stack, long CurrentBet, long PotTotal,
    bool Auto) : DomainEvent
{
    /// <summary><c>handContrib</c> do assento depois da ação (P-28).</summary>
    public long HandContrib { get; init; }

    /// <summary>Situação do assento depois da ação e antes do fim da rodada, que pode vir no mesmo lote (P-28).</summary>
    public PlayerStatus Status { get; init; }
}

/// <summary>
/// Fim da rodada de apostas (03 §3.6 <c>BettingRoundEnded</c>). Público. <c>UncalledReturned</c> é a aposta
/// não paga devolvida antes do <c>BuildPots</c>; <c>Skipped</c> = rodada pulada (≤ 1 jogador com fichas).
/// </summary>
public sealed record BettingRoundEnded(
    int Round, ImmutableArray<SeatAmount> UncalledReturned, ImmutableArray<Pot> Pots, bool Skipped) : DomainEvent
{
    /// <summary>
    /// Fichas e situação de todos os assentos da mão, na ordem de ação, já com a aposta não paga devolvida (P-28).
    /// </summary>
    public ImmutableArray<SeatChips> Seats { get; init; } = [];
}
