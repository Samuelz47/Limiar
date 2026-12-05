namespace Limiar.Contracts.Public;

// Payloads de eventos sem dado privado (docs/03 §3.6, destinatário "Mesa"): projetados uma vez e
// enviados ao grupo da mesa. Nenhum tipo aqui referencia `Limiar.Contracts.Private`.

public sealed record SeatChangedPayload(SeatDto Seat);

public sealed record HandStartedPayload(
    int HandNumber, int ButtonSeat, int FirstToActSeat, long Ante, IReadOnlyList<int> Participants, int DeckCount);

public sealed record AntePostedDto(int Seat, long Amount, bool AllIn);

public sealed record AntesPostedPayload(IReadOnlyList<AntePostedDto> Posted, IReadOnlyList<PotDto> Pots);

public sealed record LimitRolledPayload(int Limit);

public sealed record RevealPhaseStartedPayload(long Deadline);

/// <summary>Já escolheu; NÃO diz qual carta (04 A2.1).</summary>
public sealed record PlayerReadyPayload(int Seat);

public sealed record RevealDto(int Seat, int Value, bool Auto);

public sealed record CardsRevealedPayload(IReadOnlyList<RevealDto> Reveals);

/// <summary>`TurnStarted` para quem não é o jogador da vez: `legal` sempre `null` (04 A2.1).</summary>
public sealed record TurnStartedPayload(
    int TurnId, int Seat, string Phase, int? BettingRound, long Deadline,
    NoLegal? Legal = null);

public sealed record BetPlacedPayload(
    int Seat, BetAction Action, long ChipsAdded, long RoundContrib, long Stack, long CurrentBet, long PotTotal, bool Auto);

public sealed record UncalledReturnedDto(int Seat, long Amount);

public sealed record BettingRoundEndedPayload(
    int Round, IReadOnlyList<UncalledReturnedDto> UncalledReturned, IReadOnlyList<PotDto> Pots);

public sealed record PlayerHitPayload(int Seat, PublicCardDto Card, int CardCount, int DeckCount);

public sealed record PlayerStayedPayload(int Seat, bool Auto);

public sealed record HitPhaseEndedPayload(HitPhaseEndReason Reason);

/// <summary>Mão de quem chegou ao showdown; `total`/`busted`/`rank` só existem aqui (04 A2.3).</summary>
public sealed record ShowdownHandDto(
    int Seat, IReadOnlyList<PublicCardDto> Cards, int Total, bool Busted, int CardCount, int Rank);

public sealed record ShowdownRevealedPayload(int Limit, IReadOnlyList<ShowdownHandDto> Hands);

public sealed record PotWinnerDto(int Seat, long Amount);

public sealed record PotAwardDto(
    int Index, long Amount, IReadOnlyList<int> EligibleSeats, IReadOnlyList<PotWinnerDto> Winners);

public sealed record StackDto(int Seat, long Stack);

/// <summary>Com `ByForfeit = true`, nenhuma carta fechada é revelada.</summary>
public sealed record PotsAwardedPayload(bool ByForfeit, IReadOnlyList<PotAwardDto> Pots, IReadOnlyList<StackDto> Stacks);

public sealed record HandEndedPayload(long NextHandAt);

public sealed record AfkStrikePayload(int Seat, int Strikes);

public sealed record PlayerRemovedPayload(int Seat, RemovalReason Reason);

public sealed record ServerNoticePayload(string Code, string Message);

/// <summary>`Event{type:"ClientOutdated"}` (docs/03 §3.1). Payload não especificado: vazio.</summary>
public sealed record ClientOutdatedPayload;

/// <summary>`SessionReplaced` (docs/03 §3.1). Payload não especificado: vazio.</summary>
public sealed record SessionReplacedPayload;
