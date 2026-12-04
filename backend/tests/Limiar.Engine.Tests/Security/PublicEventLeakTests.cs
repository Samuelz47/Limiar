using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Engine.Tests.Projection;

namespace Limiar.Engine.Tests.Security;

/// <summary>
/// Revisão de segurança do engine (M1-T15): ausência de dados ocultos nos eventos públicos, verificada por
/// <b>não-interferência</b> sobre mãos completas dirigidas pela <see cref="TableEngine"/>.
/// <para>
/// Cada mão roda duas vezes com o mesmo roteiro e o mesmo RNG do motor. Na 2ª, as cartas iniciais que
/// ficaram fechadas são embaralhadas entre si (mesmo multiconjunto, mesmas cartas reveladas e compradas).
/// O roteiro decide só com informação pública (fase, vez, <see cref="LegalActions"/>, quem já escolheu),
/// como um cliente. Então, até o <see cref="ShowdownRevealed"/> (ou a mão inteira, se acabou por W.O.):
/// </para>
/// <list type="number">
/// <item>todo evento público (sem <see cref="IContainsHiddenInfo"/>) é idêntico campo a campo;</item>
/// <item>o <c>ToString()</c> de <b>todo</b> evento e da <see cref="HandState"/> é idêntico (o que iria para
/// um log não depende de carta fechada, 04 A2.3);</item>
/// <item>o showdown só existe com ≥ 2 não desistentes, mostra exatamente eles, e W.O. nunca mostra cartas.</item>
/// </list>
/// </summary>
public class PublicEventLeakTests
{
    private const int Hands = 3_000;
    private const long Now = 1_796_320_800_000;
    private static readonly TableConfig Config = new(10, 200, 1000);

    private enum Ending { Forfeit, Showdown }

    [Fact]
    public void Public_events_and_logs_do_not_depend_on_closed_cards()
    {
        var endings = new Dictionary<Ending, int>();
        int perturbed = 0, dealtDiffers = 0, removals = 0, timeouts = 0, revealForfeits = 0;

        for (ulong seed = 1; seed <= Hands; seed++)
        {
            var deck = ShuffledValues(seed);
            var first = Run(seed, deck);
            var other = PermuteClosed(deck, first.Final, new SeededRandomSource(seed * 7919));
            if (!other.SequenceEqual(deck)) perturbed++;
            var second = Run(seed, other);

            var ending = CheckShowdown(seed, first);
            endings[ending] = endings.GetValueOrDefault(ending) + 1;
            removals += first.Events.OfType<PlayerRemoved>().Count();
            timeouts += first.Events.OfType<AutoActionTaken>().Count();
            // Saída durante a janela de escolha: a carta de quem saiu também é revelada (INV-09, SEC-M1-04).
            revealForfeits += first.Events.TakeWhile(e => e is not CardsRevealed).OfType<PlayerForfeited>().Count();

            // O showdown (ou a falta dele) acontece no mesmo ponto: depende só de folds, que são públicos.
            var cut = first.Events.FindIndex(e => e is ShowdownRevealed);
            Assert.Equal(cut, second.Events.FindIndex(e => e is ShowdownRevealed));
            if (cut < 0)
                Assert.Equal(first.Events.Count, second.Events.Count);
            var upTo = cut < 0 ? first.Events.Count : cut;

            Assert.Equal(first.AfterDeal.ToString(), second.AfterDeal.ToString());
            foreach (var seat in first.AfterDeal.ActionOrder)
                Assert.Equal(first.AfterDeal.Players[seat].ToString(), second.AfterDeal.Players[seat].ToString());

            for (var i = 0; i < upTo; i++)
            {
                var (a, b) = (first.Events[i], second.Events[i]);
                Assert.True(a.ToString() == b.ToString(), $"seed={seed} evento #{i}: o texto de log mudou.\n{a}\n{b}");
                if (a is CardsDealt da)
                {
                    var db = Assert.IsType<CardsDealt>(b);
                    Assert.Equal(da.DeckCount, db.DeckCount);
                    if (ViewDump.Of(da) != ViewDump.Of(db)) dealtDiffers++;
                    continue;
                }
                var (pa, pb) = (ViewDump.Of(a), ViewDump.Of(b));
                Assert.True(pa == pb, $"seed={seed} evento #{i} ({a.GetType().Name}) mudou ao trocar cartas fechadas.\n{pa}\n{pb}");
            }
        }

        // O roteiro cobre todos os finais e a perturbação troca de fato informação oculta.
        foreach (var e in Enum.GetValues<Ending>())
            Assert.True(endings.GetValueOrDefault(e) > Hands / 50, $"Final {e} pouco exercitado: {endings.GetValueOrDefault(e)}");
        Assert.True(perturbed > Hands * 0.9, $"Perturbação trivial demais: {perturbed}/{Hands}");
        Assert.True(dealtDiffers > Hands * 0.9, $"A troca não chegou às cartas fechadas: {dealtDiffers}/{Hands}");
        Assert.True(removals > Hands / 20, $"Remoções (Forfeit) pouco exercitadas: {removals}");
        Assert.True(timeouts > Hands / 5, $"Timeouts pouco exercitados: {timeouts}");
        Assert.True(revealForfeits > Hands / 50, $"Saídas na janela de escolha pouco exercitadas: {revealForfeits}");
    }

    /// <summary>Showdown só com ≥ 2 não desistentes, mostra exatamente eles; W.O. não mostra nada (PROJ-03/04 no engine).</summary>
    private static Ending CheckShowdown(ulong seed, Played run)
    {
        var live = run.Final.PlayersInOrder.Where(p => !p.Folded).Select(p => p.Seat).ToArray();
        var awarded = Assert.Single(run.Events.OfType<PotsAwarded>());
        var showdown = run.Events.OfType<ShowdownRevealed>().ToArray();

        if (live.Length == 1)
        {
            Assert.True(awarded.ByForfeit, $"seed={seed}: 1 sobrevivente sem W.O.");
            Assert.Empty(showdown);
            return Ending.Forfeit;
        }

        Assert.False(awarded.ByForfeit);
        var hands = Assert.Single(showdown).Hands;
        Assert.Equal(live, hands.Select(h => h.Seat).ToArray());
        return Ending.Showdown;
    }

    // ------------------------------------------------------------------ roteiro (só informação pública)

    private sealed record Played(List<DomainEvent> Events, HandState AfterDeal, HandState Final);

    private static Played Run(ulong seed, sbyte[] deck)
    {
        var script = new SeededRandomSource(seed);
        var ctx = new EngineContext(new SeededRandomSource(seed ^ 0x5EC0_5EC0), new RiggedDeckProvider(deck), Now);
        var players = 4 + script.NextInt(3);

        var state = TableState.Create(Config);
        for (var i = 0; i < players; i++)
        {
            // Stacks variados para gerar all-ins e potes paralelos.
            var stack = Config.MinBuyIn + 50L * script.NextInt(17);
            state = Apply(state, new SitDown(i, $"p{i}", stack, IsBot: i % 2 == 1), ctx, null).State;
        }

        var events = new List<DomainEvent>();
        var start = Apply(state, new StartHand(new Guid((int)seed, 0, 0, new byte[8])), ctx, events);
        var afterDeal = start.State.Hand!;
        state = start.State;

        for (var step = 0; state.Phase == TablePhase.InHand; step++)
        {
            Assert.True(step < 1_000, $"seed={seed}: a mão não terminou.");
            state = Apply(state, NextCommand(state, script), ctx, events).State;
        }

        return new Played(events, afterDeal, state.Hand!);
    }

    private static TableResult Apply(TableState state, TableCommand cmd, EngineContext ctx, List<DomainEvent>? events)
    {
        var r = TableEngine.Apply(state, cmd, ctx);
        Assert.True(r.Ok, $"Comando {cmd} recusado: {r.Error}/{r.HandError}");
        events?.AddRange(r.Events);
        return r;
    }

    private static TableCommand NextCommand(TableState table, SeededRandomSource script)
    {
        var hand = table.Hand!;

        // Saída no meio da mão (Forfeit) de quem ainda está sentado.
        if (script.NextInt(40) == 0)
        {
            var seated = hand.ActionOrder.Where(s => table.Seats[s]!.Status != SeatStatus.Leaving).ToArray();
            if (seated.Length > 0)
                return new LeaveTable(seated[script.NextInt(seated.Length)]);
        }

        switch (hand.Phase)
        {
            case HandPhase.ChoosingReveal:
            {
                var pending = hand.PlayersInOrder.Where(p => !p.Folded && p.ChosenSlot is null).ToArray();
                if (pending.Length == 0 || script.NextInt(6) == 0)
                    return new PlayHand(new TurnTimeout(hand.TurnId));
                var who = pending[script.NextInt(pending.Length)];
                return new PlayHand(new ChooseReveal(who.Seat, script.NextInt(HandRules.InitialCards)));
            }
            case HandPhase.Betting:
            {
                var seat = hand.ToActSeat!.Value;
                if (script.NextInt(15) == 0)
                    return new PlayHand(new TurnTimeout(hand.TurnId));
                var (action, amount) = PickBet(BettingRules.Legal(hand, seat)!, script);
                return new PlayHand(new PlaceBet(seat, hand.TurnId, action, amount));
            }
            case HandPhase.HitOrStay:
            {
                var seat = hand.ToActSeat!.Value;
                if (script.NextInt(15) == 0)
                    return new PlayHand(new TurnTimeout(hand.TurnId));
                var decision = script.NextInt(5) < 3 ? HitDecision.Hit : HitDecision.Stay;
                return new PlayHand(new HitOrStay(seat, hand.TurnId, decision));
            }
            default:
                throw new InvalidOperationException($"Fase inesperada com a mesa em mão: {hand.Phase}");
        }
    }

    private static (BetAction, long?) PickBet(LegalActions legal, SeededRandomSource script)
    {
        var options = new List<(BetAction, long?)>();
        if (legal.CanCheck) options.Add((BetAction.Check, null));
        if (legal.CanFold) options.Add((BetAction.Fold, null));
        if (legal.CallAmount > 0) options.Add((BetAction.Call, null));
        if (legal.AllInAmount is not null && script.NextInt(4) == 0) options.Add((BetAction.AllIn, null));
        if (legal is { MinBet: { } minBet, MaxRaiseTo: { } maxBet })
            options.Add((BetAction.Bet, minBet + script.NextInt((int)(maxBet - minBet + 1))));
        if (legal is { MinRaiseTo: { } minTo, MaxRaiseTo: { } maxTo })
            options.Add((BetAction.Raise, minTo + script.NextInt((int)(maxTo - minTo + 1))));
        return options[script.NextInt(options.Count)];
    }

    // ------------------------------------------------------------------ baralhos

    private static sbyte[] ShuffledValues(ulong seed) =>
        [.. new ShuffledDeckProvider(new SeededRandomSource(seed * 104_729 + 1)).NewDeck().Select(c => c.Value)];

    /// <summary>
    /// Embaralha entre si os valores das posições do baralho que viraram cartas iniciais <b>fechadas</b>
    /// (não reveladas) na 1ª execução. Distribuição: 3 voltas na ordem de ação (01 §5 passo 3).
    /// </summary>
    private static sbyte[] PermuteClosed(sbyte[] deck, HandState final, IRandomSource rng)
    {
        var n = final.ActionOrder.Length;
        var positions = new List<int>();
        for (var i = 0; i < n; i++)
        {
            var p = final.Players[final.ActionOrder[i]];
            for (var slot = 0; slot < HandRules.InitialCards; slot++)
                if (slot != p.RevealedSlot)
                    positions.Add(slot * n + i);
        }

        var values = positions.Select(pos => deck[pos]).ToArray();
        for (var i = values.Length - 1; i > 0; i--)
        {
            var j = rng.NextInt(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }

        var result = (sbyte[])deck.Clone();
        for (var k = 0; k < positions.Count; k++)
            result[positions[k]] = values[k];
        return result;
    }
}
