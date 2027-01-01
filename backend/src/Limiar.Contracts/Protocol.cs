using System.Text.Json.Serialization;

namespace Limiar.Contracts;

/// <summary>Versão do protocolo (docs/03 §3.1, `pv`).</summary>
public static class ProtocolInfo
{
    public const int ProtocolVersion = 1;
}

/// <summary>Valores de `type` do envelope (docs/03 §3.2 e §3.6).</summary>
public static class EventTypes
{
    public const string TableSnapshot = nameof(TableSnapshot);
    public const string SeatChanged = nameof(SeatChanged);
    public const string HandStarted = nameof(HandStarted);
    public const string AntesPosted = nameof(AntesPosted);
    public const string LimitRolled = nameof(LimitRolled);
    public const string CardsDealt = nameof(CardsDealt);
    public const string RevealPhaseStarted = nameof(RevealPhaseStarted);
    public const string PlayerReady = nameof(PlayerReady);
    public const string CardsRevealed = nameof(CardsRevealed);
    public const string TurnStarted = nameof(TurnStarted);
    public const string BetPlaced = nameof(BetPlaced);
    public const string BettingRoundEnded = nameof(BettingRoundEnded);
    public const string PlayerHit = nameof(PlayerHit);
    public const string PlayerStayed = nameof(PlayerStayed);
    public const string HitPhaseEnded = nameof(HitPhaseEnded);
    public const string ShowdownRevealed = nameof(ShowdownRevealed);
    public const string PotsAwarded = nameof(PotsAwarded);
    public const string HandEnded = nameof(HandEnded);
    public const string AfkStrike = nameof(AfkStrike);
    public const string PlayerRemoved = nameof(PlayerRemoved);
    public const string RebuyOffer = nameof(RebuyOffer);
    public const string ServerNotice = nameof(ServerNotice);
    /// <summary>Citado em docs/03 §3.1 (sem payload definido).</summary>
    public const string ClientOutdated = nameof(ClientOutdated);
    /// <summary>Citado em docs/03 §3.1 (sem payload definido).</summary>
    public const string SessionReplaced = nameof(SessionReplaced);
}

/// <summary>Códigos de erro (docs/03 §3.4). O texto da mensagem é sempre genérico (04 A2.3).</summary>
public static class ErrorCodes
{
    public const string NotSeated = "NOT_SEATED";
    public const string AlreadySeated = "ALREADY_SEATED";
    public const string InsufficientBalance = "INSUFFICIENT_BALANCE";
    public const string InvalidBuyIn = "INVALID_BUYIN";
    public const string WrongPhase = "WRONG_PHASE";
    public const string NotYourTurn = "NOT_YOUR_TURN";
    public const string StaleTurn = "STALE_TURN";
    public const string IllegalAction = "ILLEGAL_ACTION";
    public const string InvalidAmount = "INVALID_AMOUNT";
    public const string RateLimited = "RATE_LIMITED";
    public const string ClientOutdated = "CLIENT_OUTDATED";
    public const string EntryNotAllowed = "ENTRY_NOT_ALLOWED";
    public const string StoreAccountRequired = "STORE_ACCOUNT_REQUIRED";
    public const string ChipDebt = "CHIP_DEBT";
    public const string PrivateLossLimit = "PRIVATE_LOSS_LIMIT";
    public const string ServerDraining = "SERVER_DRAINING";

    public static IReadOnlyList<string> All { get; } =
    [
        NotSeated, AlreadySeated, InsufficientBalance, InvalidBuyIn, WrongPhase, NotYourTurn,
        StaleTurn, IllegalAction, InvalidAmount, RateLimited, ClientOutdated,
        EntryNotAllowed, StoreAccountRequired, ChipDebt, PrivateLossLimit, ServerDraining,
    ];
}

/// <summary>Erro de comando (docs/03 §3.3).</summary>
/// <param name="Code">Um de <see cref="ErrorCodes"/>.</param>
/// <param name="Message">Texto genérico por código.</param>
/// <param name="Reason">Um de <see cref="ErrorReasons"/>, quando o código sozinho não diz a verdade; senão não vai no fio.</param>
public sealed record ErrorDto(
    string Code, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

/// <summary>Resposta de todo comando (docs/03 §3.3). Sucesso: Ok + StateVersion; falha: Ok=false + Error.</summary>
public sealed record CommandAck(bool Ok, Guid CommandId, long? StateVersion = null, ErrorDto? Error = null);

/// <summary>Ack de `Resync`/`SyncClock`: carrega o resultado em `payload`.</summary>
public sealed record CommandAck<TPayload>(bool Ok, Guid CommandId, TPayload? Payload, long? StateVersion = null, ErrorDto? Error = null);

/// <summary>Resultado do ack de `SyncClock`.</summary>
public sealed record SyncClockResult(long ServerTime);

/// <summary>Envelope do único método de cliente `Event` (docs/03 §3.2). Tempos em epoch ms UTC.</summary>
public sealed record EventEnvelope<TPayload>(
    string Type, string TableId, Guid? HandId, long StateVersion, long ServerTime, TPayload Payload);
