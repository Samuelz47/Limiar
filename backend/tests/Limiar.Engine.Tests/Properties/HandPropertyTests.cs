using System.Collections.Immutable;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Showdown;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Properties;

/// <summary>
/// M1-T13 — testes de propriedade (FsCheck, 10.000 casos cada) sobre mãos inteiras: Start + sequências
/// aleatórias de comandos legais e ilegais (fases, assentos, turnos, slots e valores errados) + acabamento
/// por timeouts. Cobre <c>04</c> INV-01, INV-03, INV-04 (obrigatórios) e também INV-05..09 e INV-11.
/// </summary>
public class HandPropertyTests
{
    private static Property OnPlans(Func<HandPlan, bool> property) => Prop.ForAll(HandPlans.Arb, property);

    // ---- PROP-01: invariantes depois de cada comando aceito --------------------------------------

    [Property(MaxTest = HandPlans.Cases)]
    public Property PROP_01_invariants_hold_after_every_accepted_command() => OnPlans(plan =>
    {
        var trace = HandPlans.Run(plan);
        CheckState(trace.Start.State, trace.TotalChips);
        foreach (var step in trace.Steps.Where(s => s.Result.Ok))
        {
            CheckState(step.Result.State, trace.TotalChips);
            CheckTransition(step);
        }
        return true;
    });

    // ---- PROP-02: comando ilegal nunca altera o estado -------------------------------------------

    [Property(MaxTest = HandPlans.Cases)]
    public Property PROP_02_rejected_command_never_changes_state() => OnPlans(plan =>
    {
        var trace = HandPlans.Run(plan);
        foreach (var step in trace.Steps)
        {
            // A entrada nunca é mutada, nem em comando aceito (Apply é puro).
            Assert.Equal(step.BeforeDump, Dump(step.Before));

            if (step.Expect == Expect.Rejected)
                Assert.False(step.Result.Ok, $"deveria recusar {step.Command} na fase {step.Before.Phase}");
            if (step.Result.Ok)
                continue;

            Assert.NotNull(step.Result.Error);
            Assert.Same(step.Before, step.Result.State);        // mesmo objeto
            Assert.Equal(step.BeforeDump, Dump(step.Result.State)); // e mesmo conteúdo
            Assert.Empty(step.Result.Events);                   // nenhum evento
            _ = step.Result.Error!.Value.ToCode();              // todo erro tem código de protocolo
        }
        return true;
    });

    // ---- PROP-03: aceito ⇔ legal ----------------------------------------------------------------

    [Property(MaxTest = HandPlans.Cases)]
    public Property PROP_03_accepted_if_and_only_if_legal() => OnPlans(plan =>
    {
        var trace = HandPlans.Run(plan);
        foreach (var step in trace.Steps)
        {
            var s = step.Before;

            // Tudo que o interpretador montou a partir de LegalActions (ou de escolha/timeout válidos) é aceito.
            if (step.Expect == Expect.Accepted)
                Assert.True(step.Result.Ok, $"{step.Command} (fase {s.Phase}) deveria ser aceito, veio {step.Result.Error}");

            // Oráculo independente do motor: legalidade de 03 §3.5 (LegalActions) e de 01 §5.2/§5.3.
            var oracle = Oracle(s, step.Command);
            if (oracle is { } legal)
                Assert.True(legal == step.Result.Ok, $"{step.Command} (fase {s.Phase}): oráculo diz legal={legal}, motor respondeu {step.Result.Error?.ToString() ?? "aceito"}");

            // LegalActions só existe para quem tem a vez, nunca para outro assento nem fora das apostas.
            foreach (var seat in s.ActionOrder)
                Assert.Equal(s.Phase == HandPhase.Betting && s.ToActSeat == seat, BettingRules.Legal(s, seat) is not null);
            if (s.Phase == HandPhase.Betting)
            {
                var l = BettingRules.Legal(s, s.ToActSeat!.Value)!;
                Assert.NotEqual(l.CanCheck, l.CanFold); // D-006: check XOR fold
            }
        }
        return true;
    });

    /// <summary>
    /// Legalidade esperada de um comando, calculada só com <see cref="BettingRules.Legal"/> e as regras de turno
    /// (sem olhar a validação interna do motor). <c>null</c> = sem opinião (fase em que o oráculo não se aplica).
    /// </summary>
    private static bool? Oracle(HandState s, EngineCommand command)
    {
        switch (s.Phase, command)
        {
            case (HandPhase.Betting, PlaceBet b):
            {
                if (b.Seat != s.ToActSeat || b.TurnId != s.TurnId)
                    return false;
                var l = BettingRules.Legal(s, b.Seat)!;
                var hasAmount = b.Amount is not null;
                return b.Action switch
                {
                    BetAction.Check => l.CanCheck && !hasAmount,
                    BetAction.Fold => l.CanFold && !hasAmount,
                    BetAction.Call => l.CallAmount > 0 && !hasAmount,
                    BetAction.AllIn => l.AllInAmount is not null && !hasAmount,
                    BetAction.Bet => l is { MinBet: { } min, MaxRaiseTo: { } max } && b.Amount >= min && b.Amount <= max,
                    BetAction.Raise => l is { MinRaiseTo: { } min, MaxRaiseTo: { } max } && b.Amount >= min && b.Amount <= max,
                    _ => false,
                };
            }
            case (HandPhase.Betting or HandPhase.HitOrStay or HandPhase.ChoosingReveal, TurnTimeout t):
                return t.TurnId == s.TurnId;
            case (HandPhase.HitOrStay, HitOrStay h):
                return h.Seat == s.ToActSeat && h.TurnId == s.TurnId;
            case (HandPhase.ChoosingReveal, ChooseReveal c):
                return s.Players.ContainsKey(c.Seat) && c.Slot is >= 0 and < HandRules.InitialCards;
            default:
                return false; // comando de outra fase, ou mão encerrada
        }
    }

    // ---- PROP-04: toda mão termina e o pagamento conserva as fichas ------------------------------

    [Property(MaxTest = HandPlans.Cases)]
    public Property PROP_04_every_hand_terminates_and_payout_conserves_chips() => OnPlans(plan =>
    {
        var trace = HandPlans.Run(plan);
        Assert.True(trace.Finished, "a mão não terminou dentro do orçamento (INV-11)");

        var end = trace.Final;
        Assert.Contains(end.Phase, new[] { HandPhase.Showdown, HandPhase.Payout });
        var live = end.PlayersInOrder.Where(p => !p.Folded).ToList();
        Assert.Equal(end.Phase == HandPhase.Payout, live.Count == 1); // W.O. ⇔ sobrou 1
        Assert.NotEmpty(live);

        // Showdown de verdade com o motor de ranking e o distribuidor de potes (INV-03).
        var scores = live.ToDictionary(p => p.Seat, p => HandScore.From(p.Initial.Concat(p.Hits).Select(c => (int)c.Value)));
        var rank = scores.ToDictionary(
            kv => kv.Key,
            kv => scores.Values.Count(other => HandRanker.Compare(other, kv.Value, end.Limit) > 0));
        var dist = PotDistributor.Distribute(end.Pots, rank, end.ActionOrder);

        var contrib = end.Players.Values.Sum(p => p.HandContrib);
        Assert.Equal(contrib, end.Pots.Sum(p => p.Amount));                  // INV-03: Σ potes == Σ contribuições
        Assert.Equal(contrib, dist.Payouts.Sum(p => p.Amount));               // INV-03: Σ pagamentos == Σ potes
        Assert.All(dist.Payouts, p => Assert.True(p.Amount > 0 && !end.Players[p.Seat].Folded));

        var finalStacks = end.Players.Values.Sum(p => p.Stack) + dist.Payouts.Sum(p => p.Amount);
        Assert.Equal(trace.TotalChips, finalStacks);                          // INV-01 no fim da mão

        // Cada pote vai para os melhores entre os elegíveis dele (ordem de ação preservada).
        foreach (var award in dist.Awards)
        {
            var eligible = end.ActionOrder.Where(award.EligibleSeats.Contains).Select(s => (s, scores[s])).ToList();
            Assert.Equal(HandRanker.Winners(eligible, end.Limit), award.Winners.Select(w => w.Seat));
        }
        return true;
    });

    // ---- PROP-05: determinismo -------------------------------------------------------------------

    [Property(MaxTest = HandPlans.Cases)]
    public Property PROP_05_same_plan_gives_identical_results() => OnPlans(plan =>
    {
        var a = HandPlans.Run(plan);
        var b = HandPlans.Run(plan);
        Assert.Equal(a.Steps.Count, b.Steps.Count);
        Assert.Equal(Dump(a.Start), Dump(b.Start));
        for (var i = 0; i < a.Steps.Count; i++)
        {
            Assert.Equal(a.Steps[i].Command, b.Steps[i].Command);
            Assert.Equal(Dump(a.Steps[i].Result), Dump(b.Steps[i].Result));
        }
        return true;
    });

    // ---- verificações ----------------------------------------------------------------------------

    /// <summary>Invariantes de estado (INV-01, 03, 04, 05, 06, 07, 08, 09).</summary>
    private static void CheckState(HandState s, long total)
    {
        var players = s.Players.Values.ToList();

        // INV-01: Σ stack + Σ contribuição da mão é constante (nenhuma ficha nasce ou some).
        Assert.Equal(total, s.TotalChips);

        // INV-04: nada negativo; all-in ⇔ stack zerado; contribuição da rodada ≤ da mão.
        Assert.All(players, p =>
        {
            Assert.True(p.Stack >= 0, $"stack negativo no assento {p.Seat}");
            Assert.True(p.HandContrib >= 0 && p.RoundContrib >= 0 && p.HandContrib >= p.RoundContrib);
            Assert.Equal(p.Stack == 0, p.AllIn);
        });
        Assert.All(s.Pots, pot => Assert.True(pot.Amount > 0));

        // INV-03 / INV-06: os potes são reconstruídos no fim de cada rodada de apostas; durante a rodada
        // (inclusive Apostas 2, onde ainda valem os da rodada 1) ficam defasados, então só valem fora dela.
        if (s.Phase is not (HandPhase.Betting or HandPhase.ChoosingReveal))
        {
            Assert.Equal(players.Sum(p => p.HandContrib), s.Pots.Sum(p => p.Amount));
            foreach (var pot in s.Pots)
            {
                Assert.False(pot.EligibleSeats.IsEmpty);
                Assert.All(pot.EligibleSeats, seat => Assert.False(s.Players[seat].Folded));
            }
            foreach (var (outer, inner) in s.Pots.Zip(s.Pots.Skip(1)))
                Assert.True(inner.EligibleSeats.All(outer.EligibleSeats.Contains) && inner.EligibleSeats.Length < outer.EligibleSeats.Length);
        }

        // INV-05: baralho + cartas nas mãos == 35 com a composição de 01 §2.
        var all = s.Deck.Concat(players.SelectMany(p => p.Initial.Concat(p.Hits))).Select(c => (int)c.Value).Order().ToArray();
        var expected = DeckFactory.CreateOrdered().Select(c => (int)c.Value).Order().ToArray();
        Assert.Equal(expected, all);

        // INV-09: L ∈ [5, 12], 3 cartas iniciais, 1 revelada depois de ChoosingReveal.
        Assert.InRange(s.Limit, 5, 12);
        Assert.All(players, p =>
        {
            Assert.Equal(HandRules.InitialCards, p.Initial.Length);
            if (s.Phase == HandPhase.ChoosingReveal)
                Assert.Null(p.RevealedSlot);
            else
                Assert.InRange(p.RevealedSlot ?? -1, 0, HandRules.InitialCards - 1);
        });

        // INV-08: no máximo um ToActSeat, e ele pode agir.
        switch (s.Phase)
        {
            case HandPhase.Betting:
                var p1 = s.Players[s.ToActSeat!.Value];
                Assert.False(p1.Folded || p1.AllIn);
                Assert.NotNull(s.Betting);
                Assert.InRange(s.BettingRound ?? 0, 1, 2);
                // INV-07 durante a rodada: a aposta atual é a maior contribuição da rodada e ninguém passa dela.
                Assert.Equal(s.Betting!.CurrentBet, players.Max(p => p.RoundContrib));
                Assert.All(s.Betting.Acted, seat => Assert.True(s.Players.ContainsKey(seat))); // (pode incluir quem desistiu depois de agir)
                break;
            case HandPhase.HitOrStay:
                var p2 = s.Players[s.ToActSeat!.Value];
                Assert.False(p2.Folded || p2.Stayed);
                Assert.Null(s.Betting);
                break;
            default:
                Assert.Null(s.ToActSeat);
                Assert.Null(s.Betting);
                break;
        }
        if (s.Phase is not HandPhase.Betting)
            Assert.All(players, p => Assert.Equal(0, p.RoundContrib));

        // No Showdown todos que seguem na mão passaram pelas compras e pararam (W.O. em Pagamento pode vir antes delas).
        if (s.Phase == HandPhase.Showdown)
            Assert.All(players.Where(p => !p.Folded), p => Assert.True(p.Stayed));
    }

    /// <summary>Invariantes de transição: o que um comando aceito pode (e não pode) mudar.</summary>
    private static void CheckTransition(Executed step)
    {
        var (before, after) = (step.Before, step.Result.State);

        // Dados da mão nunca mudam.
        Assert.Equal((before.HandId, before.HandNumber, before.Ante, before.ButtonSeat, before.Limit),
            (after.HandId, after.HandNumber, after.Ante, after.ButtonSeat, after.Limit));
        Assert.Equal(before.ActionOrder, after.ActionOrder);

        // O turno só anda para frente; ganha id novo exatamente quando um TurnStarted é emitido.
        Assert.True(after.TurnId >= before.TurnId);
        var turns = step.Result.Events.OfType<TurnStarted>().ToList();
        Assert.Equal(turns.Count > 0, after.TurnId > before.TurnId);
        if (turns.Count > 0)
        {
            var started = turns[^1];
            Assert.Equal(after.TurnId, started.TurnId);
            Assert.Equal(step.NowMs + HandRules.TurnTimeoutMs, started.DeadlineMs); // servidor dono do tempo
            Assert.Equal((after.Phase, after.ToActSeat), (started.Phase, (int?)started.Seat));
        }

        var ended = step.Result.Events.OfType<BettingRoundEnded>().ToList();
        var returned = ended.SelectMany(e => e.UncalledReturned).ToDictionary(r => r.Seat, r => r.Amount);

        foreach (var (seat, was) in before.Players)
        {
            var now = after.Players[seat];
            var back = returned.GetValueOrDefault(seat);

            // Fichas só saem do stack para a contribuição; a única volta é a aposta não paga devolvida.
            Assert.Equal(was.Stack + was.HandContrib, now.Stack + now.HandContrib);
            Assert.True(now.Stack <= was.Stack + back);
            Assert.True(now.Initial.SequenceEqual(was.Initial));

            // Estados que só andam para frente.
            Assert.True(!was.Folded || now.Folded);
            Assert.True(!was.Stayed || now.Stayed);
            Assert.True(now.Hits.Length >= was.Hits.Length && now.Hits.Take(was.Hits.Length).SequenceEqual(was.Hits));
            if (was.RevealedSlot is not null)
                Assert.Equal(was.RevealedSlot, now.RevealedSlot);
        }

        // Cartas compradas saem do topo do baralho, uma por PlayerHit.
        var hits = step.Result.Events.OfType<PlayerHit>().ToList();
        Assert.Equal(before.Deck.Length - hits.Count, after.Deck.Length);
        Assert.True(before.Deck.Take(hits.Count).SequenceEqual(hits.Select(h => h.Card)));

        // Fim de rodada: sem contribuição pendente; potes = Σ contribuições; aposta não paga só volta ao maior contribuinte.
        foreach (var round in ended)
        {
            Assert.Equal(after.Players.Values.Sum(p => p.HandContrib), round.Pots.Sum(p => p.Amount)); // INV-03
            Assert.Equal(round.Pots, after.Pots);
            Assert.All(round.UncalledReturned, r => Assert.True(r.Amount > 0));
            Assert.True(round.UncalledReturned.Length <= 1);
        }

        // Ações de aposta: fichas adicionadas ≥ 0 e o evento bate com o estado.
        foreach (var bet in step.Result.Events.OfType<BetPlaced>())
            Assert.True(bet.ChipsAdded >= 0 && bet.Stack >= 0 && bet.RoundContrib >= 0);
    }
}
