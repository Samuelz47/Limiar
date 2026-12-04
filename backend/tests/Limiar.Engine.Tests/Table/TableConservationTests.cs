using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Table;

/// <summary>
/// Propriedade (regra de ouro 6, INV-02 no nível do engine): mesa com entradas, saídas, recompras e
/// estouros de tempo aleatórios. Depois de todo comando, Σ fichas na mesa == Σ buy-ins + Σ recompras − Σ cash-outs,
/// nenhum stack negativo, e ninguém fica na mesa com 2 strikes.
/// </summary>
public class TableConservationTests
{
    [Fact]
    public void Chips_are_conserved_through_random_churn_timeouts_and_rebuys()
    {
        for (ulong seed = 1; seed <= 150; seed++)
            RunTable(seed);
    }

    private static void RunTable(ulong seed)
    {
        var dice = new SeededRandomSource(seed * 7919);
        var engineRng = new SeededRandomSource(seed);
        var now = TableKit.Now;
        var state = TableState.Create(TableKit.Rookie);
        long chipsIn = 0, chipsOut = 0;
        var nextPlayer = 0;

        TableResult Do(TableCommand cmd)
        {
            now += 1_000;
            var r = TableEngine.Apply(state, cmd, EngineContext.Create(engineRng, now));
            foreach (var e in r.Events)
            {
                switch (e)
                {
                    case PlayerSeated s: chipsIn += s.Stack; break;
                    case PlayerRebought b: chipsIn += b.Amount; break;
                    case PlayerRemoved x: chipsOut += x.CashOut; break;
                }
            }
            state = r.State;
            Assert.Equal(chipsIn - chipsOut, state.ChipsOnTable);
            Assert.All(state.Occupied, s => Assert.True(s.Stack >= 0));
            Assert.All(state.Occupied.Where(s => s.Status != SeatStatus.Leaving), s => Assert.True(s.AfkStrikes < TableRules.MaxAfkStrikes));
            if (state.Hand is { } h)
                Assert.All(h.Players.Values, p => Assert.True(p.Stack >= 0 && p.HandContrib >= 0));
            return r;
        }

        void SitSomeone()
        {
            var empty = Enumerable.Range(0, 6).Where(i => state.Seats[i] is null).ToList();
            if (empty.Count == 0) return;
            var buyIn = 200 + 10 * dice.NextInt(81);
            Do(new SitDown(empty[dice.NextInt(empty.Count)], $"p{nextPlayer++}", buyIn)).Ok();
        }

        for (var i = 0; i < 4; i++) SitSomeone();

        var hands = 0;
        for (var step = 0; step < 4_000 && hands < 20; step++)
        {
            var roll = dice.NextInt(100);
            var seated = state.Occupied.Where(s => s.Status != SeatStatus.Leaving).ToList();

            if (roll < 2 && seated.Count > 0)
            {
                Do(new LeaveTable(seated[dice.NextInt(seated.Count)].Seat)).Ok();
                continue;
            }
            if (roll < 4)
            {
                SitSomeone();
                continue;
            }

            switch (state.Phase)
            {
                case TablePhase.WaitingForPlayers:
                    foreach (var s in state.Occupied.Where(s => s.Status == SeatStatus.SittingOut).ToList())
                    {
                        if (dice.NextInt(2) == 0) Do(new Rebuy(s.Seat, 200 + 10 * dice.NextInt(81))).Ok();
                        else { now = Math.Max(now, s.RebuyDeadlineMs!.Value); Do(new RebuyTimeout(s.Seat)).Ok(); }
                    }
                    while (!state.CanStartHand) SitSomeone();
                    Do(new StartHand(Guid.NewGuid())).Ok();
                    hands++;
                    break;

                case TablePhase.HandComplete:
                    Do(new HandCleanup()).Ok();
                    break;

                default:
                    Do(new PlayHand(RandomHandCommand(state.Hand!, dice))).Ok();
                    break;
            }
        }

        Assert.True(hands >= 5, $"seed {seed}: só {hands} mãos");
    }

    private static EngineCommand RandomHandCommand(HandState h, SeededRandomSource dice)
    {
        if (dice.NextInt(100) < 10)
            return new TurnTimeout(h.TurnId);

        if (h.Phase == HandPhase.ChoosingReveal)
        {
            var pending = h.Players.Values.Where(p => !p.Folded && p.ChosenSlot is null).ToList();
            if (pending.Count == 0) return new TurnTimeout(h.TurnId);
            return new ChooseReveal(pending[dice.NextInt(pending.Count)].Seat, dice.NextInt(3));
        }

        var seat = h.ToActSeat!.Value;
        if (h.Phase == HandPhase.HitOrStay)
            return new HitOrStay(seat, h.TurnId, dice.NextInt(3) == 0 ? HitDecision.Hit : HitDecision.Stay);

        var legal = BettingRules.Legal(h, seat)!;
        var options = new List<PlaceBet>();
        if (legal.CanCheck) options.Add(new(seat, h.TurnId, BetAction.Check));
        if (legal.CallAmount > 0) options.Add(new(seat, h.TurnId, BetAction.Call));
        if (legal.CanFold) options.Add(new(seat, h.TurnId, BetAction.Fold));
        if (legal.MinBet is { } bet) options.Add(new(seat, h.TurnId, BetAction.Bet, bet));
        if (legal.MinRaiseTo is { } raise) options.Add(new(seat, h.TurnId, BetAction.Raise, raise));
        if (legal.AllInAmount is not null && dice.NextInt(4) == 0) options.Add(new(seat, h.TurnId, BetAction.AllIn));
        return options[dice.NextInt(options.Count)];
    }
}
