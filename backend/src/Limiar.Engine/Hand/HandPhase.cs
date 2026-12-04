namespace Limiar.Engine.Hand;

/// <summary>
/// Fase da mão (03 §2.1). <c>Dealing</c> (antes → limite → distribuição) é executado inteiro em
/// <see cref="HandEngine.Start"/>; a primeira fase observável é <see cref="ChoosingReveal"/>.
/// </summary>
public enum HandPhase
{
    ChoosingReveal,
    /// <summary>Rodada de apostas; o número da rodada está em <see cref="HandState.BettingRound"/>. Implementada em M1-T4.</summary>
    Betting,
    HitOrStay,
    Showdown,
    Payout,
    Complete,
}
