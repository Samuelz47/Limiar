using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Table;

/// <summary>
/// CASH-06 (01 §10, 04 B1, D-305): resumo por assento congelado na liquidação — exemplos literais 1, 2 e 3,
/// W.O., <c>Σ net = 0</c>, <c>stackBeforePayout + received = stack</c>, congelamento frente a saída/recompra
/// posterior e limpeza na mão seguinte.
/// </summary>
public class SeatResultTests
{
    private sealed class FixedRandomSource(int value) : IRandomSource
    {
        public int NextInt(int maxExclusive) => value % maxExclusive;
    }

    private static EngineContext Rigged(int limit, sbyte[] deck) =>
        new(new FixedRandomSource(limit - 5), new RiggedDeckProvider(deck), TableKit.Now);

    private static TableResult SeatWithConfig(TableConfig config, params long[] stacks)
    {
        var state = TableState.Create(config);
        for (var i = 0; i < stacks.Length; i++)
            state = TableEngine.Apply(state, new SitDown(i, $"p{i}", stacks[i]), TableKit.Ctx()).Ok().State;
        state = state with { ButtonSeat = stacks.Length - 2 };
        return new TableResult(state, [], null);
    }

    private static void AssertInvariants(PotsAwarded awarded, HandState hand)
    {
        Assert.Equal(hand.ActionOrder, awarded.Results.Select(r => r.Seat));
        Assert.Equal(awarded.Results, hand.Results);
        Assert.Equal(0, awarded.Results.Sum(r => r.Net));
        var stacks = awarded.Stacks.ToDictionary(s => s.Seat, s => s.Amount);
        foreach (var r in awarded.Results)
        {
            Assert.Equal(r.Received - r.Contributed, r.Net);
            Assert.Equal(stacks[r.Seat], r.StackBeforePayout + r.Received);
            Assert.Equal(hand.Players[r.Seat].HandContrib, r.Contributed);
        }
    }

    [Fact]
    public void CASH_06_docs_01_example_1_side_pots_and_pot_win_with_net_loss()
    {
        // 01 §10 Exemplo 1: Ante 10, L = 10. Stacks: A=60, B=160, C=400, D=400.
        // Cartas: A=10 (4,3,3), B=9 (3,3,3), C=12 (4,4,4), D=7 (3,2,2).
        sbyte[] deck = [4, 3, 4, 3, 3, 3, 4, 2, 3, 3, 4, 2, .. Enumerable.Repeat((sbyte)1, 23)];
        var r = SeatWithConfig(new TableConfig(10, 60, 1000), 60, 160, 400, 400)
            .Start(Rigged(10, deck))
            .RevealAll()
            .Bet(BetAction.AllIn)        // A: +50 (contrib 60)
            .Bet(BetAction.AllIn)        // B: +150 (contrib 160)
            .Bet(BetAction.Raise, 250)   // C: +250 (contrib 260)
            .Bet(BetAction.Call)         // D: +250 (contrib 260)
            .Decide(HitDecision.Stay)    // A
            .Decide(HitDecision.Stay)    // B
            .Decide(HitDecision.Stay)    // C
            .Decide(HitDecision.Stay)    // D
            .Bet(BetAction.Check)        // C
            .Bet(BetAction.Check);       // D

        Assert.Equal(10, r.Hand().Limit);
        var awarded = r.Single<PotsAwarded>();
        AssertInvariants(awarded, r.Hand());

        Assert.Equal([
            new SeatResult(0, 60, 240, 0, SeatOutcome.Win),
            new SeatResult(1, 160, 300, 0, SeatOutcome.Win),
            new SeatResult(2, 260, 0, 140, SeatOutcome.Loss),
            new SeatResult(3, 260, 200, 140, SeatOutcome.Win), // ganha pote paralelo 2, mas net = -60
        ], awarded.Results.ToArray());

        Assert.Equal(180, awarded.Results[0].Net);
        Assert.Equal(140, awarded.Results[1].Net);
        Assert.Equal(-260, awarded.Results[2].Net);
        Assert.Equal(-60, awarded.Results[3].Net);
    }

    [Fact]
    public void CASH_06_docs_01_example_2_fold_odd_chip_split_and_win_with_side_pot()
    {
        // 01 §10 Exemplo 2: Ante 5, L = 8. A=45, B=120, C=200, D=200, E=100 (contribui 25 e desiste).
        // Cartas: A=7+1=8 (4 cartas), B=7+1=8 (4 cartas), C=10 (bust), D=9 (bust), E=6 (fold).
        sbyte[] deck = [3, 3, 4, 3, 2, 2, 2, 3, 3, 2, 2, 2, 3, 3, 2, 1, 1, .. Enumerable.Repeat((sbyte)2, 18)];
        var r = SeatWithConfig(new TableConfig(5, 25, 1000), 45, 120, 200, 200, 100)
            .Start(Rigged(8, deck))
            .RevealAll()
            .Bet(BetAction.Check)        // A
            .Bet(BetAction.Check)        // B
            .Bet(BetAction.Check)        // C
            .Bet(BetAction.Check)        // D
            .Bet(BetAction.Bet, 20)      // E: +20 (contrib 25)
            .Bet(BetAction.AllIn)        // A: +40 (contrib 45)
            .Bet(BetAction.AllIn)        // B: +115 (contrib 120)
            .Bet(BetAction.AllIn)        // C: +195 (contrib 200)
            .Bet(BetAction.AllIn)        // D: +195 (contrib 200)
            .Bet(BetAction.Fold)         // E: desiste com contrib 25
            .Decide(HitDecision.Hit)     // A puxa 1 -> 8 (4 cartas)
            .Decide(HitDecision.Hit)     // B puxa 1 -> 8 (4 cartas)
            .Decide(HitDecision.Stay)    // C para (10, bust)
            .Decide(HitDecision.Stay)    // D para (9, bust)
            .Decide(HitDecision.Stay)    // A para
            .Decide(HitDecision.Stay);   // B para -> todos all-in, vai direto ao showdown

        Assert.Equal(8, r.Hand().Limit);
        var awarded = r.Single<PotsAwarded>();
        AssertInvariants(awarded, r.Hand());

        Assert.Equal([
            new SeatResult(0, 45, 103, 0, SeatOutcome.Split),  // só ganhou em divisão (ficha ímpar), net = +58
            new SeatResult(1, 120, 327, 0, SeatOutcome.Win),   // dividiu principal + venceu paralelo 1 sozinho, net = +207
            new SeatResult(2, 200, 160, 0, SeatOutcome.Win),   // venceu paralelo 2 sozinho, net = -40
            new SeatResult(3, 200, 0, 0, SeatOutcome.Loss),    // net = -200
            new SeatResult(4, 25, 0, 75, SeatOutcome.Fold),    // net = -25
        ], awarded.Results.ToArray());

        Assert.Equal(58, awarded.Results[0].Net);
        Assert.Equal(207, awarded.Results[1].Net);
        Assert.Equal(-40, awarded.Results[2].Net);
        Assert.Equal(-200, awarded.Results[3].Net);
        Assert.Equal(-25, awarded.Results[4].Net);
    }

    [Fact]
    public void CASH_06_docs_01_example_3_uncalled_bet_return_is_excluded_from_contributed()
    {
        // 01 §10 Exemplo 3: Ante 10, L = 10. C aposta 300, D (stack 120 após ante) dá all-in de 120, A e B desistem.
        // 180 voltam para C antes de BuildPots; contributed de C é 130 (não 310) e stackBeforePayout inclui os 180.
        sbyte[] deck = [2, 2, 4, 2, 2, 2, 3, 2, 2, 2, 3, 2, .. Enumerable.Repeat((sbyte)1, 23)];
        var r = SeatWithConfig(new TableConfig(10, 100, 1000), 500, 500, 500, 130)
            .Start(Rigged(10, deck))
            .RevealAll()
            .Bet(BetAction.Check).Bet(BetAction.Check).Bet(BetAction.Check).Bet(BetAction.Check)
            .Decide(HitDecision.Stay).Decide(HitDecision.Stay).Decide(HitDecision.Stay).Decide(HitDecision.Stay)
            .Bet(BetAction.Check)        // A
            .Bet(BetAction.Check)        // B
            .Bet(BetAction.Bet, 300)     // C aposta 300
            .Bet(BetAction.AllIn)        // D all-in de 120
            .Bet(BetAction.Fold)         // A desiste
            .Bet(BetAction.Fold);        // B desiste -> 180 voltam para C

        var roundEnd = r.Single<BettingRoundEnded>();
        Assert.Equal([new SeatAmount(2, 180)], roundEnd.UncalledReturned.ToArray());

        var awarded = r.Single<PotsAwarded>();
        AssertInvariants(awarded, r.Hand());

        Assert.Equal([
            new SeatResult(0, 10, 0, 490, SeatOutcome.Fold),
            new SeatResult(1, 10, 0, 490, SeatOutcome.Fold),
            new SeatResult(2, 130, 280, 370, SeatOutcome.Win),
            new SeatResult(3, 130, 0, 0, SeatOutcome.Loss),
        ], awarded.Results.ToArray());
    }

    [Fact]
    public void CASH_06_walk_over_with_uncalled_return_and_results_stay_frozen_until_cleanup()
    {
        var r = TableKit.Seated(400, 1000, 1000, 1000)
            .Start()
            .RevealAll()
            .Bet(BetAction.Bet, 50)
            .Bet(BetAction.Fold)
            .Bet(BetAction.Fold)
            .Bet(BetAction.Fold);

        var awarded = r.Single<PotsAwarded>();
        Assert.True(awarded.ByForfeit);
        AssertInvariants(awarded, r.Hand());
        Assert.Equal([
            new SeatResult(0, 10, 40, 390, SeatOutcome.Win),
            new SeatResult(1, 10, 0, 990, SeatOutcome.Fold),
            new SeatResult(2, 10, 0, 990, SeatOutcome.Fold),
            new SeatResult(3, 10, 0, 990, SeatOutcome.Fold),
        ], awarded.Results.ToArray());

        var frozen = r.Hand().Results;

        // Saída, entrada e recompra posteriores na mesma mão liquidada não alteram o resumo congelado.
        r = r.Then(new LeaveTable(1)).Ok();
        r = r.Then(new SitDown(4, "p4", 500)).Ok();
        r = r.Then(new Rebuy(4, 200)).Ok();
        Assert.Equal(frozen, r.Hand().Results);
        Assert.DoesNotContain(r.Hand().Results, x => x.Seat == 4);

        // Limpeza remove a mão e o resumo; mão seguinte nasce com Results vazio.
        r = r.Then(new HandCleanup()).Ok();
        Assert.Null(r.State.Hand);

        r = r.Start();
        Assert.True(r.Hand().Results.IsEmpty);
    }
}
