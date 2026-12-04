namespace Limiar.Engine.Hand;

/// <summary>Decisão da fase de compras (01 §5.3): <c>Puxar</c> ou <c>Parar</c>.</summary>
public enum HitDecision
{
    Hit,
    Stay,
}

/// <summary>
/// Intenção do jogador na fase <see cref="HandPhase.HitOrStay"/> (03 §3.4 <c>HitOrStay</c>).
/// <c>TurnId</c> identifica o turno em que o cliente acredita estar; diferente do atual → <see cref="EngineError.StaleTurn"/>.
/// </summary>
public sealed record HitOrStay(int Seat, long TurnId, HitDecision Decision) : EngineCommand;
