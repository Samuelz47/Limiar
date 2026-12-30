namespace Limiar.Contracts.Commands;

// Cliente → Servidor (docs/03 §3.3). `CommandId` é UUID v4, idempotente por 60 s.
// Só intenções: o cliente nunca calcula resultado (AGENTS.md §4, regra 1).

public sealed record JoinMatchmakingCommand(Guid CommandId, string Tier, long BuyIn);

public sealed record CancelMatchmakingCommand(Guid CommandId);

public sealed record LeaveTableCommand(Guid CommandId, string TableId);

public sealed record SetLeaveAfterHandCommand(Guid CommandId, string TableId, Guid HandId, bool Enabled);

public sealed record LeaveSettledHandCommand(Guid CommandId, string TableId, Guid HandId);

public sealed record ChooseRevealCommand(Guid CommandId, string TableId, Guid HandId, int Slot);

/// <param name="Amount">`bet`/`raise`: total da aposta do jogador na rodada. Omitido nas demais ações.</param>
public sealed record PlaceBetCommand(
    Guid CommandId, string TableId, Guid HandId, int TurnId, BetAction Action,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    long? Amount = null);

public sealed record HitOrStayCommand(Guid CommandId, string TableId, Guid HandId, int TurnId, HitDecision Decision);

public sealed record RebuyCommand(Guid CommandId, string TableId, long Amount);

public sealed record ResyncCommand(string TableId);

public sealed record SyncClockCommand(long ClientTime);
