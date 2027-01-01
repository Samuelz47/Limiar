using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Table;
using Limiar.Server.Tables;
using EngineBetAction = Limiar.Engine.Betting.BetAction;
using EngineHitEnd = Limiar.Engine.Events.HitPhaseEndReason;
using EngineRemoval = Limiar.Engine.Table.RemovalReason;
using WireBetAction = Limiar.Contracts.BetAction;
using WireHitEnd = Limiar.Contracts.HitPhaseEndReason;
using WireOrigin = Limiar.Contracts.CardOrigin;
using WireRemoval = Limiar.Contracts.RemovalReason;

namespace Limiar.Server.Projections;

/// <summary>
/// Filtro de visibilidade por destinatário (04 A2.2 item 2): a única porta de saída do estado da mesa para o fio.
/// Função pura e determinística de <see cref="TableUpdate"/> (eventos + estado depois do lote) para frames já
/// serializados com <see cref="ContractJson.Options"/>. O destinatário de cada evento vem de
/// <see cref="EventRouting"/>; DTOs públicos e privados são tipos distintos de <c>Limiar.Contracts</c>.
/// <para>
/// Garantia: para cada evento do lote (versão <c>FirstVersion + i</c>), toda conexão da mesa recebe exatamente um
/// frame (03 §3.2), dada a semântica de <see cref="FrameRecipient"/>. Assentos sentados recebem um frame
/// <see cref="FrameRecipient.Player"/> nos eventos individuais; o resto do grupo, o frame público.
/// </para>
/// <para>
/// O estado do lote é o <b>posterior</b> ao último evento. Ele só é usado para o que o evento não carrega: perfil e
/// status do assento em <c>SeatChanged</c> (estado do fim do lote, sem cartas) e o <c>legal</c> de
/// <c>TurnStarted</c> — calculado só se o turno ainda é o atual no fim do lote; um turno já encerrado no próprio lote
/// sai com <c>legal: null</c> para todos.
/// </para>
/// </summary>
public sealed class Projector
{
    private readonly IPlayerDirectory _players;
    private readonly IWalletBalanceReader _wallet;

    public Projector(IPlayerDirectory players, IWalletBalanceReader wallet)
    {
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _wallet = wallet ?? throw new ArgumentNullException(nameof(wallet));
    }

    /// <summary>Frames do lote, em ordem de <c>stateVersion</c>.</summary>
    public IReadOnlyList<OutboundFrame> Project(TableUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var events = update.Events;
        var rosters = Rosters(update);
        var frames = new List<OutboundFrame>(events.Length * 2);

        for (var i = 0; i < events.Length; i++)
        {
            var evt = events[i];
            var ctx = new Ctx(update.TableId, update.State, update.FirstVersion + i, update.ServerTimeMs, HandIdOf(evt, update.State));
            var route = EventRouting.For(evt);
            switch (route.Route)
            {
                case EventRoute.Table:
                    frames.Add(Frame(FrameRecipient.Group.Instance, PublicView(ctx, evt)));
                    break;

                case EventRoute.PerSeat:
                    var roster = rosters[i];
                    foreach (var (seat, playerId) in roster)
                        frames.Add(Frame(new FrameRecipient.Player(seat, playerId), SeatView(ctx, evt, seat, playerId)));
                    frames.Add(Frame(new FrameRecipient.GroupExcept([.. roster.Select(r => r.PlayerId)]), OthersView(ctx, evt)));
                    break;

                case EventRoute.TableAndSubject:
                    var (subjectSeat, subjectId) = Subject(evt);
                    var view = PublicView(ctx, evt);
                    frames.Add(Frame(new FrameRecipient.GroupExcept([subjectId]), view));
                    frames.Add(Frame(new FrameRecipient.Player(subjectSeat, subjectId), view));
                    break;

                default:
                    throw new InvalidOperationException($"Rota {route.Route} desconhecida.");
            }
        }

        return frames;
    }

    /// <summary>
    /// <c>TableSnapshot</c> (03 §3.6) do assento <paramref name="seat"/>: estado completo projetado só para ele. Deve
    /// ser lido na thread da mesa (<c>TableActor.InvokeAsync</c>) para casar com a sequência de frames já enviada.
    /// </summary>
    public OutboundFrame ProjectSnapshot(TableActorState table, string tier, int seat, long serverTimeMs, bool privateTable = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(tier);
        var state = table.State;
        if (seat is < 0 or >= HandRules.SeatCount || state.Seats[seat] is not { } occupant)
            throw new ArgumentException($"Assento {seat} vazio: não há snapshot pessoal.", nameof(seat));

        var hand = state.Hand;
        var inHand = state.Phase == TablePhase.InHand;
        var (phase, step) = PhaseOf(state, serverTimeMs);
        TurnDto? turn = null;
        if (inHand && hand!.ToActSeat is { } toAct && hand.Phase is HandPhase.Betting or HandPhase.HitOrStay)
            turn = new TurnDto(checked((int)hand.TurnId), toAct, hand.Phase.ToString(), hand.BettingRound,
                hand.TurnDeadlineMs, toAct == seat ? LegalFor(hand, toAct) : null);

        var payload = new TableSnapshotPayload(
            ProtocolVersion: ProtocolInfo.ProtocolVersion,
            Tier: tier,
            Ante: state.Config.Ante,
            Phase: phase,
            Step: step,
            ButtonSeat: state.ButtonSeat,
            HandNumber: hand is null ? null : checked((int)hand.HandNumber),
            Limit: hand?.Limit,
            DeckCount: hand?.Deck.Length ?? 0,
            YourSeat: seat,
            Seats: [.. Enumerable.Range(0, HandRules.SeatCount).Select(s => SeatProjection.Personal(table.TableId, state, s, seat, _players))],
            Pots: hand is null ? [] : Pots(CurrentPots(hand)),
            Turn: turn,
            Reveal: inHand && hand!.Phase == HandPhase.ChoosingReveal ? RevealWindow(hand, seat) : null,
            CurrentBet: inHand ? hand!.Betting?.CurrentBet ?? 0 : 0,
            Ending: state.Phase == TablePhase.HandComplete
                ? new HandEndingDto(PayoutAt(state.NextHandAtMs), state.NextHandAtMs)
                : null,
            Results: state.Phase == TablePhase.HandComplete ? Results(hand!.Results) : null,
            LeaveAfterHand: occupant.LeaveAfterHand,
            PrivateTable: privateTable ? true : null);

        var ctx = new Ctx(table.TableId, state, table.StateVersion, serverTimeMs, hand?.HandId);
        return Frame(new FrameRecipient.Player(seat, occupant.PlayerId), Envelope(ctx, EventTypes.TableSnapshot, payload));
    }

    // ---------------------------------------------------------------- visões por destinatário

    private readonly record struct Ctx(string TableId, TableState State, long Version, long ServerTime, Guid? HandId);

    private readonly record struct View(string Type, long Version, JsonElement Envelope);

    private static OutboundFrame Frame(FrameRecipient recipient, View view) =>
        new(recipient, view.Type, view.Version, view.Envelope);

    private static View Envelope<T>(in Ctx c, string type, T payload) =>
        new(type, c.Version, JsonSerializer.SerializeToElement(
            new EventEnvelope<T>(type, c.TableId, c.HandId, c.Version, c.ServerTime, payload), ContractJson.Options));

    /// <summary>Visão de um assento sentado num evento <see cref="EventRoute.PerSeat"/>.</summary>
    private View SeatView(in Ctx c, DomainEvent evt, int seat, string playerId) => evt switch
    {
        CardsDealt d => Envelope(c, EventTypes.CardsDealt, new CardsDealtPayload(
            d.Hands.FirstOrDefault(h => h.Seat == seat) is { Cards.IsDefault: false } own
                ? [.. own.Cards.Select((card, slot) => OwnCardDto.Closed(card.Value, slot))]
                : null,
            d.DeckCount)),

        CardsRevealed r when r.Reveals.Any(x => x.Seat == seat) => Envelope(c, EventTypes.CardsRevealed,
            new OwnCardsRevealedPayload([.. r.Reveals.Select(x =>
                new OwnRevealDto(x.Seat, x.Card.Value, x.Auto, x.Seat == seat ? x.Slot : null))])),

        TurnStarted t when t.Seat == seat && LegalAt(c.State, t) is { } legal => Envelope(c, EventTypes.TurnStarted,
            new OwnTurnStartedPayload(checked((int)t.TurnId), t.Seat, t.Phase.ToString(), t.BettingRound, t.DeadlineMs, legal)),

        RebuyOffered o when o.Seat == seat => Envelope(c, EventTypes.RebuyOffer,
            new RebuyOfferPayload(o.DeadlineMs, o.Min, o.Max, _wallet.GetBalance(playerId))),

        _ => OthersView(c, evt),
    };

    /// <summary>Visão pública de um evento <see cref="EventRoute.PerSeat"/> (quem não é o dono / não está sentado).</summary>
    private View OthersView(in Ctx c, DomainEvent evt) => evt switch
    {
        CardsDealt d => Envelope(c, EventTypes.CardsDealt, new CardsDealtPayload(null, d.DeckCount)),
        CardsRevealed r => Envelope(c, EventTypes.CardsRevealed,
            new CardsRevealedPayload([.. r.Reveals.Select(x => new RevealDto(x.Seat, x.Card.Value, x.Auto))])),
        TurnStarted t => Envelope(c, EventTypes.TurnStarted,
            new TurnStartedPayload(checked((int)t.TurnId), t.Seat, t.Phase.ToString(), t.BettingRound, t.DeadlineMs)),
        RebuyOffered o => SeatChanged(c, o.Seat),
        _ => throw new InvalidOperationException($"{evt.GetType().Name} não é um evento individual."),
    };

    /// <summary>Visão única de um evento sem dado privado (<see cref="EventRoute.Table"/> e <see cref="EventRoute.TableAndSubject"/>).</summary>
    private View PublicView(in Ctx c, DomainEvent evt) => evt switch
    {
        HandStarted h => Envelope(c, EventTypes.HandStarted, new HandStartedPayload(
            checked((int)h.HandNumber), h.ButtonSeat, h.FirstToActSeat, h.Ante, h.Participants, h.DeckCount)),
        AntesPosted a => Envelope(c, EventTypes.AntesPosted, new AntesPostedPayload(
            [.. a.Posted.Select(p => new AntePostedDto(p.Seat, p.Amount, p.AllIn, p.Stack, HandContrib: p.Amount,
                SeatProjection.Status(p.AllIn ? PlayerStatus.AllIn : PlayerStatus.Active)))],
            Pots(PotBuilder.Build([.. a.Posted.Select(p => new PotContributor(p.Seat, p.Amount, Folded: false, p.AllIn))])))),
        LimitRolled l => Envelope(c, EventTypes.LimitRolled, new LimitRolledPayload(l.Limit)),
        RevealPhaseStarted r => Envelope(c, EventTypes.RevealPhaseStarted, new RevealPhaseStartedPayload(r.DeadlineMs)),
        PlayerReady r => Envelope(c, EventTypes.PlayerReady, new PlayerReadyPayload(r.Seat)),
        BetPlaced b => Envelope(c, EventTypes.BetPlaced, new BetPlacedPayload(
            b.Seat, Map(b.Action), b.ChipsAdded, b.RoundContrib, b.Stack, b.CurrentBet, b.PotTotal, b.Auto,
            b.HandContrib, SeatProjection.Status(b.Status))),
        BettingRoundEnded e => Envelope(c, EventTypes.BettingRoundEnded, new BettingRoundEndedPayload(
            e.Round, [.. e.UncalledReturned.Select(u => new UncalledReturnedDto(u.Seat, u.Amount))], Pots(e.Pots),
            [.. e.Seats.Select(s => new SeatChipsDto(s.Seat, s.Stack, s.HandContrib, SeatProjection.Status(s.Status)))])),
        PlayerHit h => Envelope(c, EventTypes.PlayerHit, new PlayerHitPayload(
            h.Seat, SeatProjection.Open(h.Card, WireOrigin.Hit), h.CardCount, h.DeckCount)),
        PlayerStayed s => Envelope(c, EventTypes.PlayerStayed, new PlayerStayedPayload(s.Seat, s.Auto)),
        HitPhaseEnded e => Envelope(c, EventTypes.HitPhaseEnded, new HitPhaseEndedPayload(Map(e.Reason))),
        ShowdownRevealed s => Envelope(c, EventTypes.ShowdownRevealed, new ShowdownRevealedPayload(
            s.Limit, [.. s.Hands.Select(h => new ShowdownHandDto(
                h.Seat, SeatProjection.ShowdownCards(h), h.Total, h.Busted, h.CardCount, h.Rank))])),
        PotsAwarded p => Envelope(c, EventTypes.PotsAwarded, new PotsAwardedPayload(
            p.ByForfeit,
            [.. p.Pots.Select(a => new PotAwardDto(a.Index, a.Amount, a.EligibleSeats,
                [.. a.Winners.Select(w => new PotWinnerDto(w.Seat, w.Amount))]))],
            [.. p.Stacks.Select(s => new StackDto(s.Seat, s.Amount))],
            Results(p.Results))),
        HandEnded e => Envelope(c, EventTypes.HandEnded, new HandEndedPayload(
            e.NextHandAtMs, PayoutAt(e.NextHandAtMs))),
        AfkStrikeChanged a => Envelope(c, EventTypes.AfkStrike, new AfkStrikePayload(a.Seat, a.Strikes)),
        PlayerRemoved r => Envelope(c, EventTypes.PlayerRemoved, new PlayerRemovedPayload(r.Seat, Map(r.Reason))),

        // Sem forma própria no contrato: estado público do assento (EventRouting).
        AutoActionTaken a => SeatChanged(c, a.Seat),
        PlayerForfeited f => SeatChanged(c, f.Seat),
        PlayerSeated s => SeatChanged(c, s.Seat),
        SeatStatusChanged s => SeatChanged(c, s.Seat),
        SeatFreed s => SeatChanged(c, s.Seat),
        HandCleared h => SeatChanged(c, h.Seat, handCleared: true),
        PlayerRebought r => SeatChanged(c, r.Seat),

        _ => throw new InvalidOperationException($"{evt.GetType().Name} não tem visão pública."),
    };

    private View SeatChanged(in Ctx c, int seat, bool? handCleared = null) =>
        Envelope(c, EventTypes.SeatChanged,
            new SeatChangedPayload(SeatProjection.Public(c.TableId, c.State, seat, _players), handCleared));

    // ---------------------------------------------------------------- auxiliares

    /// <summary>
    /// Quem está sentado (e não saiu) em cada evento do lote, por assento. Parte do estado final e volta no lote:
    /// antes de <see cref="PlayerSeated"/> o assento não estava sentado; antes de <see cref="PlayerRemoved"/>, estava.
    /// </summary>
    private static ImmutableArray<(int Seat, string PlayerId)>[] Rosters(TableUpdate update)
    {
        var current = new SortedDictionary<int, string>();
        foreach (var s in update.State.Occupied)
            if (s.Status != Limiar.Engine.Table.SeatStatus.Leaving)
                current[s.Seat] = s.PlayerId;

        var rosters = new ImmutableArray<(int, string)>[update.Events.Length];
        for (var i = update.Events.Length - 1; i >= 0; i--)
        {
            rosters[i] = [.. current.Select(kv => (kv.Key, kv.Value))];
            switch (update.Events[i])
            {
                case PlayerSeated s:
                    current.Remove(s.Seat);
                    break;
                case PlayerRemoved r:
                    current[r.Seat] = r.PlayerId;
                    break;
            }
        }
        return rosters;
    }

    private static (int Seat, string PlayerId) Subject(DomainEvent evt) => evt switch
    {
        PlayerRemoved r => (r.Seat, r.PlayerId),
        _ => throw new InvalidOperationException($"{evt.GetType().Name} não tem sujeito."),
    };

    private static Guid? HandIdOf(DomainEvent evt, TableState state) => evt switch
    {
        HandStarted h => h.HandId,
        HandEnded h => h.HandId,
        _ => state.Hand?.HandId,
    };

    /// <summary>
    /// <c>legal</c> do turno <paramref name="t"/>, a partir do estado do fim do lote. Só existe se o turno ainda é o
    /// atual; turno encerrado no próprio lote → <c>null</c>.
    /// </summary>
    private static LegalDtoBase? LegalAt(TableState state, TurnStarted t) =>
        state.Phase == TablePhase.InHand && state.Hand is { } hand && hand.TurnId == t.TurnId && hand.ToActSeat == t.Seat
            ? LegalFor(hand, t.Seat)
            : null;

    /// <summary>
    /// Ações legais (03 §3.5 <c>Legal</c>). Dependem só de fichas, apostas e do tamanho público do baralho, nunca de
    /// cartas (04 A2.3, PROJ-05).
    /// </summary>
    private static LegalDtoBase? LegalFor(HandState hand, int seat) => hand.Phase switch
    {
        // null do engine passa como null (03 §3.5, D-024): allInAmount null = all-in fechado por BET-05, nunca 0.
        HandPhase.Betting => BettingRules.Legal(hand, seat) is { } l
            ? BettingLegal(l, BettingRules.Shortcuts(hand, seat))
            : null,
        HandPhase.HitOrStay when hand.ToActSeat == seat => new HitOrStayLegalDto(CanHit: !hand.Deck.IsEmpty, CanStay: true),
        _ => null,
    };

    private static BettingLegalDto BettingLegal(LegalActions l, PotShortcuts? s) => new(
        l.CanCheck, l.CallAmount, l.CanFold, l.MinBet, l.MinRaiseTo, l.MaxRaiseTo, l.AllInAmount, s?.HalfPotTo, s?.PotTo);

    /// <summary>Quando a mão liquidada passa de <c>Showdown</c> para <c>Payout</c> (03 §2.2, P-30).</summary>
    private static long PayoutAt(long nextHandAtMs) => nextHandAtMs - TableRules.PayoutMs;

    /// <summary>
    /// <c>reveal</c> do snapshot em <c>Dealing.ChoosingReveal</c> (03 §3.6, D-024, PROJ-07). Para um destinatário fixo,
    /// nada aqui depende do slot escolhido por <b>outro</b> assento (04 A2.1): <c>deadline</c> é o da janela
    /// (<c>RevealPhaseStarted.DeadlineMs</c> = <c>TurnDeadlineMs</c>, que não muda durante a janela);
    /// <c>readySeats</c> só usa o fato de ter escolhido — o mesmo conjunto dos <c>PlayerReady</c> da mão, porque
    /// <c>ChosenSlot</c> só sai de <c>null</c> na 1ª escolha (que emite o <c>PlayerReady</c>), nunca volta a <c>null</c>
    /// na janela e é mantido por quem sai da mão (<c>Forfeit</c>); <c>yourChoice</c> lê só o <paramref name="seat"/>.
    /// </summary>
    private static RevealWindowDto RevealWindow(HandState hand, int seat) => new(
        Deadline: hand.TurnDeadlineMs,
        ReadySeats: [.. hand.Players.Values.Where(p => p.ChosenSlot is not null).Select(p => p.Seat).Order()],
        YourChoice: hand.Players.TryGetValue(seat, out var you) && !you.Folded ? new RevealChoiceDto(you.ChosenSlot) : null);

    /// <summary>
    /// Potes atuais para o snapshot: os do último <c>BuildPots</c>; antes do 1º fim de rodada, os do ante (o que cada
    /// um pôs antes da rodada em curso), como em <c>AntesPosted</c>.
    /// </summary>
    private static ImmutableArray<Pot> CurrentPots(HandState hand) =>
        !hand.Pots.IsEmpty
            ? hand.Pots
            : PotBuilder.Build([.. hand.PlayersInOrder
                .Select(p => new PotContributor(p.Seat, p.HandContrib - p.RoundContrib, p.Folded, p.AllIn && p.RoundContrib == 0))
                .Where(p => p.HandContrib > 0)]);

    private static (string Phase, string? Step) PhaseOf(TableState state, long serverTimeMs) => state.Phase switch
    {
        TablePhase.WaitingForPlayers => ("WaitingForPlayers", null),
        TablePhase.InHand when state.Hand!.Phase == HandPhase.ChoosingReveal => ("Dealing", nameof(HandPhase.ChoosingReveal)),
        TablePhase.InHand => (state.Hand!.Phase.ToString(), null),
        // Mão liquidada: Showdown (3 s de contagem, só se houve showdown) e depois Payout (3 s), 03 §2.2.
        _ => (state.Hand!.Players.Values.Count(p => !p.Folded) >= 2 && serverTimeMs < PayoutAt(state.NextHandAtMs)
            ? nameof(HandPhase.Showdown)
            : nameof(HandPhase.Payout), null),
    };

    private static IReadOnlyList<PotDto> Pots(ImmutableArray<Pot> pots) =>
        [.. pots.Select((p, i) => new PotDto(i, p.Amount, p.EligibleSeats))];

    /// <summary>
    /// <c>results</c> do evento e do snapshot (D-305): cópia do resumo congelado na liquidação, igual para todos. Só fichas e
    /// desfecho, nunca cartas (PROJ-10). Sem resumo, o campo fica ausente.
    /// </summary>
    private static IReadOnlyList<HandResultDto>? Results(ImmutableArray<SeatResult> results) => results.IsEmpty
        ? null
        : [.. results.Select(r => new HandResultDto(r.Seat, r.Contributed, r.Received, r.Net, r.StackBeforePayout, r.Outcome.ToString()))];

    private static WireBetAction Map(EngineBetAction a) => a switch
    {
        EngineBetAction.Check => WireBetAction.Check,
        EngineBetAction.Call => WireBetAction.Call,
        EngineBetAction.Bet => WireBetAction.Bet,
        EngineBetAction.Raise => WireBetAction.Raise,
        EngineBetAction.AllIn => WireBetAction.AllIn,
        EngineBetAction.Fold => WireBetAction.Fold,
        _ => throw new ArgumentOutOfRangeException(nameof(a), a, null),
    };

    private static WireHitEnd Map(EngineHitEnd r) => r switch
    {
        EngineHitEnd.AllStayed => WireHitEnd.AllStayed,
        EngineHitEnd.DeckEmpty => WireHitEnd.DeckEmpty,
        _ => throw new ArgumentOutOfRangeException(nameof(r), r, null),
    };

    private static WireRemoval Map(EngineRemoval r) => r switch
    {
        EngineRemoval.Afk => WireRemoval.Afk,
        EngineRemoval.Left => WireRemoval.Left,
        EngineRemoval.Broke => WireRemoval.Broke,
        _ => throw new ArgumentOutOfRangeException(nameof(r), r, null),
    };
}
