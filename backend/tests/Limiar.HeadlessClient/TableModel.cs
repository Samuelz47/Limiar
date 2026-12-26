using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using EngineCardOrigin = Limiar.Engine.Projection.CardOrigin;

namespace Limiar.HeadlessClient;

/// <summary>Carta como o cliente a conhece pelo fio (03 §3.5): fechada alheia, fechada própria (<c>value</c>+<c>slot</c>) ou aberta.</summary>
public readonly record struct ModelCard(bool FaceUp, int? Value, int? Slot, string? Origin)
{
    public static ModelCard Hidden => new(false, null, null, null);
}

/// <summary>Turno aberto (03 §3.6 <c>TurnStarted</c>); <see cref="Legal"/> só existe se o turno é do próprio jogador.</summary>
public sealed record TurnInfo(int TurnId, int Seat, string Phase, int? BettingRound, long Deadline, JsonElement? Legal);

/// <summary>Um assento no modelo do cliente: o que o fio mostrou dele.</summary>
public sealed class SeatModel
{
    public bool Occupied { get; set; }
    public string Status { get; set; } = "empty";
    public long Stack { get; set; }
    public long RoundContrib { get; set; }
    public long HandContrib { get; set; }
    public bool InHand { get; set; }

    /// <summary>Estados da mão (flags independentes, como no motor: um all-in também pode ter "parado").</summary>
    public bool Folded { get; set; }
    public bool AllIn { get; set; }
    public bool Stayed { get; set; }
    public bool HasChosen { get; set; }
    public int? ChosenSlot { get; set; }
    public bool RevealAuto { get; set; }
    public List<ModelCard> Cards { get; } = [];

    public void ClearHand()
    {
        InHand = false;
        Folded = AllIn = Stayed = false;
        RoundContrib = HandContrib = 0;
        HasChosen = false;
        ChosenSlot = null;
        RevealAuto = false;
        Cards.Clear();
    }

    public void Reset()
    {
        Occupied = false;
        Status = "empty";
        Stack = 0;
        ClearHand();
    }
}

/// <summary>
/// Estado da mesa como o cliente o reconstrói <b>só</b> a partir do <c>TableSnapshot</c> e dos eventos recebidos
/// (03 §3.6, regras de entrega 1–5): é cache de snapshot, nunca verdade (AGENTS.md §2.4, regra 1). Não decide nada:
/// <see cref="ToSeatView"/> monta a mesma <see cref="SeatView"/> que o motor projeta, para alimentar a
/// <c>BotPolicy</c>. Não cuida de versões nem de <c>Resync</c> (isso é do <see cref="HeadlessPlayer"/>).
/// <para>
/// Cuidado com <c>SeatChanged</c>: é o estado público do <b>fim do lote</b> (regra 1). Durante uma mão, só o status
/// "monótono" (<c>folded</c>/<c>allIn</c>/<c>stayed</c>) dele é aplicado; stack e contribuições vêm dos eventos
/// (<c>BetPlaced</c>, <c>PotsAwarded</c>…), senão uma operação relativa (<c>AntesPosted</c>,
/// <c>BettingRoundEnded</c>) contaria duas vezes.
/// </para>
/// </summary>
public sealed class TableModel
{
    public const int SeatCount = 6;

    public TableModel(int? yourSeat = null)
    {
        YourSeat = yourSeat;
        for (var i = 0; i < SeatCount; i++)
            Seats[i] = new SeatModel();
    }

    public SeatModel[] Seats { get; } = new SeatModel[SeatCount];

    public string? TableId { get; set; }
    public int? YourSeat { get; set; }

    /// <summary>Foi removido da mesa (<c>PlayerRemoved</c> do próprio assento).</summary>
    public bool Removed { get; private set; }

    public long Ante { get; private set; }
    public string Phase { get; private set; } = "WaitingForPlayers";
    public string? Step { get; private set; }
    public int? ButtonSeat { get; private set; }
    public long HandNumber { get; private set; }
    public Guid? HandId { get; private set; }
    public int? Limit { get; private set; }
    public int DeckCount { get; private set; }
    public bool HandLive { get; private set; }
    public IReadOnlyList<int> ActionOrder { get; private set; } = [];
    public TurnInfo? Turn { get; private set; }
    public long? RevealDeadline { get; private set; }
    public long LastServerTime { get; private set; }

    /// <summary>Estamos na janela de escolha da carta a mostrar e ainda sem escolha (candidato a <c>ChooseReveal</c>).</summary>
    public bool MustChooseReveal =>
        HandLive && Phase == "Dealing" && Step == "ChoosingReveal"
        && YourSeat is { } me && Seats[me] is { InHand: true, HasChosen: false } s
        && s.Cards.Count == 3 && s.Cards.All(c => c.Value is not null);

    /// <summary>Guarda a escolha enviada (o fio só diz que o assento está pronto, não qual slot: <c>reveal.yourChoice</c>).</summary>
    public void NoteOwnChoice(int slot)
    {
        if (YourSeat is { } me && Seats[me] is { } s)
            s.ChosenSlot = slot;
    }

    // ------------------------------------------------------------ eventos

    public void Apply(JsonElement envelope)
    {
        var type = envelope.GetProperty("type").GetString()!;
        if (envelope.TryGetProperty("serverTime", out var st) && st.ValueKind == JsonValueKind.Number)
            LastServerTime = st.GetInt64();
        var p = envelope.GetProperty("payload");
        switch (type)
        {
            case EventTypes.TableSnapshot: ApplySnapshot(envelope, p); break;
            case EventTypes.SeatChanged: ApplySeatChanged(p.GetProperty("seat")); break;
            case EventTypes.HandStarted: ApplyHandStarted(envelope, p); break;
            case EventTypes.AntesPosted:
                foreach (var a in p.GetProperty("posted").EnumerateArray())
                {
                    var s = Seats[a.GetProperty("seat").GetInt32()];
                    var amount = a.GetProperty("amount").GetInt64();
                    s.Stack -= amount;
                    s.HandContrib += amount;
                    if (a.GetProperty("allIn").GetBoolean()) s.AllIn = true;
                    CheckFinal(type, a, s);
                }
                break;
            case EventTypes.LimitRolled: Limit = p.GetProperty("limit").GetInt32(); break;
            case EventTypes.CardsDealt: ApplyCardsDealt(p); break;
            case EventTypes.RevealPhaseStarted:
                Phase = "Dealing";
                Step = "ChoosingReveal";
                RevealDeadline = p.GetProperty("deadline").GetInt64();
                break;
            case EventTypes.PlayerReady: Seats[p.GetProperty("seat").GetInt32()].HasChosen = true; break;
            case EventTypes.CardsRevealed: ApplyCardsRevealed(p); break;
            case EventTypes.TurnStarted: ApplyTurnStarted(p); break;
            case EventTypes.BetPlaced: ApplyBetPlaced(p); break;
            case EventTypes.BettingRoundEnded:
                foreach (var s in Seats.Where(s => s.InHand)) s.RoundContrib = 0;
                foreach (var u in p.GetProperty("uncalledReturned").EnumerateArray())
                {
                    var s = Seats[u.GetProperty("seat").GetInt32()];
                    var amount = u.GetProperty("amount").GetInt64();
                    s.Stack += amount;
                    s.HandContrib -= amount;
                    if (s.Stack > 0) s.AllIn = false; // a parte não paga voltou: o motor tira o "all-in"
                }
                foreach (var final in p.GetProperty("seats").EnumerateArray())
                    CheckFinal(type, final, Seats[final.GetProperty("seat").GetInt32()]);
                Turn = null;
                break;
            case EventTypes.PlayerHit:
                var hitter = p.GetProperty("seat").GetInt32();
                Seats[hitter].Cards.Add(new ModelCard(true, p.GetProperty("card").GetProperty("value").GetInt32(), null, "hit"));
                DeckCount = p.GetProperty("deckCount").GetInt32();
                if (Turn?.Seat == hitter) Turn = null;
                break;
            case EventTypes.PlayerStayed:
                var stayer = p.GetProperty("seat").GetInt32();
                Seats[stayer].Stayed = true;
                if (Turn?.Seat == stayer) Turn = null;
                break;
            case EventTypes.HitPhaseEnded: Turn = null; break;
            case EventTypes.ShowdownRevealed:
                Phase = "Showdown";
                Step = null;
                Turn = null;
                break;
            case EventTypes.PotsAwarded:
                foreach (var s in p.GetProperty("stacks").EnumerateArray())
                    Seats[s.GetProperty("seat").GetInt32()].Stack = s.GetProperty("stack").GetInt64();
                if (Phase != "Showdown") Phase = "Payout";
                Turn = null;
                break;
            case EventTypes.HandEnded:
                HandLive = false;
                Turn = null;
                break;
            case EventTypes.PlayerRemoved:
                if (p.GetProperty("seat").GetInt32() == YourSeat)
                    Removed = true;
                break;
            // RebuyOffer, AfkStrike, ServerNotice: não mudam o que a BotPolicy enxerga.
        }
    }

    private void ApplyHandStarted(JsonElement envelope, JsonElement p)
    {
        HandLive = true;
        HandId = envelope.TryGetProperty("handId", out var h) && h.ValueKind == JsonValueKind.String ? h.GetGuid() : null;
        HandNumber = p.GetProperty("handNumber").GetInt64();
        ButtonSeat = p.GetProperty("buttonSeat").GetInt32();
        Ante = p.GetProperty("ante").GetInt64();
        DeckCount = p.GetProperty("deckCount").GetInt32();
        Limit = null;
        Phase = "Dealing";
        Step = "ChoosingReveal";
        Turn = null;
        RevealDeadline = null;

        var participants = p.GetProperty("participants").EnumerateArray().Select(x => x.GetInt32()).Order().ToList();
        var first = p.GetProperty("firstToActSeat").GetInt32();
        ActionOrder = Rotate(participants, first);
        for (var i = 0; i < SeatCount; i++)
        {
            var s = Seats[i];
            s.ClearHand();
            if (participants.Contains(i))
            {
                s.InHand = true;
                s.Status = "active";
            }
        }
    }

    private void ApplyCardsDealt(JsonElement p)
    {
        DeckCount = p.GetProperty("deckCount").GetInt32();
        var mine = p.GetProperty("yourCards");
        foreach (var seat in ActionOrder)
        {
            var s = Seats[seat];
            s.Cards.Clear();
            if (seat == YourSeat && mine.ValueKind == JsonValueKind.Array)
                foreach (var c in mine.EnumerateArray())
                    s.Cards.Add(new ModelCard(false, c.GetProperty("value").GetInt32(), c.GetProperty("slot").GetInt32(), null));
            else
                for (var i = 0; i < HandRules.InitialCards; i++)
                    s.Cards.Add(ModelCard.Hidden);
        }
    }

    private void ApplyCardsRevealed(JsonElement p)
    {
        foreach (var r in p.GetProperty("reveals").EnumerateArray())
        {
            var seat = r.GetProperty("seat").GetInt32();
            var s = Seats[seat];
            var value = r.GetProperty("value").GetInt32();
            s.RevealAuto = r.GetProperty("auto").GetBoolean();
            s.HasChosen = true;
            s.ChosenSlot = null;
            if (r.TryGetProperty("slot", out var slot) && slot.ValueKind == JsonValueKind.Number && seat == YourSeat)
            {
                var index = slot.GetInt32();
                s.Cards[index] = new ModelCard(true, value, index, "reveal");
            }
            else
            {
                var hidden = s.Cards.FindIndex(c => !c.FaceUp);
                if (hidden >= 0) s.Cards.RemoveAt(hidden);
                s.Cards.Add(new ModelCard(true, value, null, "reveal"));
            }
        }
        Step = null;
    }

    private void ApplyTurnStarted(JsonElement p)
    {
        var phase = p.GetProperty("phase").GetString()!;
        var round = p.TryGetProperty("bettingRound", out var br) && br.ValueKind == JsonValueKind.Number ? br.GetInt32() : (int?)null;
        JsonElement? legal = p.TryGetProperty("legal", out var l) && l.ValueKind == JsonValueKind.Object ? l.Clone() : null;
        Turn = new TurnInfo(p.GetProperty("turnId").GetInt32(), p.GetProperty("seat").GetInt32(), phase, round,
            p.GetProperty("deadline").GetInt64(), legal);
        Phase = phase;
        Step = null;
    }

    private void ApplyBetPlaced(JsonElement p)
    {
        var seat = p.GetProperty("seat").GetInt32();
        var s = Seats[seat];
        s.Stack = p.GetProperty("stack").GetInt64();
        s.RoundContrib = p.GetProperty("roundContrib").GetInt64();
        s.HandContrib += p.GetProperty("chipsAdded").GetInt64();
        if (p.GetProperty("action").GetString() == "fold") s.Folded = true;
        else if (s.Stack == 0) s.AllIn = true;
        CheckFinal(EventTypes.BetPlaced, p, s);
        if (Turn?.Seat == seat) Turn = null;
    }

    /// <summary>P-28: os valores finais que o evento traz são os que a soma dos eventos dá. Diferença é bug do servidor.</summary>
    private static void CheckFinal(string type, JsonElement final, SeatModel s)
    {
        var status = final.GetProperty("status").GetString();
        if (final.GetProperty("stack").GetInt64() != s.Stack || final.GetProperty("handContrib").GetInt64() != s.HandContrib
            || (status == "folded") != s.Folded || (status == "allIn") != (s.AllIn && !s.Folded))
            throw new InvalidOperationException(
                $"{type}: valores finais {final.GetRawText()} ≠ stack {s.Stack}, handContrib {s.HandContrib}, folded {s.Folded}, allIn {s.AllIn}");
    }

    private void ApplySeatChanged(JsonElement seat)
    {
        var n = seat.GetProperty("seat").GetInt32();
        var s = Seats[n];
        var status = seat.GetProperty("status").GetString()!;
        if (status == "empty")
        {
            if (HandLive && s.InHand)
            {
                s.Occupied = false;
                s.Folded = true; // saiu no meio da mão: o motor mantém o jogador na mão como desistente
            }
            else
            {
                s.Reset();
            }
            return;
        }

        s.Occupied = true;
        if (HandLive && s.InHand)
        {
            if (status == "folded") s.Folded = true;
            else if (status == "allIn") s.AllIn = true;
            else if (status == "stayed") s.Stayed = true;
            return;
        }
        s.Status = status;
        s.Stack = seat.GetProperty("stack").GetInt64();
        s.RoundContrib = seat.GetProperty("roundContrib").GetInt64();
        s.HandContrib = seat.GetProperty("handContrib").GetInt64();
    }

    // ------------------------------------------------------------ snapshot

    private void ApplySnapshot(JsonElement envelope, JsonElement p)
    {
        Removed = false;
        TableId = envelope.GetProperty("tableId").GetString();
        YourSeat = p.GetProperty("yourSeat").GetInt32();
        Ante = p.GetProperty("ante").GetInt64();
        Phase = p.GetProperty("phase").GetString()!;
        Step = p.GetProperty("step").ValueKind == JsonValueKind.String ? p.GetProperty("step").GetString() : null;
        ButtonSeat = p.GetProperty("buttonSeat").ValueKind == JsonValueKind.Number ? p.GetProperty("buttonSeat").GetInt32() : null;
        HandNumber = p.GetProperty("handNumber").ValueKind == JsonValueKind.Number ? p.GetProperty("handNumber").GetInt64() : 0;
        Limit = p.GetProperty("limit").ValueKind == JsonValueKind.Number ? p.GetProperty("limit").GetInt32() : null;
        DeckCount = p.GetProperty("deckCount").GetInt32();
        HandId = envelope.GetProperty("handId").ValueKind == JsonValueKind.String ? envelope.GetProperty("handId").GetGuid() : null;
        HandLive = Phase is "Dealing" or "Betting" or "HitOrStay";
        var inHandPhase = HandLive || Phase is "Showdown" or "Payout";

        var readySeats = new HashSet<int>();
        int? yourChoice = null;
        if (p.TryGetProperty("reveal", out var reveal) && reveal.ValueKind == JsonValueKind.Object)
        {
            RevealDeadline = reveal.GetProperty("deadline").GetInt64();
            foreach (var r in reveal.GetProperty("readySeats").EnumerateArray()) readySeats.Add(r.GetInt32());
            if (reveal.TryGetProperty("yourChoice", out var yc) && yc.ValueKind == JsonValueKind.Object
                && yc.GetProperty("slot").ValueKind == JsonValueKind.Number)
                yourChoice = yc.GetProperty("slot").GetInt32();
        }
        else
        {
            RevealDeadline = null;
        }

        foreach (var s in Seats) s.Reset();
        var participants = new List<int>();
        foreach (var dto in p.GetProperty("seats").EnumerateArray())
        {
            var n = dto.GetProperty("seat").GetInt32();
            var status = dto.GetProperty("status").GetString()!;
            if (status == "empty") continue;
            var s = Seats[n];
            s.Occupied = true;
            s.Status = status;
            s.Stack = dto.GetProperty("stack").GetInt64();
            s.RoundContrib = dto.GetProperty("roundContrib").GetInt64();
            s.HandContrib = dto.GetProperty("handContrib").GetInt64();
            foreach (var c in dto.GetProperty("cards").EnumerateArray())
            {
                var faceUp = c.GetProperty("faceUp").GetBoolean();
                var value = c.TryGetProperty("value", out var v) ? v.GetInt32() : (int?)null;
                var slot = c.TryGetProperty("slot", out var sl) ? sl.GetInt32() : (int?)null;
                var origin = c.TryGetProperty("origin", out var o) ? o.GetString() : null;
                s.Cards.Add(new ModelCard(faceUp, value, slot, origin));
            }
            if (inHandPhase && status is "active" or "folded" or "stayed" or "allIn" && s.Cards.Count > 0)
            {
                s.InHand = true;
                s.Folded = status == "folded";
                s.AllIn = status == "allIn";
                s.Stayed = status == "stayed";
                participants.Add(n);
                s.HasChosen = Step == "ChoosingReveal" ? readySeats.Contains(n) : true;
            }
        }
        if (YourSeat is { } me && Seats[me].InHand && Step == "ChoosingReveal")
            Seats[me].ChosenSlot = yourChoice;

        ActionOrder = Rotate(participants, participants.FirstOrDefault(s => s > (ButtonSeat ?? -1), participants.FirstOrDefault()));

        Turn = null;
        if (p.TryGetProperty("turn", out var t) && t.ValueKind == JsonValueKind.Object)
        {
            JsonElement? legal = t.TryGetProperty("legal", out var l) && l.ValueKind == JsonValueKind.Object ? l.Clone() : null;
            Turn = new TurnInfo(t.GetProperty("turnId").GetInt32(), t.GetProperty("seat").GetInt32(), t.GetProperty("phase").GetString()!,
                t.GetProperty("bettingRound").ValueKind == JsonValueKind.Number ? t.GetProperty("bettingRound").GetInt32() : null,
                t.GetProperty("deadline").GetInt64(), legal);
        }
    }

    private static List<int> Rotate(List<int> sorted, int first)
    {
        var i = sorted.IndexOf(first);
        return i <= 0 ? [.. sorted] : [.. sorted.Skip(i), .. sorted.Take(i)];
    }

    // ------------------------------------------------------------ projeção para a BotPolicy

    /// <summary>
    /// A <see cref="SeatView"/> do próprio assento, ou <c>null</c> se não participa de uma mão aberta. As cartas
    /// seguem a ordem do motor (04 A2.1): dono = slots 0..2 e depois as compradas; outros = fechadas, a mostrada e as
    /// compradas.
    /// </summary>
    public SeatView? ToSeatView()
    {
        if (YourSeat is not { } me || HandId is not { } handId || !HandLive || ActionOrder.Count == 0 || !Seats[me].InHand)
            return null;

        var players = ActionOrder.Select(seat => ToPlayerView(seat, me)).ToImmutableArray();
        var phase = Phase switch
        {
            "Betting" => HandPhase.Betting,
            "HitOrStay" => HandPhase.HitOrStay,
            "Showdown" => HandPhase.Showdown,
            "Payout" => HandPhase.Payout,
            _ => HandPhase.ChoosingReveal,
        };
        var turn = Turn;
        return new SeatView(
            HandId: handId,
            HandNumber: HandNumber,
            ViewerSeat: me,
            Phase: phase,
            BettingRound: phase == HandPhase.Betting ? turn?.BettingRound : null,
            Ante: Ante,
            ButtonSeat: ButtonSeat ?? 0,
            FirstToActSeat: ActionOrder[0],
            Limit: Limit ?? 0,
            DeckCount: DeckCount,
            ActionOrder: [.. ActionOrder],
            Players: players,
            ToActSeat: turn?.Seat,
            TurnId: turn?.TurnId ?? 0,
            TurnDeadlineMs: turn?.Deadline ?? (phase == HandPhase.ChoosingReveal ? RevealDeadline ?? 0 : 0));
    }

    private PlayerView ToPlayerView(int seat, int me)
    {
        var s = Seats[seat];
        var isYou = seat == me;
        return new PlayerView(
            Seat: seat,
            IsYou: isYou,
            Stack: s.Stack,
            HandContrib: s.HandContrib,
            RoundContrib: s.RoundContrib,
            Folded: s.Folded,
            AllIn: s.AllIn,
            Stayed: s.Stayed,
            HasChosenReveal: s.HasChosen,
            ChosenSlot: isYou && Phase == "Dealing" ? s.ChosenSlot : null,
            RevealAuto: s.RevealAuto,
            Cards: [.. s.Cards.Select(c => SeatCards.Create(c))]);
    }

    /// <summary>
    /// Ações legais do turno de aposta do próprio jogador, exatamente como vieram no <c>legal</c> do fio (03 §3.5);
    /// <c>null</c> fora desse turno.
    /// </summary>
    public LegalActions? BettingLegal()
    {
        if (Turn is not { Phase: "Betting", Legal: { } legal } t || t.Seat != YourSeat)
            return null;
        long? Nullable(string name) => legal.GetProperty(name).ValueKind == JsonValueKind.Number ? legal.GetProperty(name).GetInt64() : null;
        return new LegalActions(
            legal.GetProperty("canCheck").GetBoolean(),
            legal.GetProperty("callAmount").GetInt64(),
            legal.GetProperty("canFold").GetBoolean(),
            Nullable("minBet"), Nullable("minRaiseTo"), Nullable("maxRaiseTo"), Nullable("allInAmount"));
    }
}

/// <summary>
/// Fábrica das cartas da <see cref="SeatView"/> a partir do que o fio mostrou. Os construtores de
/// <see cref="OwnClosedCard"/>/<see cref="OpenCard"/> e a instância de <see cref="HiddenCard"/> são <c>internal</c> no
/// motor de propósito (só o <see cref="SeatViewProjector"/> cria carta, BOT-04); aqui, num projeto de teste, a
/// reflexão é o único caminho sem mexer no código de produção. Pendência para o Backend: expor uma fábrica pública
/// ou um <c>InternalsVisibleTo</c> (relatório da M2-T10).
/// </summary>
public static class SeatCards
{
    private const System.Reflection.BindingFlags All =
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
        | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    private static readonly SeatCard HiddenInstance =
        (SeatCard)typeof(HiddenCard).GetField("Instance", All)!.GetValue(null)!;

    private static readonly System.Reflection.ConstructorInfo OwnCtor =
        typeof(OwnClosedCard).GetConstructor(All, [typeof(Card), typeof(int)])!;

    private static readonly System.Reflection.ConstructorInfo OpenCtor =
        typeof(OpenCard).GetConstructor(All, [typeof(Card), typeof(EngineCardOrigin), typeof(int?)])!;

    public static SeatCard Create(ModelCard c)
    {
        if (!c.FaceUp)
            return c.Value is { } v
                ? (SeatCard)OwnCtor.Invoke([new Card((sbyte)v), c.Slot ?? throw new InvalidOperationException("Carta própria fechada sem slot.")])
                : HiddenInstance;
        var origin = c.Origin switch
        {
            "reveal" => EngineCardOrigin.Reveal,
            "hit" => EngineCardOrigin.Hit,
            "showdown" => EngineCardOrigin.Showdown,
            _ => throw new InvalidOperationException($"origin desconhecida: {c.Origin}"),
        };
        return (SeatCard)OpenCtor.Invoke([new Card((sbyte)c.Value!.Value), origin, c.Slot]);
    }
}
