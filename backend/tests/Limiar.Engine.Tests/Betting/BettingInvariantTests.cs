using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Rng;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Betting.BetKit;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Betting;

/// <summary>
/// Sequências aleatórias de ações (legais e ilegais) nas duas rodadas de aposta, 2.000 seeds.
/// Verifica INV-01, INV-03, INV-04, INV-07, INV-08, determinismo e que comando inválido não muda o estado.
/// (Os testes de propriedade completos com FsCheck são M1-T13.)
/// </summary>
public class BettingInvariantTests
{
    private const int Seeds = 2_000;

    private static (string Log, HandPhase End) Play(ulong seed)
    {
        var script = new SeededRandomSource(seed ^ 0x5EED_BE75UL);
        var ctx = EngineContext.Create(new SeededRandomSource(seed), Now);

        var count = 4 + script.NextInt(3);
        var seats = Enumerable.Range(0, 6).OrderBy(_ => script.NextInt(1000)).Take(count).Order().ToArray();
        var ante = 5L * (1 + script.NextInt(4));
        var setup = Setup(script.NextInt(6), ante,
            seats.Select(s => (s, script.NextInt(4) == 0 ? 1 + script.NextInt(3 * (int)ante) : 1L + script.NextInt(600))).ToArray());
        var total = setup.Participants.Sum(p => p.Stack);

        var r = HandEngine.Start(setup, ctx).Ok();
        r = HandEngine.Apply(r.State, new TurnTimeout(r.State.TurnId), ctx).Ok();
        var log = new List<string> { Dump(r) };

        var steps = 0;
        while (true)
        {
            Check(r, total);
            if (r.State.Phase == HandPhase.HitOrStay)
            {
                var decision = script.NextInt(3) == 0 ? HitDecision.Hit : HitDecision.Stay;
                r = HandEngine.Apply(r.State, new HitOrStay(r.State.ToActSeat!.Value, r.State.TurnId, decision), ctx).Ok();
                log.Add(Dump(r));
                continue;
            }
            if (r.State.Phase != HandPhase.Betting)
                break;
            Assert.True(++steps < 500, "rodada de apostas não terminou");

            var cmd = RandomCommand(r.State, script);
            var input = r.State;
            var inputDump = Dump(input);
            var next = HandEngine.Apply(input, cmd, ctx);
            Assert.Equal(inputDump, Dump(input)); // a entrada nunca muda
            if (!next.Ok)
            {
                Assert.Same(input, next.State);
                Assert.Empty(next.Events);
                continue;
            }
            r = next;
            log.Add($"{cmd}\n{Dump(r)}");
        }

        Assert.Contains(r.State.Phase, new[] { HandPhase.Showdown, HandPhase.Payout });
        Assert.Equal(r.State.Phase == HandPhase.Payout, r.State.Players.Values.Count(p => !p.Folded) == 1);
        return (string.Join("\n---\n", log), r.State.Phase);
    }

    private static EngineCommand RandomCommand(HandState s, IRandomSource rng)
    {
        var seat = s.ToActSeat!.Value;
        var legal = BettingRules.Legal(s, seat)!;
        var turnId = rng.NextInt(20) == 0 ? s.TurnId - 1 : s.TurnId;
        if (rng.NextInt(15) == 0)
            return new TurnTimeout(turnId);
        if (rng.NextInt(20) == 0)
            seat = s.ActionOrder[rng.NextInt(s.ActionOrder.Length)];

        var action = (BetAction)rng.NextInt(6);
        long? amount = rng.NextInt(6) switch
        {
            0 => null,
            1 => legal.MinBet,
            2 => legal.MinRaiseTo,
            3 => legal.MaxRaiseTo,
            _ => rng.NextInt((int)(s.Players[seat].Stack + s.Players[seat].RoundContrib) + 20) - 5,
        };
        if (action is not (BetAction.Bet or BetAction.Raise) && rng.NextInt(5) != 0)
            amount = null;
        return new PlaceBet(seat, turnId, action, amount);
    }

    private static void Check(EngineResult r, long total)
    {
        var s = r.State;
        Assert.Equal(total, s.TotalChips); // INV-01
        Assert.All(s.Players.Values, p =>
        {
            Assert.True(p.Stack >= 0 && p.RoundContrib >= 0 && p.HandContrib >= p.RoundContrib); // INV-04
            Assert.Equal(p.Stack == 0, p.AllIn);
        });

        if (s.Phase == HandPhase.Betting)
        {
            // INV-08: um jogador da vez, não desistente e não all-in.
            var p = s.Players[s.ToActSeat!.Value];
            Assert.False(p.Folded);
            Assert.False(p.AllIn);
            var legal = BettingRules.Legal(s, p.Seat)!;
            Assert.NotEqual(legal.CanCheck, legal.CanFold); // D-006
            Assert.Equal(new TurnStarted(s.TurnId, p.Seat, HandPhase.Betting, s.BettingRound, s.TurnDeadlineMs),
                r.Events.OfType<TurnStarted>().Last());
        }

        foreach (var ended in r.Events.OfType<BettingRoundEnded>())
        {
            // INV-03 e INV-07 no fim da rodada.
            Assert.Equal(s.Players.Values.Sum(p => p.HandContrib), ended.Pots.Sum(p => p.Amount));
            Assert.All(ended.Pots, pot => Assert.All(pot.EligibleSeats, e => Assert.False(s.Players[e].Folded)));
            Assert.All(s.Players.Values, p => Assert.Equal(0, p.RoundContrib));
        }
    }

    [Fact]
    public void Random_betting_keeps_invariants_and_always_finishes()
    {
        var ends = new HashSet<HandPhase>();
        for (ulong seed = 0; seed < Seeds; seed++)
            ends.Add(Play(seed).End);
        Assert.Equal([HandPhase.Showdown, HandPhase.Payout], ends.Order()); // cobre showdown e W.O.
    }

    [Fact]
    public void Betting_is_deterministic()
    {
        for (ulong seed = 0; seed < 300; seed++)
            Assert.Equal(Play(seed), Play(seed));
    }

    [Fact]
    public void INV_07_round_closes_only_when_every_active_player_matched_the_current_bet()
    {
        // Em toda saída de Betting, os não desistentes não all-in tinham colocado exatamente currentBet
        // (reconstruído pelos BetPlaced da rodada, antes da devolução da aposta não paga).
        for (ulong seed = 0; seed < 500; seed++)
        {
            var script = new SeededRandomSource(seed);
            var r = Round1(10, 400, 300, 200, 100, 50);
            var contrib = new Dictionary<int, long>();
            var currentBet = 0L;
            while (r.State.Phase == HandPhase.Betting)
            {
                var next = HandEngine.Apply(r.State, RandomCommand(r.State, script), Ctx());
                if (!next.Ok) continue;
                foreach (var bp in next.Events.OfType<BetPlaced>())
                {
                    contrib[bp.Seat] = bp.RoundContrib;
                    currentBet = bp.CurrentBet;
                }
                r = next;
            }
            var live = r.State.Players.Values.Where(p => !p.Folded && !p.AllIn && contrib.ContainsKey(p.Seat)).ToList();
            Assert.NotEqual(HandPhase.Betting, r.State.Phase);
            Assert.All(live, p => Assert.Equal(currentBet, contrib[p.Seat]));
        }
    }

    [Fact]
    public void Same_input_twice_gives_identical_output()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        var cmd = Cmd(r.State, BetAction.Bet, 40);
        Assert.Equal(Dump(HandEngine.Apply(r.State, cmd, Ctx())), Dump(HandEngine.Apply(r.State, cmd, Ctx())));
    }
}
