using Limiar.Engine.Hand;

namespace Limiar.Engine.Betting;

/// <summary>
/// Ações legais do jogador da vez (03 §3.5 <c>Legal</c>). Depende só de fichas e apostas, nunca de cartas
/// (PROJ-05). Valores de <c>MinBet</c>, <c>MinRaiseTo</c> e <c>MaxRaiseTo</c> são totais da rodada
/// ("aumentar para"); <c>CallAmount</c> e <c>AllInAmount</c> são fichas que saem do stack.
/// </summary>
/// <param name="CanCheck"><c>toCall == 0</c>.</param>
/// <param name="CallAmount"><c>min(toCall, stack)</c>; 0 = não há o que pagar.</param>
/// <param name="CanFold"><c>toCall &gt; 0</c> (D-006: fold proibido quando check é possível).</param>
/// <param name="MinBet">Ante, se ninguém apostou e o stack cobre o ante; senão <c>null</c>.</param>
/// <param name="MinRaiseTo"><c>currentBet + minRaiseIncrement</c>, se a ação está aberta para o jogador e o stack cobre; senão <c>null</c>.</param>
/// <param name="MaxRaiseTo"><c>roundContrib + stack</c>, quando Bet ou Raise é possível; senão <c>null</c>.</param>
/// <param name="AllInAmount">Stack, quando all-in é permitido; <c>null</c> se a ação foi fechada por all-in incompleto e o stack passa do valor a pagar.</param>
public sealed record LegalActions(
    bool CanCheck,
    long CallAmount,
    bool CanFold,
    long? MinBet,
    long? MinRaiseTo,
    long? MaxRaiseTo,
    long? AllInAmount);

/// <summary>Alvos dos atalhos de aposta (01 §5.2.1): total da aposta do jogador na rodada.</summary>
public sealed record PotShortcuts(long HalfPotTo, long PotTo);

/// <summary>Regras de legalidade da rodada de apostas (01 §5.2).</summary>
public static class BettingRules
{
    /// <summary>
    /// Ações legais de <paramref name="seat"/>. <c>null</c> se a mão não está em apostas ou não é a vez dele.
    /// </summary>
    public static LegalActions? Legal(HandState state, int seat)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Phase != HandPhase.Betting || state.Betting is not { } b || state.ToActSeat != seat)
            return null;

        var p = state.Players[seat];
        var toCall = Math.Max(0, b.CurrentBet - p.RoundContrib);
        var open = !b.Acted.Contains(seat); // all-in incompleto não reabre para quem já agiu
        var maxTo = p.RoundContrib + p.Stack;

        long? minBet = b.CurrentBet == 0 && p.Stack >= state.Ante ? state.Ante : null;
        var raiseTo = b.CurrentBet + b.MinRaiseIncrement;
        long? minRaiseTo = b.CurrentBet > 0 && open && maxTo >= raiseTo ? raiseTo : null;

        return new LegalActions(
            CanCheck: toCall == 0,
            CallAmount: Math.Min(toCall, p.Stack),
            CanFold: toCall > 0,
            MinBet: minBet,
            MinRaiseTo: minRaiseTo,
            MaxRaiseTo: minBet is null && minRaiseTo is null ? null : maxTo,
            AllInAmount: open || p.Stack <= toCall ? p.Stack : null);
    }

    /// <summary>
    /// Alvos dos atalhos ½ POTE e POTE (01 §5.2.1), como total da aposta na rodada. <c>null</c> se <paramref name="seat"/> não
    /// pode apostar nem aumentar com valor; senão, sempre um <c>amount</c> legal de Bet/Raise.
    /// </summary>
    public static PotShortcuts? Shortcuts(HandState state, int seat)
    {
        if (Legal(state, seat) is not { MaxRaiseTo: { } max } legal)
            return null;

        var min = (legal.MinBet ?? legal.MinRaiseTo)!.Value;
        var currentBet = state.Betting!.CurrentBet;
        // MaxRaiseTo existe, então o stack cobre a aposta atual: CallAmount é o toCall inteiro.
        var potAfterCall = state.Players.Values.Sum(p => p.HandContrib) + legal.CallAmount;
        return new PotShortcuts(
            HalfPotTo: Math.Clamp(currentBet + potAfterCall / 2, min, max),
            PotTo: Math.Clamp(currentBet + potAfterCall, min, max));
    }
}
