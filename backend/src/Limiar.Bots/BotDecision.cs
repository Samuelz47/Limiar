using Limiar.Engine.Betting;
using Limiar.Engine.Hand;

namespace Limiar.Bots;

/// <summary>
/// Saída de <see cref="BotPolicy.Decide"/>: a intenção a enviar pela mesma validação dos humanos
/// (<see cref="ChooseReveal"/>, <see cref="HitOrStay"/> ou <see cref="Engine.Betting.PlaceBet"/>).
/// <see cref="IsFallback"/> = a ação calculada era ilegal e foi trocada pela ação de timeout
/// (01 §9.3, <c>BOT_FALLBACK</c>): é bug a investigar e conta em <c>botFallbacks</c> do simulador (INV-10).
/// </summary>
public sealed record BotDecision(EngineCommand Command, bool IsFallback = false, string? FallbackReason = null)
{
    /// <summary>
    /// Só a fase (<c>betting</c>, <c>reveal</c> ou <c>hit</c>), para log em nível Warning ou acima.
    /// <see cref="FallbackReason"/> leva a ação e o valor que o bot pretendia, que derivam das cartas
    /// fechadas dele (SEC-P09-03): só em Debug.
    /// </summary>
    public string FallbackCode => Command switch
    {
        PlaceBet => "betting",
        ChooseReveal => "reveal",
        HitOrStay => "hit",
        _ => "unknown",
    };
}
