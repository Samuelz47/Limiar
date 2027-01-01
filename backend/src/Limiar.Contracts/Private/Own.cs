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

/// <summary>
/// <c>Legal</c> de Betting (03 §3.5, D-024). Todos os campos estão sempre presentes no fio; <c>null</c> = "essa ação
/// não está disponível agora" e nunca é trocado por <c>0</c>. <paramref name="AllInAmount"/> é <c>null</c> quando a
/// ação foi fechada por all-in incompleto (BET-05) e o stack passa do valor a pagar. <paramref name="HalfPotTo"/> e
/// <paramref name="PotTo"/> (P-40, 01 §5.2.1) são <c>null</c> juntos, quando <paramref name="MaxRaiseTo"/> é <c>null</c>.
/// </summary>
public sealed record BettingLegalDto(
    bool CanCheck, long CallAmount, bool CanFold, long? MinBet, long? MinRaiseTo, long? MaxRaiseTo, long? AllInAmount,
    long? HalfPotTo = null, long? PotTo = null)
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

/// <summary>
/// Escolha da carta a revelar do <b>próprio destinatário</b> (03 §3.6 <c>reveal.yourChoice</c>, D-024).
/// <c>{ "slot": null }</c> = participa e ainda não escolheu; <c>{ "slot": n }</c> = escolha atual (pode trocar até o
/// prazo). Fica em <c>Private</c> porque "qual slot foi escolhido" só é visível ao dono (04 A2.1).
/// </summary>
public sealed record RevealChoiceDto(int? Slot);

/// <summary>
/// Janela de escolha da carta revelada no snapshot (03 §3.6 <c>reveal</c>, D-024, PROJ-07). Só existe com
/// <c>phase: "Dealing"</c> + <c>step: "ChoosingReveal"</c>. <c>Deadline</c> e <c>ReadySeats</c> são públicos (o mesmo
/// que <c>RevealPhaseStarted</c>/<c>PlayerReady</c>); <c>YourChoice</c> é só do destinatário (<c>null</c> se ele não
/// participa da mão ou já saiu dela). Por carregar <see cref="RevealChoiceDto"/>, o tipo inteiro é privado.
/// </summary>
public sealed record RevealWindowDto(long Deadline, IReadOnlyList<int> ReadySeats, RevealChoiceDto? YourChoice);

/// <summary>
/// Estado completo projetado para um assento (docs/03 §3.6). Fora de uma mão, os campos de mão são nulos.
/// <c>Reveal</c> só é preenchido em <c>Dealing.ChoosingReveal</c>; nas outras fases sai como <c>null</c>.
/// <c>Ending</c> só é preenchido com a mão liquidada (<c>Showdown</c> ou <c>Payout</c>).
/// </summary>
public sealed record TableSnapshotPayload(
    int ProtocolVersion, string Tier, long Ante, string Phase, string? Step, int? ButtonSeat,
    int? HandNumber, int? Limit, int DeckCount, int YourSeat,
    IReadOnlyList<SeatDto> Seats, IReadOnlyList<PotDto> Pots, TurnDto? Turn, RevealWindowDto? Reveal, long CurrentBet,
    HandEndingDto? Ending = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<HandResultDto>? Results = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? LeaveAfterHand = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PrivateTable = null);
