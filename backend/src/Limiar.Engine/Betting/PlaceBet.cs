using Limiar.Engine.Hand;

namespace Limiar.Engine.Betting;

/// <summary>
/// Intenção do jogador numa rodada de apostas (03 §3.3 <c>PlaceBet</c>). <c>Amount</c> só existe em
/// <see cref="BetAction.Bet"/> e <see cref="BetAction.Raise"/> e é o valor <b>total</b> do jogador na
/// rodada ("aumentar para"); nas demais ações deve ser <c>null</c> (o motor calcula).
/// </summary>
public sealed record PlaceBet(int Seat, long TurnId, BetAction Action, long? Amount = null) : EngineCommand;
