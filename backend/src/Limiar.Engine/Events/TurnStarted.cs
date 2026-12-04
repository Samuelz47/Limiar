using Limiar.Engine.Hand;

namespace Limiar.Engine.Events;

/// <summary>
/// Um assento passou a ter a vez (03 §3.6 <c>TurnStarted</c>). <c>TurnId</c> é o que o
/// <c>TableActor</c> usa para agendar e validar <see cref="TurnTimeout"/>; <c>DeadlineMs</c> é epoch ms UTC.
/// Os <c>legal</c> do contrato são calculados pela projeção, não pelo motor. Público.
/// </summary>
public sealed record TurnStarted(long TurnId, int Seat, HandPhase Phase, int? BettingRound, long DeadlineMs) : DomainEvent;
