namespace Limiar.Engine.Betting;

/// <summary>Ação de aposta (01 §5.2). Os códigos de protocolo (03 §3.3) vêm de <see cref="BetActionCodes.ToCode"/>.</summary>
public enum BetAction
{
    Check,
    Call,
    Bet,
    Raise,
    AllIn,
    Fold,
}

public static class BetActionCodes
{
    public static string ToCode(this BetAction action) => action switch
    {
        BetAction.Check => "check",
        BetAction.Call => "call",
        BetAction.Bet => "bet",
        BetAction.Raise => "raise",
        BetAction.AllIn => "allIn",
        BetAction.Fold => "fold",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };
}
