using System.Text.Json.Serialization;
using Limiar.Contracts.Public;

namespace Limiar.Contracts.Private;

// Tipos que só existem no payload do dono (04 A2.2). `Private` pode referenciar `Public`; o inverso é proibido
// (teste de arquitetura em Limiar.Contracts.Tests).

/// <summary>
/// Carta do próprio jogador: fechada (`value` + `slot`) ou aberta (`origin`, e `slot` no dono).
/// Nunca é enviada a outro destinatário.
/// </summary>
public sealed record OwnCardDto : CardDtoBase
{
    public required int Value { get; init; }

    public required int Slot { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardOrigin? Origin { get; init; }

    public static OwnCardDto Closed(int value, int slot) => new() { FaceUp = false, Value = value, Slot = slot };

    public static OwnCardDto Open(int value, int slot, CardOrigin origin) =>
        new() { FaceUp = true, Value = value, Slot = slot, Origin = origin };
}

/// <summary>Ações legais (só para o jogador da vez em apostas). Depende só de stacks e apostas (04 A2.3).</summary>
public abstract record LegalDtoBase;

public sealed record BettingLegalDto(
    bool CanCheck, long CallAmount, bool CanFold, long? MinBet, long? MinRaiseTo, long? MaxRaiseTo, long AllInAmount)
    : LegalDtoBase;

public sealed record HitOrStayLegalDto(bool CanHit, bool CanStay) : LegalDtoBase;

/// <summary>Turno com `legal` preenchido (só o jogador da vez) ou `null`. Usado em TurnStarted e no snapshot.</summary>
public sealed record TurnDto(
    int TurnId, int Seat, string Phase, int? BettingRound, long Deadline, LegalDtoBase? Legal);

/// <summary>`TurnStarted` projetado para o jogador da vez (com `legal`).</summary>
public sealed record OwnTurnStartedPayload(
    int TurnId, int Seat, string Phase, int? BettingRound, long Deadline, LegalDtoBase? Legal);

/// <summary>`CardsDealt`: `YourCards` preenchido para o dono; `null` para os demais.</summary>
public sealed record CardsDealtPayload(IReadOnlyList<OwnCardDto>? YourCards, int DeckCount);

public sealed record OwnRevealDto(
    int Seat, int Value, bool Auto,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Slot = null);

/// <summary>`CardsRevealed` projetado para o dono: a entrada dele inclui `slot`.</summary>
public sealed record OwnCardsRevealedPayload(IReadOnlyList<OwnRevealDto> Reveals);

public sealed record RebuyOfferPayload(long Deadline, long Min, long Max, long WalletBalance);

/// <summary>Estado completo projetado para um assento (docs/03 §3.6). Fora de uma mão, os campos de mão são nulos.</summary>
public sealed record TableSnapshotPayload(
    int ProtocolVersion, string Tier, long Ante, string Phase, string? Step, int? ButtonSeat,
    int? HandNumber, int? Limit, int DeckCount, int YourSeat,
    IReadOnlyList<SeatDto> Seats, IReadOnlyList<PotDto> Pots, TurnDto? Turn, long CurrentBet);
