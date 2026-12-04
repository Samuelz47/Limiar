using Limiar.Engine.Cards;

namespace Limiar.Engine.Events;

/// <summary>
/// Carta comprada (01 §5.3). Fica <b>aberta para todos</b>: sem informação oculta. <c>CardCount</c>
/// inclui as 3 iniciais e as compradas; <c>DeckCount</c> é o que sobrou no baralho.
/// </summary>
public sealed record PlayerHit(int Seat, Card Card, int CardCount, int DeckCount) : DomainEvent;

/// <summary>O assento parou. <c>Auto</c> = estouro de tempo (01 §7). Público.</summary>
public sealed record PlayerStayed(int Seat, bool Auto) : DomainEvent;

/// <summary>Por que a fase de compras terminou (03 §3.6 <c>HitPhaseEnded</c>).</summary>
public enum HitPhaseEndReason
{
    AllStayed,
    DeckEmpty,
}

/// <summary>Fim das compras. No caso <see cref="HitPhaseEndReason.DeckEmpty"/> quem não parou virou <c>Stay</c> (01 §5.5). Público.</summary>
public sealed record HitPhaseEnded(HitPhaseEndReason Reason) : DomainEvent;
