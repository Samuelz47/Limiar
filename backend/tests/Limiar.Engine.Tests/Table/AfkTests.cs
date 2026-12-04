using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;

namespace Limiar.Engine.Tests.Table;

/// <summary>AFK-01..AFK-05 (04 B1) no nível do engine: strikes atravessam mãos e 2 seguidos removem (01 §7, D-008).</summary>
public class AfkTests
{
    [Fact]
    public void AFK_01_timeout_with_nothing_to_call_checks_and_adds_a_strike()
    {
        var r = TableKit.Seated(4).Start().RevealAll();
        Assert.Equal(0, r.ToAct());

        r = r.Timeout();

        var bet = r.Single<BetPlaced>();
        Assert.Equal((0, BetAction.Check, true), (bet.Seat, bet.Action, bet.Auto));
        Assert.Equal(new AfkStrikeChanged(0, 1), r.Single<AfkStrikeChanged>());
        Assert.Equal(1, r.Seat(0).AfkStrikes);
        Assert.False(r.Hand().Players[0].Folded);
        Assert.Equal(1, r.ToAct());
    }

    [Fact]
    public void AFK_02_timeout_facing_a_bet_folds_and_adds_a_strike()
    {
        var r = TableKit.Seated(4).Start().RevealAll().Bet(BetAction.Bet, 20);

        r = r.Timeout();

        var bet = r.Single<BetPlaced>();
        Assert.Equal((1, BetAction.Fold, true), (bet.Seat, bet.Action, bet.Auto));
        Assert.Equal(new AfkStrikeChanged(1, 1), r.Single<AfkStrikeChanged>());
        Assert.True(r.Hand().Players[1].Folded);
        Assert.Empty(r.Events.OfType<PlayerRemoved>());
    }

    [Fact]
    public void AFK_03_two_timeouts_in_a_row_across_hands_remove_fold_and_cash_out()
    {
        // Mão 1: o assento 1 estoura o tempo diante de uma aposta (fold, strike 1) e não age mais.
        var r = TableKit.Seated(4).Start().RevealAll().Bet(BetAction.Bet, 20).Timeout();
        Assert.Equal(1, r.Seat(1).AfkStrikes);
        r = r.PlayOut();
        Assert.Equal(TablePhase.HandComplete, r.State.Phase);
        r = r.Then(new HandCleanup()).Ok();
        Assert.Equal(1, r.Seat(1).AfkStrikes); // atravessa mãos
        var stackBefore = r.Seat(1).Stack;

        // Mão 2: não escolhe a carta; a janela fecha por tempo → strike 2 → remoção.
        r = r.Start();
        var removal = r.RevealAll(except: 1).Timeout();

        Assert.Contains(new AutoActionTaken(1, "revealTimeout"), removal.Events);
        Assert.Contains(new AfkStrikeChanged(1, 2), removal.Events);
        var cashOut = stackBefore - TableKit.Rookie.Ante;
        Assert.Equal(new PlayerForfeited(1, true, cashOut), removal.Single<PlayerForfeited>());
        Assert.Equal(new PlayerRemoved(1, "p1", RemovalReason.Afk, cashOut), removal.Single<PlayerRemoved>());

        // A ação automática vem antes da remoção (a carta foi mostrada), depois o fold.
        var events = removal.Events.ToList();
        Assert.True(events.FindIndex(e => e is CardsRevealed) < events.FindIndex(e => e is PlayerRemoved));
        Assert.True(removal.Hand().Players[1].Folded);
        Assert.Equal(0, removal.Hand().Players[1].Stack);
        Assert.Equal(SeatStatus.Leaving, removal.Seat(1).Status);
        Assert.NotEqual(1, removal.ToAct()); // era a vez dele: passou ao próximo
        Assert.Equal(4 * 1000 - cashOut, removal.State.ChipsOnTable);

        // O assento só fica livre no cleanup; ele não recebe nada do pote.
        r = removal.PlayOut();
        Assert.DoesNotContain(r.Single<PotsAwarded>().Pots, p => p.EligibleSeats.Contains(1));
        Assert.Equal(0, r.Seat(1).Stack);
        r = r.Then(new HandCleanup()).Ok();
        Assert.Contains(new SeatFreed(1), r.Events);
        Assert.Null(r.State.Seats[1]);
        Assert.Equal(4 * 1000 - cashOut, r.State.ChipsOnTable);
    }

    [Fact]
    public void AFK_03_two_timeouts_in_the_same_hand_remove_with_fold_even_when_check_was_possible()
    {
        // Strike 1 nas Apostas 1 (check automático), strike 2 nas compras (stay automático).
        var r = TableKit.Seated(4).Start().RevealAll().Timeout();
        Assert.Equal(1, r.Seat(0).AfkStrikes);
        r = r.Bet(BetAction.Check).Bet(BetAction.Check).Bet(BetAction.Check);
        Assert.Equal(HandPhase.HitOrStay, r.Hand().Phase);
        Assert.Equal(0, r.ToAct());

        r = r.Timeout();

        Assert.Contains(new PlayerStayed(0, true), r.Events);
        Assert.Equal(new PlayerRemoved(0, "p0", RemovalReason.Afk, 990), r.Single<PlayerRemoved>());
        Assert.True(r.Hand().Players[0].Folded);
        Assert.Equal(SeatStatus.Leaving, r.Seat(0).Status);
    }

    [Fact]
    public void AFK_03_removal_after_the_automatic_action_ended_the_hand_cashes_out_the_settled_stack()
    {
        // Strike 1 na revelação; o fold automático diante da aposta deixa 1 só → W.O. → liquida, depois remove.
        var r = TableKit.Seated(4).Start().RevealAll(except: 3).Timeout();
        Assert.Equal(1, r.Seat(3).AfkStrikes);
        r = r.Bet(BetAction.Bet, 20).Bet(BetAction.Fold).Bet(BetAction.Fold);
        Assert.Equal(3, r.ToAct());

        r = r.Timeout();

        var events = r.Events.ToList();
        var settled = r.Single<PotsAwarded>().Stacks.Single(s => s.Seat == 3).Amount;
        Assert.Equal(990, settled);
        Assert.True(events.FindIndex(e => e is HandEnded) < events.FindIndex(e => e is PlayerRemoved));
        Assert.Empty(r.Events.OfType<PlayerForfeited>());
        Assert.Equal(new PlayerRemoved(3, "p3", RemovalReason.Afk, settled), r.Single<PlayerRemoved>());
        Assert.Equal((SeatStatus.Leaving, 0L), (r.Seat(3).Status, r.Seat(3).Stack));
        Assert.Equal(4000 - settled, r.State.ChipsOnTable);
    }

    [Fact]
    public void AFK_04_voluntary_action_between_timeouts_resets_the_counter()
    {
        var r = TableKit.Seated(4).Start().RevealAll().Timeout(); // assento 0: strike 1
        r = r.Bet(BetAction.Check).Bet(BetAction.Check).Bet(BetAction.Check);
        Assert.Equal(0, r.ToAct());

        r = r.Decide(HitDecision.Stay); // voluntária: zera
        Assert.Equal(new AfkStrikeChanged(0, 0), r.Single<AfkStrikeChanged>());
        r = r.Decide(HitDecision.Stay).Decide(HitDecision.Stay).Decide(HitDecision.Stay);
        Assert.Equal(0, r.ToAct());

        r = r.Timeout(); // strike de novo

        Assert.Equal(1, r.Seat(0).AfkStrikes);
        Assert.Empty(r.Events.OfType<PlayerRemoved>());
        Assert.Equal(SeatStatus.Active, r.Seat(0).Status);
    }

    [Fact]
    public void Voluntary_action_without_strikes_emits_no_strike_event()
    {
        var r = TableKit.Seated(4).Start().RevealAll().Bet(BetAction.Check);
        Assert.Empty(r.Events.OfType<AfkStrikeChanged>());
    }

    [Fact]
    public void AFK_05_timeout_with_an_old_turn_id_is_ignored()
    {
        var r = TableKit.Seated(4).Start().RevealAll();
        var old = r.Hand().TurnId;
        r = r.Bet(BetAction.Check);

        r.Rejects(new PlayHand(new TurnTimeout(old)), TableError.Hand, EngineError.StaleTurn);
        Assert.Equal("STALE_TURN", r.Then(new PlayHand(new TurnTimeout(old))).Code);
    }

    [Fact]
    public void AFK_05_timeout_from_a_previous_hand_never_matches_the_next_hand()
    {
        var r = TableKit.Seated(4).Start();
        var revealWindow = r.Hand().TurnId;
        r = r.PlayOut();
        var lastTurn = r.Hand().TurnId;
        r = r.Then(new HandCleanup()).Ok().Start();

        Assert.True(r.Hand().TurnId > lastTurn);
        r.Rejects(new PlayHand(new TurnTimeout(revealWindow)), TableError.Hand, EngineError.StaleTurn);
        r.Rejects(new PlayHand(new TurnTimeout(lastTurn)), TableError.Hand, EngineError.StaleTurn);
    }
}
