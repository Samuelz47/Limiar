using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Table;

namespace Limiar.Simulator;

/// <summary>Violação de invariante (04 B3.2). <c>Id</c> = <c>INV-xx</c> ou <c>ENGINE</c> (exceção do motor).</summary>
public sealed record Violation(string Id, string Message);

/// <summary>
/// Contabilidade do <c>VirtualHouse</c> (04 B3.1): de onde saem os buy-ins e recompras e para onde voltam os
/// cash-outs. Base do INV-02 e de <c>chips.delta</c>.
/// </summary>
public sealed class VirtualHouse
{
    public long BuyIns { get; private set; }
    public long Rebuys { get; private set; }
    public long CashOuts { get; private set; }

    public void Add(VirtualHouse other)
    {
        BuyIns += other.BuyIns;
        Rebuys += other.Rebuys;
        CashOuts += other.CashOuts;
    }

    /// <summary>Lança os movimentos de carteira anunciados pelos eventos da mesa.</summary>
    public void Post(IEnumerable<DomainEvent> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case PlayerSeated s: BuyIns += s.Stack; break;
                case PlayerRebought r: Rebuys += r.Amount; break;
                case PlayerRemoved r: CashOuts += r.CashOut; break;
            }
        }
    }
}

/// <summary>O que a mão precisa lembrar entre comandos para os invariantes de conservação.</summary>
public sealed class HandLedger(ImmutableDictionary<int, long> startStacks)
{
    /// <summary>Stack de cada participante no início da mão (antes do ante).</summary>
    public ImmutableDictionary<int, long> StartStacks { get; } = startStacks;

    /// <summary>Stack que saiu da mão por <c>Forfeit</c> (cash-out no meio da mão).</summary>
    public Dictionary<int, long> Removed { get; } = [];

    public int RevealCommands { get; set; }
    public int HitCommands { get; set; }
    public int BettingCommands { get; set; }
    public int OtherCommands { get; set; }
}

/// <summary>
/// Invariantes INV-01..INV-11 de 04 B3.2, verificados depois de <b>cada</b> comando aplicado à mesa, sobre o
/// estado resultante e sobre cada evento de domínio do lote (os eventos que carregam potes e stacks são
/// conferidos um a um). INV-12 (projeções no JSON do contrato) depende do <c>Projector</c> do servidor e
/// entra em M2-T10.
/// </summary>
public static class Invariants
{
    private static readonly ImmutableSortedDictionary<sbyte, int> Composition =
        DeckFactory.Composition.ToImmutableSortedDictionary(c => c.Value, c => c.Copies);

    /// <summary>
    /// Confere o estado <paramref name="after"/> e os eventos do comando que o produziu a partir de
    /// <paramref name="before"/>. <paramref name="hand"/> é <c>null</c> fora de uma mão.
    /// </summary>
    public static List<Violation> Check(
        TableState before, TableState after, ImmutableArray<DomainEvent> events, VirtualHouse house, HandLedger? hand)
    {
        var v = new List<Violation>();

        foreach (var e in events.OfType<PlayerForfeited>())
            if (hand is not null)
                hand.Removed[e.Seat] = hand.Removed.GetValueOrDefault(e.Seat) + e.StackRemoved;

        Inv02GlobalConservation(after, house, v);
        Inv04NonNegative(after, events, v);

        if (after.Hand is { } h && hand is not null && after.Phase != TablePhase.WaitingForPlayers)
        {
            Inv01HandConservation(h, hand, events, v);
            Inv05Cards(h, v);
            Inv08ToAct(h, v);
            Inv09LimitAndReveal(h, v);
            Inv11Termination(h, hand, v);
            CheckPotEvents(before.Hand, h, events, v);
        }

        return v;
    }

    // ---------------------------------------------------------------- INV-01

    private static void Inv01HandConservation(HandState h, HandLedger hand, ImmutableArray<DomainEvent> events, List<Violation> v)
    {
        var start = hand.StartStacks.Values.Sum();
        var removed = hand.Removed.Values.Sum();
        var inHand = h.Players.Values.Sum(p => p.Stack + p.HandContrib);
        if (inHand + removed != start)
            v.Add(new("INV-01", $"Σ stack + Σ handContrib ({inHand}) + Σ forfeit ({removed}) ≠ Σ stack inicial ({start})."));

        if (!h.Players.Keys.Order().SequenceEqual(hand.StartStacks.Keys.Order()))
            v.Add(new("INV-01", "Participantes da mão mudaram durante a mão."));

        foreach (var paid in events.OfType<PotsAwarded>())
        {
            var final = paid.Stacks.Sum(s => s.Amount);
            if (final + removed != start)
                v.Add(new("INV-01", $"PotsAwarded: Σ stacks finais ({final}) + Σ forfeit ({removed}) ≠ Σ stack inicial ({start})."));
        }
    }

    // ---------------------------------------------------------------- INV-02

    private static void Inv02GlobalConservation(TableState t, VirtualHouse house, List<Violation> v)
    {
        // Calculado direto dos campos, sem confiar em TableState.ChipsOnTable (que também é conferido).
        long onTable = 0;
        foreach (var s in t.Occupied)
        {
            var inLiveHand = t.Phase == TablePhase.InHand && t.Hand!.Players.ContainsKey(s.Seat);
            if (!inLiveHand)
                onTable += s.Stack;
        }
        if (t.Phase == TablePhase.InHand)
            onTable += t.Hand!.Players.Values.Sum(p => p.Stack + p.HandContrib);

        var lhs = onTable + house.CashOuts;
        var rhs = house.BuyIns + house.Rebuys;
        if (lhs != rhs)
            v.Add(new("INV-02", $"Σ mesa ({onTable}) + Σ cash-outs ({house.CashOuts}) ≠ Σ buy-ins ({house.BuyIns}) + Σ recompras ({house.Rebuys})."));
        if (t.ChipsOnTable != onTable)
            v.Add(new("INV-02", $"TableState.ChipsOnTable ({t.ChipsOnTable}) ≠ soma direta ({onTable})."));
    }

    // ---------------------------------------------------------------- INV-03 / INV-06 / INV-07

    private static void CheckPotEvents(HandState? before, HandState h, ImmutableArray<DomainEvent> events, List<Violation> v)
    {
        var contrib = h.Players.Values.Sum(p => p.HandContrib);
        for (var i = 0; i < events.Length; i++)
        {
            switch (events[i])
            {
                case BettingRoundEnded r:
                    // O lote pode seguir com um Forfeit (remoção AFK depois da ação automática que fechou a rodada,
                    // D-016): o fold dele é posterior aos potes deste evento e não conta aqui.
                    var foldedLater = events.Skip(i + 1).OfType<PlayerForfeited>().Where(f => f.FoldedNow).Select(f => f.Seat).ToHashSet();
                    bool FoldedAtEvent(int seat) => h.Players[seat].Folded && !foldedLater.Contains(seat);
                    var sum = r.Pots.Sum(p => p.Amount);
                    if (sum != contrib)
                        v.Add(new("INV-03", $"BettingRoundEnded({r.Round}): Σ pots ({sum}) ≠ Σ handContrib ({contrib})."));
                    Inv06Eligibility(r.Pots, h, FoldedAtEvent, $"BettingRoundEnded({r.Round})", v);
                    if (!r.Skipped && before is not null)
                        Inv07RoundSettled(before, h, FoldedAtEvent, events, r.Round, v);
                    break;

                case PotsAwarded a:
                    var awarded = a.Pots.Sum(p => p.Amount);
                    if (awarded != contrib)
                        v.Add(new("INV-03", $"PotsAwarded: Σ pots ({awarded}) ≠ Σ handContrib ({contrib})."));
                    foreach (var pot in a.Pots)
                    {
                        var paid = pot.Winners.Sum(w => w.Amount);
                        if (paid != pot.Amount)
                            v.Add(new("INV-03", $"Pote {pot.Index}: Σ pagamentos ({paid}) ≠ amount ({pot.Amount})."));
                        if (pot.Winners.Any(w => !pot.EligibleSeats.Contains(w.Seat)))
                            v.Add(new("INV-06", $"Pote {pot.Index}: vencedor fora dos elegíveis."));
                    }
                    Inv06Eligibility([.. a.Pots.Select(p => new Pot(p.Amount, p.EligibleSeats))], h, seat => h.Players[seat].Folded, "PotsAwarded", v);
                    var stateSum = h.Pots.Sum(p => p.Amount);
                    if (stateSum != contrib)
                        v.Add(new("INV-03", $"Potes da mão liquidada ({stateSum}) ≠ Σ handContrib ({contrib})."));
                    CheckResults(a, h, v);
                    break;
            }
        }
    }

    /// <summary>CASH-06 (01 §10, D-305): resumo congelado na liquidação, <c>Σ net = 0</c> e conservação por assento.</summary>
    private static void CheckResults(PotsAwarded a, HandState h, List<Violation> v)
    {
        if (!a.Results.SequenceEqual(h.Results))
            v.Add(new("CASH-06", "PotsAwarded.Results difere de HandState.Results."));
        if (!a.Results.Select(r => r.Seat).SequenceEqual(h.ActionOrder))
            v.Add(new("CASH-06", "Ordem dos assentos em Results ≠ ActionOrder."));
        var netSum = a.Results.Sum(r => r.Net);
        if (netSum != 0)
            v.Add(new("CASH-06", $"Σ net ({netSum}) ≠ 0."));
        var finalStacks = a.Stacks.ToDictionary(s => s.Seat, s => s.Amount);
        foreach (var r in a.Results)
        {
            var p = h.Players[r.Seat];
            if (r.Contributed != p.HandContrib || r.StackBeforePayout != p.Stack)
                v.Add(new("CASH-06", $"Assento {r.Seat}: contributed/stackBeforePayout não batem com PlayerHand."));
            if (r.Net != r.Received - r.Contributed)
                v.Add(new("CASH-06", $"Assento {r.Seat}: net ({r.Net}) ≠ received ({r.Received}) - contributed ({r.Contributed})."));
            if (r.StackBeforePayout + r.Received != finalStacks[r.Seat])
                v.Add(new("CASH-06", $"Assento {r.Seat}: stackBeforePayout ({r.StackBeforePayout}) + received ({r.Received}) ≠ stack final ({finalStacks[r.Seat]})."));
            if (p.Folded && r.Outcome != SeatOutcome.Fold)
                v.Add(new("CASH-06", $"Assento {r.Seat} desistiu, mas outcome = {r.Outcome}."));
        }
    }

    /// <summary>
    /// INV-06: todo pote tem ≥ 1 elegível; todo elegível é não desistente com <c>handContrib ≥ nível</c>. O nível
    /// de um pote é o menor <c>handContrib</c> entre os elegíveis; então os elegíveis devem ser exatamente os não
    /// desistentes com contribuição ≥ esse nível, e os conjuntos encolhem do principal para os paralelos.
    /// </summary>
    private static void Inv06Eligibility(ImmutableArray<Pot> pots, HandState h, Func<int, bool> folded, string where, List<Violation> v)
    {
        ImmutableArray<int>? previous = null;
        for (var i = 0; i < pots.Length; i++)
        {
            var pot = pots[i];
            if (pot.Amount <= 0)
                v.Add(new("INV-04", $"{where}: pote {i} com amount {pot.Amount}."));
            if (pot.EligibleSeats.IsDefaultOrEmpty)
            {
                v.Add(new("INV-06", $"{where}: pote {i} sem elegíveis."));
                continue;
            }
            if (pot.EligibleSeats.Any(s => !h.Players.ContainsKey(s) || folded(s)))
            {
                v.Add(new("INV-06", $"{where}: pote {i} tem elegível desistente ou fora da mão."));
                continue;
            }

            var level = pot.EligibleSeats.Min(s => h.Players[s].HandContrib);
            var expected = h.Players.Values.Where(p => !folded(p.Seat) && p.HandContrib >= level).Select(p => p.Seat).Order();
            if (!expected.SequenceEqual(pot.EligibleSeats.Order()))
                v.Add(new("INV-06", $"{where}: pote {i} elegíveis [{string.Join(',', pot.EligibleSeats)}] ≠ não desistentes com handContrib ≥ {level}."));

            if (previous is { } prev && !(pot.EligibleSeats.All(prev.Contains) && pot.EligibleSeats.Length < prev.Length))
                v.Add(new("INV-06", $"{where}: elegíveis do pote {i} não estão contidos (estritamente) nos do pote {i - 1}."));
            previous = pot.EligibleSeats;
        }
    }

    /// <summary>
    /// INV-07: ao fim da rodada, todo não desistente e não all-in tem <c>roundContrib == currentBet</c>. Os
    /// valores finais da rodada são os do estado anterior atualizados pelos <see cref="BetPlaced"/> do lote (o
    /// estado resultante já zerou <c>roundContrib</c> e devolveu a aposta não paga). Com 1 só não desistente a
    /// rodada fecha por W.O. e quem sobrou pode não ter agido: o invariante não se aplica.
    /// </summary>
    private static void Inv07RoundSettled(
        HandState before, HandState h, Func<int, bool> folded, ImmutableArray<DomainEvent> events, int round, List<Violation> v)
    {
        if (before.Phase != HandPhase.Betting || before.BettingRound != round)
            return; // rodada aberta e fechada no mesmo comando sem apostas: não há o que conferir
        var live = h.Players.Values.Where(p => !folded(p.Seat)).ToList();
        if (live.Count <= 1)
            return;

        var roundContrib = before.Players.ToDictionary(kv => kv.Key, kv => kv.Value.RoundContrib);
        var currentBet = before.Betting?.CurrentBet ?? 0;
        foreach (var bet in events.OfType<BetPlaced>())
        {
            roundContrib[bet.Seat] = bet.RoundContrib;
            currentBet = bet.CurrentBet;
        }

        foreach (var p in live.Where(p => !p.AllIn))
            if (roundContrib[p.Seat] != currentBet)
                v.Add(new("INV-07", $"Fim de Betting({round}): assento {p.Seat} com roundContrib {roundContrib[p.Seat]} ≠ currentBet {currentBet}."));
    }

    // ---------------------------------------------------------------- INV-04

    private static void Inv04NonNegative(TableState t, ImmutableArray<DomainEvent> events, List<Violation> v)
    {
        foreach (var s in t.Occupied)
            if (s.Stack < 0)
                v.Add(new("INV-04", $"Assento {s.Seat} com stack {s.Stack}."));

        if (t.Hand is { } h)
        {
            foreach (var p in h.Players.Values)
                if (p.Stack < 0 || p.HandContrib < 0 || p.RoundContrib < 0)
                    v.Add(new("INV-04", $"Assento {p.Seat}: stack {p.Stack}, handContrib {p.HandContrib}, roundContrib {p.RoundContrib}."));
            foreach (var pot in h.Pots)
                if (pot.Amount < 0)
                    v.Add(new("INV-04", $"Pote com amount {pot.Amount}."));
            if (h.Betting is { } b && (b.CurrentBet < 0 || b.MinRaiseIncrement <= 0))
                v.Add(new("INV-04", $"Rodada com currentBet {b.CurrentBet} e incremento {b.MinRaiseIncrement}."));
        }

        foreach (var e in events)
        {
            var bad = e switch
            {
                BetPlaced b => b.ChipsAdded < 0 || b.RoundContrib < 0 || b.Stack < 0 || b.PotTotal < 0,
                PlayerRemoved r => r.CashOut < 0,
                PlayerForfeited f => f.StackRemoved < 0,
                PlayerRebought r => r.Amount <= 0,
                PotsAwarded a => a.Stacks.Any(s => s.Amount < 0) || a.Pots.Any(p => p.Winners.Any(w => w.Amount < 0)),
                BettingRoundEnded r => r.UncalledReturned.Any(u => u.Amount <= 0),
                _ => false,
            };
            if (bad)
                v.Add(new("INV-04", $"Valor negativo em {e.GetType().Name}."));
        }
    }

    // ---------------------------------------------------------------- INV-05

    private static void Inv05Cards(HandState h, List<Violation> v)
    {
        var held = h.Players.Values.Sum(p => p.Initial.Length + p.Hits.Length);
        if (h.Deck.Length + held != DeckFactory.Size)
            v.Add(new("INV-05", $"deckCount ({h.Deck.Length}) + Σ cartas em mãos ({held}) ≠ {DeckFactory.Size}."));

        var counts = new SortedDictionary<sbyte, int>();
        void Add(Card c) => counts[c.Value] = counts.GetValueOrDefault(c.Value) + 1;
        foreach (var c in h.Deck) Add(c);
        foreach (var p in h.Players.Values)
        {
            foreach (var c in p.Initial) Add(c);
            foreach (var c in p.Hits) Add(c);
        }
        if (!counts.SequenceEqual(Composition))
            v.Add(new("INV-05", $"Multiconjunto de cartas ≠ composição de 01 §2: {string.Join(' ', counts.Select(kv => $"{kv.Key}×{kv.Value}"))}."));
    }

    // ---------------------------------------------------------------- INV-08

    private static void Inv08ToAct(HandState h, List<Violation> v)
    {
        if (h.ToActSeat is not { } seat)
        {
            if (h.Phase is HandPhase.Betting or HandPhase.HitOrStay)
                v.Add(new("INV-08", $"Fase {h.Phase} sem ToActSeat (mão travada)."));
            return;
        }

        if (h.Phase is not (HandPhase.Betting or HandPhase.HitOrStay))
        {
            v.Add(new("INV-08", $"ToActSeat {seat} na fase {h.Phase}."));
            return;
        }
        if (!h.Players.TryGetValue(seat, out var p))
        {
            v.Add(new("INV-08", $"ToActSeat {seat} não está na mão."));
            return;
        }
        if (p.Folded)
            v.Add(new("INV-08", $"ToActSeat {seat} desistiu."));
        if (h.Phase == HandPhase.HitOrStay && p.Stayed)
            v.Add(new("INV-08", $"ToActSeat {seat} já parou."));
        if (h.Phase == HandPhase.Betting && p.AllIn)
            v.Add(new("INV-08", $"ToActSeat {seat} está all-in."));
    }

    // ---------------------------------------------------------------- INV-09

    private static void Inv09LimitAndReveal(HandState h, List<Violation> v)
    {
        if (h.Limit is < 5 or > 12)
            v.Add(new("INV-09", $"Limite {h.Limit} fora de [5, 12]."));
        foreach (var p in h.Players.Values)
        {
            if (p.Initial.Length != HandRules.InitialCards)
                v.Add(new("INV-09", $"Assento {p.Seat} com {p.Initial.Length} cartas iniciais."));

            var revealDone = h.Phase != HandPhase.ChoosingReveal;
            // W.O. na janela de escolha: a mão vai ao Pagamento sem revelar (D-010, PROJ-03).
            var walkOverInWindow = h.Phase is HandPhase.Payout or HandPhase.Complete && h.Players.Values.All(x => x.RevealedSlot is null);
            if (revealDone && !walkOverInWindow && p.RevealedSlot is not (>= 0 and < HandRules.InitialCards))
                v.Add(new("INV-09", $"Assento {p.Seat} sem exatamente 1 carta revelada após ChoosingReveal (slot {p.RevealedSlot?.ToString() ?? "null"})."));
            if (!revealDone && p.RevealedSlot is not null)
                v.Add(new("INV-09", $"Assento {p.Seat} revelou durante a janela de escolha."));
        }
    }

    // ---------------------------------------------------------------- INV-11

    /// <summary>Máximo de turnos de compra (04 B3.2: 6 × 35).</summary>
    public const int MaxHitCommands = HandRules.MaxPlayers * DeckFactory.Size;

    private static void Inv11Termination(HandState h, HandLedger hand, List<Violation> v)
    {
        // Rodada de apostas finita: cada aumento sobe currentBet em ≥ 1 ante, então por rodada há no máximo
        // (Σ fichas / ante + 1) aumentos, cada um seguido de no máximo 1 ação por jogador.
        var chips = hand.StartStacks.Values.Sum();
        var maxBetting = 2L * HandRules.MaxPlayers * (chips / h.Ante + 2);

        if (hand.HitCommands > MaxHitCommands)
            v.Add(new("INV-11", $"{hand.HitCommands} turnos de compra (> {MaxHitCommands})."));
        if (hand.BettingCommands > maxBetting)
            v.Add(new("INV-11", $"{hand.BettingCommands} ações de aposta (> {maxBetting})."));
        if (hand.RevealCommands > HandRules.MaxPlayers + 1)
            v.Add(new("INV-11", $"{hand.RevealCommands} comandos na janela de escolha (> {HandRules.MaxPlayers + 1})."));
    }
}
