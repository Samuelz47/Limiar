using System.Text.Json.Serialization;

namespace Limiar.Contracts.Public;

// Payloads de eventos sem dado privado (docs/03 §3.6, destinatário "Mesa"): projetados uma vez e
// enviados ao grupo da mesa. Nenhum tipo aqui referencia `Limiar.Contracts.Private`.

/// <param name="Seat">Estado público do assento no fim do lote.</param>
/// <param name="HandCleared">
/// `true` só no `HandCleanup` (P-29): a mão acabou de sair da mesa. Nos outros casos o campo não vai no fio.
/// </param>
public sealed record SeatChangedPayload(
    SeatDto Seat,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HandCleared = null);

public sealed record HandStartedPayload(
    int HandNumber, int ButtonSeat, int FirstToActSeat, long Ante, IReadOnlyList<int> Participants, int DeckCount);

// Campos novos entram como opcionais no schema (D-228): o servidor sempre os manda, mas o app antigo não os conhece.

/// <summary>Fichas e situação finais de um assento depois do evento (P-28): o cliente só copia.</summary>
public sealed record SeatChipsDto(int Seat, long Stack, long HandContrib, SeatStatus Status);

/// <summary>`Stack`, `HandContrib` e `Status` são os valores depois do ante (P-28).</summary>
public sealed record AntePostedDto(
    int Seat, long Amount, bool AllIn, long? Stack = null, long? HandContrib = null, SeatStatus? Status = null);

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

/// <summary>`HandContrib` e `Status` são os valores depois da ação (P-28).</summary>
public sealed record BetPlacedPayload(
    int Seat, BetAction Action, long ChipsAdded, long RoundContrib, long Stack, long CurrentBet, long PotTotal, bool Auto,
    long? HandContrib = null, SeatStatus? Status = null);

public sealed record UncalledReturnedDto(int Seat, long Amount);

/// <summary>`Seats`: todos os assentos da mão, já com a aposta não paga devolvida (P-28).</summary>
public sealed record BettingRoundEndedPayload(
    int Round, IReadOnlyList<UncalledReturnedDto> UncalledReturned, IReadOnlyList<PotDto> Pots,
    IReadOnlyList<SeatChipsDto>? Seats = null);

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

/// <summary>Valores públicos da liquidação, sem cartas, totais de mão ou identificação pessoal (D-305).</summary>
public sealed record HandResultDto(int Seat, long Contributed, long Received, long Net, long StackBeforePayout, string Outcome);

/// <summary>Com `ByForfeit = true`, nenhuma carta fechada é revelada.</summary>
public sealed record PotsAwardedPayload(
    bool ByForfeit, IReadOnlyList<PotAwardDto> Pots, IReadOnlyList<StackDto> Stacks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<HandResultDto>? Results = null);

/// <summary>`PayoutAt`: a partir deste instante a fase é `Payout` (P-30); por W.O., o próprio fim da mão.</summary>
public sealed record HandEndedPayload(long NextHandAt, long? PayoutAt = null);

public sealed record AfkStrikePayload(int Seat, int Strikes);

public sealed record PlayerRemovedPayload(int Seat, RemovalReason Reason);

public sealed record ServerNoticePayload(string Code, string Message);

/// <summary>`Event{type:"ClientOutdated"}` (docs/03 §3.1). Payload não especificado: vazio.</summary>
public sealed record ClientOutdatedPayload;

/// <summary>`SessionReplaced` (docs/03 §3.1). Payload não especificado: vazio.</summary>
public sealed record SessionReplacedPayload;
