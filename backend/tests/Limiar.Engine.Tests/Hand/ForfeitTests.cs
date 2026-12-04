using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Tests.Betting;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Hand;

/// <summary><see cref="Forfeit"/>: sair da mão fora da vez (01 §7, §8, D-008, D-016).</summary>
public class ForfeitTests
{
    private static EngineContext Ctx => BetKit.Ctx();

    private static EngineResult Started() => HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), Rigged(1, Sequential())).Ok();

    [Fact]
    public void Unknown_seat_or_finished_hand_is_rejected()
    {
        var r = Started();
        BetKit.Rejects(r, new Forfeit(4), EngineError.NotInHand);
        var wo = BetKit.Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Bet, 20)
            .Act(BetAction.Fold).Act(BetAction.Fold).Act(BetAction.Fold).Ok();
        Assert.Equal(HandPhase.Payout, wo.State.Phase);
        Assert.Equal(EngineError.WrongPhase, HandEngine.Apply(wo.State, new Forfeit(0), Ctx).Error);
    }

    [Fact]
    public void In_reveal_the_window_closes_when_only_the_forfeiter_was_missing_without_a_strike_for_him()
    {
        var r = Started().Then(new ChooseReveal(0, 1), Ctx).Then(new ChooseReveal(1, 1), Ctx).Then(new ChooseReveal(2, 1), Ctx).Ok();

        r = r.Then(new Forfeit(3), Ctx).Ok();

        Assert.Equal(new PlayerForfeited(3, true, 990), r.Events[0]);
        var reveals = r.Single<CardsRevealed>().Reveals;
        Assert.True(reveals.Single(x => x.Seat == 3).Auto);
        Assert.Empty(r.Events.OfType<AutoActionTaken>());
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(4000 - 990, r.State.TotalChips);
    }

    [Fact]
    public void In_reveal_the_window_stays_open_while_others_are_choosing()
    {
        var r = Started().Then(new Forfeit(0), Ctx).Ok();
        Assert.Equal(HandPhase.ChoosingReveal, r.State.Phase);
        Assert.Single(r.Events);
    }

    [Fact]
    public void In_reveal_a_walk_over_skips_the_reveal()
    {
        var r = Started().Then(new Forfeit(0), Ctx).Then(new Forfeit(1), Ctx).Then(new Forfeit(2), Ctx).Ok();
        Assert.Equal(HandPhase.Payout, r.State.Phase);
        Assert.Empty(r.Events.OfType<CardsRevealed>());
        Assert.Null(r.State.ToActSeat);
    }

    [Fact]
    public void In_betting_forfeit_of_another_seat_keeps_the_turn()
    {
        var r = BetKit.Round1(10, 1000, 1000, 1000, 1000);
        var turn = r.State.TurnId;
        r = r.Then(new Forfeit(2), Ctx).Ok();
        Assert.Equal((0, turn), (r.State.ToActSeat!.Value, r.State.TurnId));
        Assert.True(r.State.Players[2].Folded);
    }

    [Fact]
    public void In_betting_forfeit_of_the_last_to_act_closes_the_round()
    {
        var r = BetKit.Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Check).Act(BetAction.Check).Act(BetAction.Check).Ok();
        Assert.Equal(3, r.State.ToActSeat);
        r = r.Then(new Forfeit(3), Ctx).Ok();
        Assert.Single(r.Events.OfType<BettingRoundEnded>());
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
    }

    [Fact]
    public void In_betting_the_forfeiter_bet_is_dead_money_never_returned()
    {
        // 0 aposta 100; 1 e 2 desistem; 0 sai antes de 3 agir → W.O. para 3, que leva os 100.
        var r = BetKit.Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Bet, 100).Act(BetAction.Fold).Act(BetAction.Fold).Ok();
        r = r.Then(new Forfeit(0), Ctx).Ok();

        var ended = r.Single<BettingRoundEnded>();
        Assert.Empty(ended.UncalledReturned);
        Assert.Equal([new Pot(140, [3])], ended.Pots.ToArray());
        Assert.Equal(HandPhase.Payout, r.State.Phase);
        Assert.Equal(0, r.State.Players[0].Stack);
    }

    [Fact]
    public void Forfeit_of_an_already_folded_player_only_removes_the_stack()
    {
        var r = BetKit.Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Bet, 20).Act(BetAction.Fold).Ok();
        var turn = r.State.TurnId;
        r = r.Then(new Forfeit(1), Ctx).Ok();
        Assert.Equal(new PlayerForfeited(1, false, 990), Assert.Single(r.Events));
        Assert.Equal(turn, r.State.TurnId);
    }

    [Fact]
    public void In_hits_forfeit_passes_the_turn_or_ends_by_walk_over()
    {
        var r = BetKit.Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Check).Act(BetAction.Check).Act(BetAction.Check).Act(BetAction.Check).Ok();
        Assert.Equal((HandPhase.HitOrStay, 0), (r.State.Phase, r.State.ToActSeat!.Value));

        var turn = r.State.TurnId;
        r = r.Then(new Forfeit(2), Ctx).Ok();
        Assert.Equal(turn, r.State.TurnId); // não era a vez dele

        r = r.Then(new Forfeit(0), Ctx).Ok();
        Assert.Equal(1, r.State.ToActSeat);

        r = r.Then(new Forfeit(1), Ctx).Ok();
        Assert.Equal(HandPhase.Payout, r.State.Phase);
    }
}
