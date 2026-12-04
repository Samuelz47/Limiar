using System.Collections.Immutable;

namespace Limiar.Engine.Betting;

/// <summary>
/// Estado da rodada de apostas em curso (01 §5.2). <c>CurrentBet</c> começa em 0 (o ante não conta);
/// <c>MinRaiseIncrement</c> começa no ante (D-007) e só muda com aposta ou aumento completo.
/// <c>Acted</c> = assentos que já agiram desde o último aumento completo: quem está nele e ainda deve
/// fichas só pode pagar ou desistir (all-in incompleto não reabre a ação).
/// </summary>
public sealed record BettingState(long CurrentBet, long MinRaiseIncrement, ImmutableSortedSet<int> Acted);
