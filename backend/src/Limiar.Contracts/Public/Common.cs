using System.Text.Json.Serialization;

namespace Limiar.Contracts.Public;

/// <summary>Assento (docs/03 §3.5). Assento vazio traz só `seat` e `status`.</summary>
/// <remarks>
/// `Cards` é a união de <see cref="HiddenCardDto"/>/<see cref="PublicCardDto"/> e, no snapshot do próprio
/// jogador, <c>Private.OwnCardDto</c>. O Projector (04 A2.2) é a única fábrica autorizada.
/// </remarks>
public sealed record SeatDto(
    int Seat,
    SeatStatus Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PlayerId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DisplayName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AvatarSku = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CardBackSku = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Stack = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? RoundContrib = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? HandContrib = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AfkStrikes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsYou = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CardDtoBase>? Cards = null);

public sealed record PotDto(int Index, long Amount, IReadOnlyList<int> EligibleSeats);

/// <summary>
/// Horários da mão liquidada no snapshot (<c>ending</c>, 03 §3.6, P-710): os mesmos valores do <c>HandEnded</c>. Só
/// horários: nada aqui fala de cartas, fichas ou resultado.
/// </summary>
public sealed record HandEndingDto(long PayoutAt, long NextHandAt);

/// <summary>
/// Tipo do campo `legal` de eventos públicos: o valor é sempre `null` (só o jogador da vez recebe `legal`,
/// 04 A2.1). Existe para o schema dizer `null` sem que `Public` referencie `Private`.
/// </summary>
public sealed class NoLegal
{
    private NoLegal() { }
}
