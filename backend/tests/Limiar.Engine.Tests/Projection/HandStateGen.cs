using System.Collections.Immutable;
using Limiar.Engine.Cards;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Projection;

/// <summary>
/// Gera uma <see cref="HandState"/> reprodutível por seed cobrindo todas as fases da mão.
/// Distribuição e revelação passam pelo <see cref="HandEngine"/> real (baralho embaralhado de
/// verdade). As fases que o motor ainda não implementa (Apostas, Compras, Showdown, Pagamento:
/// M1-T4/T5/T8) são simuladas com <c>with</c> respeitando as regras que a projeção lê: compras
/// saem do topo do baralho, fichas só passam de stack para contribuição, desistente não compra.
/// Quando o motor cobrir essas fases, o simulador (M1-T12, INV-12) passa a exercitar a projeção
/// sobre estados 100% reais.
/// </summary>
internal static class HandStateGen
{
    /// <summary>Estágios gerados. Pesos iguais; <see cref="Stage.Forfeit"/> = mão encerrada por W.O.</summary>
    public enum Stage { Dealt, PartialChoice, Betting1, HitOrStay, Betting2, Showdown, Payout, Complete, Forfeit }

    public static HandState Generate(ulong seed) => Generate(seed, out _);

    public static HandState Generate(ulong seed, out Stage stage)
    {
        var script = new SeededRandomSource(seed ^ 0x5EA7_71E3_0000_0000UL);
        var ctx = EngineContext.Create(new SeededRandomSource(seed));

        var count = 4 + script.NextInt(3);
        var seats = Enumerable.Range(0, HandRules.SeatCount).OrderBy(_ => script.NextInt(1 << 20)).Take(count).Order().ToArray();
        var ante = 5L * (1 + script.NextInt(4));
        var setup = Setup(script.NextInt(HandRules.SeatCount), ante,
            seats.Select(s => (s, 1 + (long)script.NextInt(800))).ToArray());
        var state = HandEngine.Start(setup, ctx).State;

        stage = (Stage)script.NextInt(Enum.GetValues<Stage>().Length);
        if (stage == Stage.Dealt)
            return state;

        if (stage == Stage.PartialChoice)
        {
            // Alguns escolhem (e alguns trocam de ideia); ao menos 1 fica sem escolher: a janela segue aberta.
            var choosers = state.ActionOrder.Where(_ => script.NextInt(2) == 0).Take(state.ActionOrder.Length - 1).ToArray();
            foreach (var seat in choosers)
                for (var k = 0; k <= script.NextInt(2); k++)
                    state = HandEngine.Apply(state, new ChooseReveal(seat, script.NextInt(3)), ctx).State;
            return state;
        }

        // Revelação: uns escolhem, o resto cai no timeout (slot aleatório).
        foreach (var seat in state.ActionOrder.Where(_ => script.NextInt(3) != 0))
            state = HandEngine.Apply(state, new ChooseReveal(seat, script.NextInt(3)), ctx).State;
        if (state.Phase == HandPhase.ChoosingReveal)
            state = HandEngine.Apply(state, new TurnTimeout(state.TurnId), ctx).State;

        state = Bet(state, script, round: 1, allowFoldToOne: stage == Stage.Forfeit);
        if (stage is Stage.Betting1)
            return state;
        if (stage == Stage.Forfeit)
            return FoldAllButOne(state, script) with { Phase = script.NextInt(2) == 0 ? HandPhase.Payout : HandPhase.Complete };

        state = Hits(state, script);
        if (stage is Stage.HitOrStay)
            return state;

        state = Bet(state, script, round: 2, allowFoldToOne: false);
        if (stage is Stage.Betting2)
            return state;

        var end = stage switch
        {
            Stage.Showdown => HandPhase.Showdown,
            Stage.Payout => HandPhase.Payout,
            _ => HandPhase.Complete,
        };
        return state with { Phase = end, BettingRound = null, ToActSeat = null, TurnDeadlineMs = 0 };
    }

    /// <summary>Rodada de apostas simulada: contribuições, all-ins e folds (sempre sobram ≥ 2, salvo W.O.).</summary>
    private static HandState Bet(HandState state, SeededRandomSource script, int round, bool allowFoldToOne)
    {
        var players = state.Players;
        foreach (var seat in state.ActionOrder)
        {
            var p = players[seat];
            if (p.Folded || p.AllIn) continue;
            var active = players.Values.Count(x => !x.Folded);
            var roll = script.NextInt(10);
            if (roll < 2 && (active > 2 || allowFoldToOne && active > 1))
            {
                players = players.SetItem(seat, p with { Folded = true, RoundContrib = 0 });
                continue;
            }
            var amount = roll == 9 ? p.Stack : Math.Min(p.Stack, state.Ante * script.NextInt(4));
            players = players.SetItem(seat, p with
            {
                Stack = p.Stack - amount,
                HandContrib = p.HandContrib + amount,
                RoundContrib = amount,
                AllIn = p.Stack == amount,
            });
        }

        var toAct = state.ActionOrder.Where(s => !players[s].Folded && !players[s].AllIn).ToArray();
        return state with
        {
            Players = players,
            Phase = HandPhase.Betting,
            BettingRound = round,
            ToActSeat = toAct.Length == 0 ? null : toAct[script.NextInt(toAct.Length)],
            TurnId = state.TurnId + 1 + script.NextInt(5),
            TurnDeadlineMs = state.TurnDeadlineMs + 10_000,
        };
    }

    /// <summary>Compras simuladas: voltas de Puxar/Parar com cartas do topo do baralho, até todos pararem ou o baralho acabar.</summary>
    private static HandState Hits(HandState state, SeededRandomSource script)
    {
        var players = state.Players.ToDictionary(kv => kv.Key, kv => kv.Value with { RoundContrib = 0 });
        var deck = state.Deck;
        var turns = script.NextInt(20);
        for (var t = 0; t < turns && deck.Length > 0; t++)
        {
            var open = state.ActionOrder.Where(s => !players[s].Folded && !players[s].Stayed).ToArray();
            if (open.Length == 0) break;
            var seat = open[t % open.Length];
            var p = players[seat];
            if (script.NextInt(3) == 0)
                players[seat] = p with { Stayed = true };
            else
            {
                players[seat] = p with { Hits = p.Hits.Add(deck[0]) };
                deck = deck.RemoveAt(0);
            }
        }

        var pending = state.ActionOrder.Where(s => !players[s].Folded && !players[s].Stayed).ToArray();
        return state with
        {
            Players = players.ToImmutableDictionary(),
            Deck = deck,
            Phase = HandPhase.HitOrStay,
            BettingRound = null,
            ToActSeat = pending.Length == 0 ? null : pending[0],
            TurnId = state.TurnId + 1,
        };
    }

    private static HandState FoldAllButOne(HandState state, SeededRandomSource script)
    {
        var alive = state.ActionOrder.Where(s => !state.Players[s].Folded).ToArray();
        var winner = alive[script.NextInt(alive.Length)];
        var players = state.Players;
        foreach (var seat in alive.Where(s => s != winner))
            players = players.SetItem(seat, players[seat] with { Folded = true });
        return state with { Players = players, BettingRound = null, ToActSeat = null, TurnDeadlineMs = 0 };
    }

    /// <summary>Total de cartas do estado: baralho + iniciais + compradas (INV-05).</summary>
    public static ImmutableArray<Card> AllCards(HandState s) =>
        [.. s.Deck, .. s.Players.Values.SelectMany(p => p.Initial.Concat(p.Hits))];
}
