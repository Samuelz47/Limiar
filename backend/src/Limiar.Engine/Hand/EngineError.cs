namespace Limiar.Engine.Hand;

/// <summary>Motivo de rejeição de um comando. Os códigos batem com 03 §3.4.</summary>
public enum EngineError
{
    WrongPhase,
    NotInHand,
    StaleTurn,
    InvalidSlot,
}

public static class EngineErrorCodes
{
    public static string ToCode(this EngineError error) => error switch
    {
        EngineError.WrongPhase => "WRONG_PHASE",
        EngineError.NotInHand => "NOT_SEATED",
        EngineError.StaleTurn => "STALE_TURN",
        EngineError.InvalidSlot => "ILLEGAL_ACTION",
        _ => throw new ArgumentOutOfRangeException(nameof(error), error, null),
    };
}
