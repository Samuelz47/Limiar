using Limiar.Engine.Hand;

namespace Limiar.Bots;

/// <summary>
/// Saída de <see cref="BotPolicy.Decide"/>: a intenção a enviar pela mesma validação dos humanos
/// (<see cref="ChooseReveal"/>, <see cref="HitOrStay"/> ou <see cref="Engine.Betting.PlaceBet"/>).
/// <see cref="IsFallback"/> = a ação calculada era ilegal e foi trocada pela ação de timeout
/// (01 §9.3, <c>BOT_FALLBACK</c>): é bug a investigar e conta em <c>botFallbacks</c> do simulador (INV-10).
/// </summary>
public sealed record BotDecision(EngineCommand Command, bool IsFallback = false, string? FallbackReason = null);
