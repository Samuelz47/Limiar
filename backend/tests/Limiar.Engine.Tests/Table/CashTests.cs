using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;

namespace Limiar.Engine.Tests.Table;

/// <summary>CASH-01..CASH-04 (04 B1) no nível do engine: sair, recompra, entrar no meio da mão e quebra (01 §8).</summary>
public class CashTests
{
    [Fact]
    public void CASH_01_leaving_mid_hand_folds_cashes_out_and_frees_the_seat_at_cleanup()
    {
        var r = TableKit.Seated(4).Start().RevealAll().Bet(BetAction.Bet, 20); // assento 0 aposta 20
        var turn = r.Hand().TurnId;
        Assert.Equal(1, r.ToAct());

        r = r.Then(new LeaveTable(0)).Ok();

        Assert.Equal(new PlayerForfeited(0, true, 970), r.Single<PlayerForfeited>());
        Assert.Equal(new PlayerRemoved(0, "p0", RemovalReason.Left, 970), r.Single<PlayerRemoved>());
        Assert.Empty(r.Events.OfType<SeatFreed>());
        Assert.Equal((SeatStatus.Leaving, 0L), (r.Seat(0).Status, r.Seat(0).Stack));
        var p0 = r.Hand().Players[0];
        Assert.True(p0.Folded);
        Assert.Equal(30, p0.HandContrib); // fichas já colocadas ficam no pote
        Assert.Equal((1, turn), (r.ToAct(), r.Hand().TurnId)); // não era a vez dele: nada muda
        Assert.Equal(4000 - 970, r.State.ChipsOnTable);

        r = r.PlayOut();
        var awarded = r.Single<PotsAwarded>();
        Assert.Equal(4000 - 970, r.State.ChipsOnTable);
        Assert.Equal(4 * 30, awarded.Pots.Sum(p => p.Amount)); // a aposta dele (30) ficou no pote

        r = r.Then(new HandCleanup()).Ok();
        Assert.Equal(new SeatFreed(0), r.Single<SeatFreed>());
        Assert.Null(r.State.Seats[0]);
    }

    [Fact]
    public void CASH_01_leaving_on_your_turn_folds_even_with_check_available_and_passes_the_turn()
    {
        var r = TableKit.Seated(4).Start().RevealAll();
        Assert.True(BettingRules.Legal(r.Hand(), 0)!.CanCheck);

        r = r.Then(new LeaveTable(0)).Ok();

        Assert.True(r.Hand().Players[0].Folded);
        Assert.Equal(1, r.ToAct());
        Assert.Equal(new TurnStarted(r.Hand().TurnId, 1, HandPhase.Betting, 1, r.Hand().TurnDeadlineMs), r.Single<TurnStarted>());
    }

    [Fact]
    public void Leaving_between_hands_cashes_out_and_frees_the_seat_at_once()
    {
        var r = TableKit.Seated(300, 1000, 1000, 1000).Then(new LeaveTable(0)).Ok();

        Assert.Equal(new PlayerRemoved(0, "p0", RemovalReason.Left, 300), r.Single<PlayerRemoved>());
        Assert.Equal(new SeatFreed(0), r.Single<SeatFreed>());
        Assert.Null(r.State.Seats[0]);
        Assert.Equal(3000, r.State.ChipsOnTable);
    }

    [Fact]
    public void Leaving_after_the_hand_was_settled_cashes_out_the_final_stack_and_frees_at_cleanup()
    {
        var r = TableKit.Seated(4).Start().PlayOut();
        var stack = r.Seat(2).Stack;

        r = r.Then(new LeaveTable(2)).Ok();

        Assert.Equal(new PlayerRemoved(2, "p2", RemovalReason.Left, stack), r.Single<PlayerRemoved>());
        Assert.Equal(SeatStatus.Leaving, r.Seat(2).Status);
        r = r.Then(new HandCleanup()).Ok();
        Assert.Null(r.State.Seats[2]);
    }

    [Fact]
    public void Leaving_twice_or_from_an_empty_seat_is_not_seated()
    {
        var r = TableKit.Seated(4).Start().RevealAll().Then(new LeaveTable(2)).Ok();
        r.Rejects(new LeaveTable(2), TableError.NotSeated);
        r.Rejects(new LeaveTable(5), TableError.NotSeated);
        r.Rejects(new LeaveTable(-1), TableError.NotSeated);
        Assert.Equal("NOT_SEATED", r.Then(new LeaveTable(5)).Code);
    }

    [Fact]
    public void CASH_02_rebuy_above_the_room_maximum_is_invalid_amount()
    {
        var r = TableKit.Seated(300, 1000, 1000, 1000);

        r.Rejects(new Rebuy(1, 1), TableError.InvalidAmount);
        r.Rejects(new Rebuy(0, 701), TableError.InvalidAmount);
        r.Rejects(new Rebuy(0, 0), TableError.InvalidAmount);
        r.Rejects(new Rebuy(0, -5), TableError.InvalidAmount);
        Assert.Equal("INVALID_AMOUNT", r.Then(new Rebuy(1, 1)).Code);

        var ok = r.Then(new Rebuy(0, 700)).Ok(); // top-up até o máximo
        Assert.Equal(new PlayerRebought(0, 700, 1000), ok.Single<PlayerRebought>());
        Assert.Empty(ok.Events.OfType<SeatStatusChanged>());
        Assert.Equal(1000, ok.Seat(0).Stack);
    }

    [Fact]
    public void Rebuy_is_only_between_hands_for_who_is_in_the_hand()
    {
        var r = TableKit.Seated(300, 1000, 1000, 1000).Start();
        r.Rejects(new Rebuy(0, 100), TableError.WrongPhase);
        r.Rejects(new Rebuy(4, 100), TableError.NotSeated);

        // Quem não está na mão (entrou no meio) pode completar o stack.
        r = r.Then(new SitDown(4, "p4", 200)).Ok();
        Assert.Equal(500, r.Then(new Rebuy(4, 300)).Ok().Seat(4).Stack);
    }

    [Fact]
    public void CASH_03_joining_mid_hand_waits_until_the_next_hand()
    {
        var r = TableKit.Seated(4).Start();

        r = r.Then(new SitDown(4, "p4", 500)).Ok();

        Assert.Equal(new PlayerSeated(4, "p4", false, 500, SeatStatus.Waiting), r.Single<PlayerSeated>());
        Assert.Equal(SeatStatus.Waiting, r.Seat(4).Status);
        Assert.False(r.State.InHand(4));
        Assert.DoesNotContain(4, r.State.ReadySeats);
        Assert.Equal(4500, r.State.ChipsOnTable);

        r = r.PlayOut();
        Assert.Equal(SeatStatus.Waiting, r.Seat(4).Status);
        r = r.Then(new HandCleanup()).Ok();
        Assert.Contains(new SeatStatusChanged(4, SeatStatus.Active), r.Events);

        r = r.Start();
        Assert.Contains(4, r.Hand().ActionOrder);
    }

    [Fact]
    public void Joining_between_hands_is_ready_for_the_next_hand()
    {
        var r = TableKit.Seated(3).Then(new SitDown(5, "p5", 200, IsBot: true)).Ok();
        Assert.Equal(new PlayerSeated(5, "p5", true, 200, SeatStatus.Active), r.Single<PlayerSeated>());
        Assert.True(r.State.CanStartHand);
    }

    /// <summary>
    /// Assento 0 (stack 200) vai all-in com −1, −1, −1 e perde para o assento 1 (1, 1, 1); 2 e 3 desistem.
    /// Qualquer limite (5..12) dá o mesmo resultado.
    /// </summary>
    private static TableResult Bust()
    {
        sbyte[] deck = [-1, 1, 5, 5, -1, 1, 5, 5, -1, 1, 5, 5, .. Enumerable.Repeat((sbyte)2, 23)];
        var r = TableKit.Seated(200, 1000, 1000, 1000).Then(new StartHand(Guid.NewGuid()), TableKit.Rigged(deck)).Ok();
        return r.RevealAll().Bet(BetAction.AllIn).Bet(BetAction.Call).Bet(BetAction.Fold).Bet(BetAction.Fold)
            .Decide(HitDecision.Stay).Decide(HitDecision.Stay);
    }

    [Fact]
    public void CASH_04_zero_stack_without_rebuy_in_10_s_is_removed_as_broke()
    {
        var r = Bust();
        Assert.Equal(TablePhase.HandComplete, r.State.Phase);
        Assert.Equal(0, r.Seat(0).Stack);

        var cleanupAt = r.State.NextHandAtMs;
        r = r.Then(new HandCleanup(), TableKit.Ctx(cleanupAt)).Ok();
        var deadline = cleanupAt + TableRules.RebuyWindowMs;
        Assert.Contains(new SeatStatusChanged(0, SeatStatus.SittingOut), r.Events);
        Assert.Equal(new RebuyOffered(0, deadline, 200, 1000), r.Single<RebuyOffered>());
        Assert.Equal((SeatStatus.SittingOut, deadline), (r.Seat(0).Status, r.Seat(0).RebuyDeadlineMs!.Value));
        Assert.DoesNotContain(0, r.State.ReadySeats);
        r.Rejects(new StartHand(Guid.NewGuid()), TableError.NotEnoughPlayers);

        r.Rejects(new RebuyTimeout(0), TableError.StaleTimeout, ctx: TableKit.Ctx(deadline - 1));
        r.Rejects(new RebuyTimeout(1), TableError.StaleTimeout, ctx: TableKit.Ctx(deadline));

        r = r.Then(new RebuyTimeout(0), TableKit.Ctx(deadline)).Ok();

        Assert.Equal(new PlayerRemoved(0, "p0", RemovalReason.Broke, 0), r.Single<PlayerRemoved>());
        Assert.Equal(new SeatFreed(0), r.Single<SeatFreed>());
        Assert.Null(r.State.Seats[0]);
        Assert.Equal(3200, r.State.ChipsOnTable);
    }

    [Fact]
    public void Rebuy_inside_the_window_sits_back_in_and_makes_the_timeout_stale()
    {
        var r = Bust().Then(new HandCleanup()).Ok();
        var deadline = r.Seat(0).RebuyDeadlineMs!.Value;

        r.Rejects(new Rebuy(0, 199), TableError.InvalidAmount); // abaixo do buy-in mínimo
        r = r.Then(new Rebuy(0, 500)).Ok();

        Assert.Equal(new PlayerRebought(0, 500, 500), r.Single<PlayerRebought>());
        Assert.Equal(new SeatStatusChanged(0, SeatStatus.Active), r.Single<SeatStatusChanged>());
        Assert.Equal((SeatStatus.Active, (long?)null), (r.Seat(0).Status, r.Seat(0).RebuyDeadlineMs));
        r.Rejects(new RebuyTimeout(0), TableError.StaleTimeout, ctx: TableKit.Ctx(deadline));
        Assert.True(r.State.CanStartHand);
    }

    [Fact]
    public void Rebuy_from_sitting_out_during_a_hand_waits_for_the_next_one()
    {
        var r = Bust().Then(new HandCleanup()).Ok().Then(new SitDown(4, "p4", 1000)).Ok().Start();
        Assert.False(r.State.InHand(0));

        r = r.Then(new Rebuy(0, 300)).Ok();

        Assert.Equal(new SeatStatusChanged(0, SeatStatus.Waiting), r.Single<SeatStatusChanged>());
    }

    [Fact] // P-29
    public void Every_cleanup_starts_with_one_HandCleared_even_when_no_seat_changes()
    {
        var walkOver = TableKit.Seated(4).Start().RevealAll().Bet(BetAction.Bet, 20)
            .Bet(BetAction.Fold).Bet(BetAction.Fold).Bet(BetAction.Fold);
        var hand = walkOver.Hand();
        var r = walkOver.Then(new HandCleanup()).Ok();
        Assert.Equal<DomainEvent>([new HandCleared(hand.HandId, hand.ButtonSeat)], r.Events);
        Assert.Null(r.State.Hand);

        var bust = Bust();
        r = bust.Then(new HandCleanup()).Ok();
        Assert.Equal(bust.Hand().HandId, Assert.IsType<HandCleared>(r.Events[0]).HandId);
        Assert.Single(r.Events.OfType<HandCleared>());
        Assert.True(r.Events.Length > 1);
    }

    [Fact]
    public void Showdown_settles_pots_ranks_and_schedules_the_cleanup()
    {
        var r = Bust();

        var showdown = r.Single<ShowdownRevealed>();
        Assert.Equal([0, 1], showdown.Hands.Select(h => h.Seat).ToArray());
        Assert.Equal((-3, false, 3, 2), (showdown.Hands[0].Total, showdown.Hands[0].Busted, showdown.Hands[0].CardCount, showdown.Hands[0].Rank));
        Assert.Equal((3, 1), (showdown.Hands[1].Total, showdown.Hands[1].Rank));
        Assert.Equal(0, showdown.Hands[1].RevealedSlot);

        var awarded = r.Single<PotsAwarded>();
        Assert.False(awarded.ByForfeit);
        Assert.Equal([new(0, 0), new(1, 1220), new(2, 990), new(3, 990)], awarded.Stacks.ToArray());
        Assert.Equal(420, Assert.Single(awarded.Pots).Amount);
        Assert.Equal(new HandEnded(r.Hand().HandId, TableKit.Now + 5_000), r.Single<HandEnded>());
        Assert.Equal(TableKit.Now + 5_000, r.State.NextHandAtMs);
        Assert.Equal(HandPhase.Complete, r.Hand().Phase);
        Assert.Equal(1220, r.Seat(1).Stack);
        Assert.Equal(3200, r.State.ChipsOnTable);
    }

    [Fact]
    public void Walk_over_pays_without_showdown_and_returns_the_uncalled_bet()
    {
        var r = TableKit.Seated(4).Start().RevealAll().Bet(BetAction.Bet, 20)
            .Bet(BetAction.Fold).Bet(BetAction.Fold).Bet(BetAction.Fold);

        Assert.Empty(r.Events.OfType<ShowdownRevealed>());
        var awarded = r.Single<PotsAwarded>();
        Assert.True(awarded.ByForfeit);
        Assert.Equal(1030, awarded.Stacks.Single(s => s.Seat == 0).Amount);
        Assert.Equal(TableKit.Now + 2_000, r.Single<HandEnded>().NextHandAtMs);
        Assert.Equal(1030, r.Seat(0).Stack);
        Assert.Equal(4000, r.State.ChipsOnTable);
    }
}
