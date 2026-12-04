namespace Limiar.Engine.Hand;

/// <summary>Constantes de regra (01 §4, §5, §7).</summary>
public static class HandRules
{
    public const int SeatCount = 6;
    public const int MinPlayers = 4;
    public const int MaxPlayers = 6;
    public const int InitialCards = 3;
    /// <summary>Timeout de turno e da janela de revelação (03 §2.2; D-005).</summary>
    public const long TurnTimeoutMs = 10_000;
}
