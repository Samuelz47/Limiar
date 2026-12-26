using System.Collections.Immutable;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;
using Limiar.Engine.Cards;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;
using WireOrigin = Limiar.Contracts.CardOrigin;
using WireStatus = Limiar.Contracts.SeatStatus;

namespace Limiar.Server.Projections;

/// <summary>
/// Regra única de carta e assento do servidor (04 A2.2). As cartas vêm de <see cref="SeatViewProjector"/> (a mesma
/// visão filtrada dos bots, BOT-04) e cada forma vira o DTO do contrato de mesmo nível de visibilidade:
/// <see cref="HiddenCard"/> → <see cref="HiddenCardDto"/> (sem valor nem slot), <see cref="OwnClosedCard"/> e carta
/// aberta com slot (só existem na visão do dono) → <see cref="OwnCardDto"/>, carta aberta sem slot →
/// <see cref="PublicCardDto"/>.
/// </summary>
internal static class SeatProjection
{
    /// <summary>
    /// Assento como o observador <paramref name="viewerSeat"/> o vê (snapshot: <c>isYou</c> e <c>cards</c>).
    /// </summary>
    public static SeatDto Personal(string tableId, TableState state, int seat, int viewerSeat, IPlayerDirectory players) =>
        Project(tableId, state, seat, viewerSeat, personal: true, players);

    /// <summary>
    /// Assento para o grupo (<c>SeatChanged</c>): sem <c>isYou</c> e sem <c>cards</c>. O mesmo frame vai para todos,
    /// inclusive o dono, então nada nele pode ser pessoal; as cartas só chegam por <c>CardsDealt</c>,
    /// <c>CardsRevealed</c>, <c>PlayerHit</c>, <c>ShowdownRevealed</c> e pelo snapshot, e um evento de grupo nunca
    /// sobrescreve a carta fechada que o dono conhece.
    /// </summary>
    public static SeatDto Public(string tableId, TableState state, int seat, IPlayerDirectory players) =>
        Project(tableId, state, seat, viewerSeat: null, personal: false, players);

    private static SeatDto Project(
        string tableId, TableState state, int seat, int? viewerSeat, bool personal, IPlayerDirectory players)
    {
        if (state.Seats[seat] is not { } s)
            return new SeatDto(seat, WireStatus.Empty);

        var profile = players.Describe(tableId, s.PlayerId);
        var player = state.Hand is { } hand && hand.Players.TryGetValue(seat, out var p) ? p : null;
        var live = state.Phase == TablePhase.InHand && player is not null;

        return new SeatDto(
            Seat: seat,
            Status: Status(s, player),
            PlayerId: profile.PublicId,
            DisplayName: profile.DisplayName,
            AvatarSku: profile.AvatarSku,
            CardBackSku: profile.CardBackSku,
            Stack: live ? player!.Stack : s.Stack,
            RoundContrib: live ? player!.RoundContrib : 0,
            HandContrib: live ? player!.HandContrib : 0,
            AfkStrikes: s.AfkStrikes,
            IsYou: personal ? viewerSeat == seat : null,
            Cards: personal ? Cards(state.Hand, seat, viewerSeat) : null);
    }

    /// <summary>03 §3.5 <c>status</c>: entre mãos vem do assento; na mão, do estado da mão.</summary>
    public static WireStatus Status(SeatState seat, PlayerHand? player) => seat.Status switch
    {
        SeatStatus.Waiting => WireStatus.Waiting,
        SeatStatus.SittingOut => WireStatus.SittingOut,
        // Leaving = já removido (PlayerRemoved enviado), assento só fica livre no cleanup: aparece como desistente.
        SeatStatus.Leaving when player is null => WireStatus.Folded,
        _ when player is null => WireStatus.Active,
        _ => Status(player.Status),
    };

    public static WireStatus Status(PlayerStatus status) => status switch
    {
        PlayerStatus.Folded => WireStatus.Folded,
        PlayerStatus.AllIn => WireStatus.AllIn,
        PlayerStatus.Stayed => WireStatus.Stayed,
        PlayerStatus.Active => WireStatus.Active,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>Cartas do assento na visão de <paramref name="viewerSeat"/> (vazio fora da mão).</summary>
    public static IReadOnlyList<CardDtoBase> Cards(HandState? hand, int seat, int? viewerSeat)
    {
        if (hand is null || !hand.Players.ContainsKey(seat))
            return [];
        var view = SeatViewProjector.Project(hand, viewerSeat).Player(seat)!;
        return [.. view.Cards.Select(ToDto)];
    }

    public static CardDtoBase ToDto(SeatCard card) => card switch
    {
        HiddenCard => HiddenCardDto.Instance,
        OwnClosedCard own => OwnCardDto.Closed(own.Card.Value, own.Slot),
        OpenCard { Slot: { } slot } own => OwnCardDto.Open(own.Card.Value, slot, Origin(own.Origin)),
        OpenCard open => PublicCardDto.Open(open.Card.Value, Origin(open.Origin)),
        _ => throw new ArgumentOutOfRangeException(nameof(card), card.GetType().Name, "Forma de carta desconhecida."),
    };

    /// <summary>Carta aberta para todos (compra ou showdown): nunca carrega slot.</summary>
    public static PublicCardDto Open(Card card, WireOrigin origin) => PublicCardDto.Open(card.Value, origin);

    public static WireOrigin Origin(CardOrigin origin) => origin switch
    {
        CardOrigin.Reveal => WireOrigin.Reveal,
        CardOrigin.Hit => WireOrigin.Hit,
        CardOrigin.Showdown => WireOrigin.Showdown,
        _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, null),
    };

    /// <summary>
    /// Cartas de quem chegou ao showdown, na ordem da visão dos outros (04 A2.1): fechadas (agora abertas) →
    /// revelada → compradas, sem slot, para a posição não dizer qual slot foi escolhido.
    /// </summary>
    public static ImmutableArray<PublicCardDto> ShowdownCards(ShowdownHand hand)
    {
        var cards = ImmutableArray.CreateBuilder<PublicCardDto>(hand.Initial.Length + hand.Hits.Length);
        for (var slot = 0; slot < hand.Initial.Length; slot++)
            if (slot != hand.RevealedSlot)
                cards.Add(Open(hand.Initial[slot], WireOrigin.Showdown));
        cards.Add(Open(hand.Initial[hand.RevealedSlot], WireOrigin.Reveal));
        foreach (var hit in hand.Hits)
            cards.Add(Open(hit, WireOrigin.Hit));
        return cards.MoveToImmutable();
    }
}
