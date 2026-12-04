using System.Collections.Immutable;
using Limiar.Engine.Hand;

namespace Limiar.Engine.Projection;

/// <summary>
/// Filtro de visibilidade por assento (04 A2.1), aplicado sobre o estado. Função pura: não altera
/// a <see cref="HandState"/> e o mesmo input dá sempre o mesmo output. É a <b>única</b> regra de
/// carta do engine; o <c>Projector</c> do servidor (M2-T4) deve reutilizá-la, não reimplementá-la.
/// </summary>
public static class SeatViewProjector
{
    /// <summary>Projeta a mão para <paramref name="viewerSeat"/> (0..5), ou a visão pública se <c>null</c>.</summary>
    public static SeatView Project(HandState state, int? viewerSeat)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (viewerSeat is < 0 or >= HandRules.SeatCount)
            throw new ArgumentOutOfRangeException(nameof(viewerSeat), viewerSeat, "Assento fora de 0..5.");

        var showdown = ReachedShowdown(state);
        var players = state.ActionOrder
            .Select(seat => ProjectPlayer(state.Players[seat], state.Phase, viewerSeat, showdown))
            .ToImmutableArray();

        return new SeatView(
            HandId: state.HandId,
            HandNumber: state.HandNumber,
            ViewerSeat: viewerSeat,
            Phase: state.Phase,
            BettingRound: state.BettingRound,
            Ante: state.Ante,
            ButtonSeat: state.ButtonSeat,
            FirstToActSeat: state.FirstToActSeat,
            Limit: state.Limit,
            DeckCount: state.Deck.Length,
            ActionOrder: state.ActionOrder,
            Players: players,
            ToActSeat: state.ToActSeat,
            TurnId: state.TurnId,
            TurnDeadlineMs: state.TurnDeadlineMs);
    }

    /// <summary>
    /// A mão chegou ao showdown: fase Showdown ou posterior com ≥ 2 não desistentes. Com 1 só, a mão
    /// acabou por W.O. e nenhuma carta fechada é revelada (01 §5 atalhos, D-010; PROJ-03).
    /// </summary>
    internal static bool ReachedShowdown(HandState state) =>
        state.Phase is HandPhase.Showdown or HandPhase.Payout or HandPhase.Complete
        && state.Players.Values.Count(p => !p.Folded) >= 2;

    private static PlayerView ProjectPlayer(PlayerHand p, HandPhase phase, int? viewerSeat, bool showdown)
    {
        var isYou = viewerSeat == p.Seat;
        var revealed = p.RevealedSlot is not null;
        // Desistente nunca mostra as fechadas, nem no showdown (04 A2.1).
        var closedOpen = showdown && !p.Folded;

        return new PlayerView(
            Seat: p.Seat,
            IsYou: isYou,
            Stack: p.Stack,
            HandContrib: p.HandContrib,
            RoundContrib: p.RoundContrib,
            Folded: p.Folded,
            AllIn: p.AllIn,
            Stayed: p.Stayed,
            HasChosenReveal: revealed || p.ChosenSlot is not null,
            // Escolha pendente: só o dono a vê, e só enquanto a janela está aberta.
            ChosenSlot: isYou && phase == HandPhase.ChoosingReveal ? p.ChosenSlot : null,
            RevealAuto: revealed && p.RevealAuto,
            Cards: isYou ? OwnCards(p, closedOpen) : OtherCards(p, closedOpen));
    }

    /// <summary>Dono: slots 0..2 em ordem, com valor e slot; depois as compradas.</summary>
    private static ImmutableArray<SeatCard> OwnCards(PlayerHand p, bool closedOpen)
    {
        var cards = ImmutableArray.CreateBuilder<SeatCard>(p.Initial.Length + p.Hits.Length);
        for (var slot = 0; slot < p.Initial.Length; slot++)
        {
            var card = p.Initial[slot];
            if (slot == p.RevealedSlot)
                cards.Add(new OpenCard(card, CardOrigin.Reveal, slot));
            else if (closedOpen)
                cards.Add(new OpenCard(card, CardOrigin.Showdown, slot));
            else
                cards.Add(new OwnClosedCard(card, slot));
        }
        AddHits(cards, p);
        return cards.MoveToImmutable();
    }

    /// <summary>
    /// Outros: fechadas primeiro (sem valor, salvo no showdown), depois a mostrada, depois as
    /// compradas. Nenhuma carta inicial carrega slot, então a ordem não revela a escolha.
    /// </summary>
    private static ImmutableArray<SeatCard> OtherCards(PlayerHand p, bool closedOpen)
    {
        var cards = ImmutableArray.CreateBuilder<SeatCard>(p.Initial.Length + p.Hits.Length);
        for (var slot = 0; slot < p.Initial.Length; slot++)
        {
            if (slot == p.RevealedSlot)
                continue;
            cards.Add(closedOpen ? new OpenCard(p.Initial[slot], CardOrigin.Showdown, slot: null) : HiddenCard.Instance);
        }
        if (p.RevealedSlot is { } revealedSlot)
            cards.Add(new OpenCard(p.Initial[revealedSlot], CardOrigin.Reveal, slot: null));
        AddHits(cards, p);
        return cards.MoveToImmutable();
    }

    private static void AddHits(ImmutableArray<SeatCard>.Builder cards, PlayerHand p)
    {
        foreach (var hit in p.Hits)
            cards.Add(new OpenCard(hit, CardOrigin.Hit, slot: null));
    }
}
