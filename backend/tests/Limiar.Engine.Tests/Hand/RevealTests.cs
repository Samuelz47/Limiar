using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Hand;

public class RevealTests
{
    // Botão 5 → ordem 0,1,2,3. Deck sequencial: assento i recebe [i%7+1, (i+4)%7+1, (i+8)%7+1].
    private static (EngineResult Start, EngineContext Ctx) Deal(ulong seed = 1)
    {
        var ctx = Rigged(seed, Sequential());
        return (HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), ctx).Ok(), ctx);
    }

    [Fact] // REV-01
    public void REV_01_all_choose_before_deadline_reveals_immediately_and_together()
    {
        var (r, ctx) = Deal();
        int[] slots = [2, 0, 1, 2];

        for (var seat = 0; seat < 3; seat++)
        {
            r = r.Then(new ChooseReveal(seat, slots[seat]), ctx).Ok();
            Assert.Equal(new PlayerReady(seat), Assert.Single(r.Events)); // sem revelar antes de todos
            Assert.Equal(HandPhase.ChoosingReveal, r.State.Phase);
            Assert.Null(r.State.Players[seat].RevealedSlot);
        }

        r = r.Then(new ChooseReveal(3, slots[3]), ctx).Ok();
        Assert.Equal([typeof(PlayerReady), typeof(CardsRevealed), typeof(TurnStarted)], r.Events.Select(e => e.GetType()));

        var reveals = r.Single<CardsRevealed>().Reveals;
        Assert.Equal(new[] { 0, 1, 2, 3 }, reveals.Select(x => x.Seat));
        foreach (var rv in reveals)
        {
            Assert.False(rv.Auto);
            Assert.Equal(slots[rv.Seat], rv.Slot);
            Assert.Equal(r.State.Players[rv.Seat].Initial[rv.Slot], rv.Card);
            Assert.Equal(slots[rv.Seat], r.State.Players[rv.Seat].RevealedSlot);
        }
        Assert.Empty(r.Events.OfType<AutoActionTaken>());
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(1, r.State.BettingRound);
    }

    [Fact] // REV-02
    public void REV_02_player_who_does_not_choose_gets_seeded_random_slot_and_a_strike()
    {
        const ulong seed = 99;
        var (r, ctx) = Deal(seed);
        r = r.Then(new ChooseReveal(0, 0), ctx).Ok()
             .Then(new ChooseReveal(1, 1), ctx).Ok()
             .Then(new ChooseReveal(3, 2), ctx).Ok();

        var timeout = r.Then(new TurnTimeout(r.State.TurnId), ctx).Ok();

        // Mesma sequência de RNG: limite (NextInt(8)) e depois o slot automático (NextInt(3)).
        var mirror = new SeededRandomSource(seed);
        mirror.NextInt(8);
        var expectedSlot = mirror.NextInt(3);

        var reveal = timeout.Single<CardsRevealed>().Reveals.Single(x => x.Seat == 2);
        Assert.True(reveal.Auto);
        Assert.Equal(expectedSlot, reveal.Slot);
        Assert.True(timeout.State.Players[2].RevealAuto);
        Assert.Equal(expectedSlot, timeout.State.Players[2].RevealedSlot);
        Assert.All(timeout.Single<CardsRevealed>().Reveals.Where(x => x.Seat != 2), x => Assert.False(x.Auto));

        Assert.Equal(new AutoActionTaken(2, "revealTimeout"), timeout.Single<AutoActionTaken>()); // +1 strike
        Assert.Equal(HandPhase.Betting, timeout.State.Phase);
    }

    [Fact]
    public void REV_02_random_slot_covers_all_three_slots_across_seeds()
    {
        var seen = new HashSet<int>();
        for (ulong seed = 0; seed < 60; seed++)
        {
            var (r, ctx) = Deal(seed);
            var t = r.Then(new TurnTimeout(r.State.TurnId), ctx).Ok();
            Assert.Equal(4, t.Events.OfType<AutoActionTaken>().Count());
            foreach (var x in t.Single<CardsRevealed>().Reveals) seen.Add(x.Slot);
        }
        Assert.Equal(new[] { 0, 1, 2 }, seen.Order());
    }

    [Fact] // REV-03
    public void REV_03_changing_choice_twice_keeps_the_last_and_announces_ready_once()
    {
        var (r, ctx) = Deal();
        r = r.Then(new ChooseReveal(0, 0), ctx).Ok();
        Assert.IsType<PlayerReady>(Assert.Single(r.Events));
        r = r.Then(new ChooseReveal(0, 2), ctx).Ok();
        Assert.Empty(r.Events);
        r = r.Then(new ChooseReveal(0, 1), ctx).Ok();
        Assert.Empty(r.Events);

        r = r.Then(new ChooseReveal(1, 0), ctx).Ok()
             .Then(new ChooseReveal(2, 0), ctx).Ok()
             .Then(new ChooseReveal(3, 0), ctx).Ok();

        var mine = r.Single<CardsRevealed>().Reveals.Single(x => x.Seat == 0);
        Assert.Equal(1, mine.Slot);
        Assert.Equal(r.State.Players[0].Initial[1], mine.Card);
    }

    [Fact] // AFK-05 na janela de revelação
    public void Stale_timeout_is_ignored_without_changing_state()
    {
        var (r, ctx) = Deal();
        var before = Dump(r.State);
        var stale = r.Then(new TurnTimeout(r.State.TurnId - 1), ctx);
        Assert.Equal(EngineError.StaleTurn, stale.Error);
        Assert.Same(r.State, stale.State);
        Assert.Empty(stale.Events);
        Assert.Equal(before, Dump(stale.State));
    }

    [Fact]
    public void Invalid_choices_are_rejected_without_changing_state()
    {
        var (r, ctx) = Deal();
        var notInHand = r.Then(new ChooseReveal(4, 0), ctx);
        Assert.Equal(EngineError.NotInHand, notInHand.Error);
        Assert.Same(r.State, notInHand.State);

        foreach (var slot in new[] { -1, 3 })
        {
            var bad = r.Then(new ChooseReveal(0, slot), ctx);
            Assert.Equal(EngineError.InvalidSlot, bad.Error);
            Assert.Same(r.State, bad.State);
            Assert.Empty(bad.Events);
        }
    }

    [Fact]
    public void Commands_after_the_window_closes_are_rejected()
    {
        var (r, ctx) = Deal();
        var closed = r.Then(new TurnTimeout(r.State.TurnId), ctx).Ok();

        var late = closed.Then(new ChooseReveal(0, 1), ctx);
        Assert.Equal(EngineError.WrongPhase, late.Error);
        Assert.Same(closed.State, late.State);

        var lateTimeout = closed.Then(new TurnTimeout(r.State.TurnId), ctx);
        Assert.Equal(EngineError.StaleTurn, lateTimeout.Error);
        Assert.Empty(lateTimeout.Events);
    }

    [Fact]
    public void Error_codes_match_protocol()
    {
        Assert.Equal("WRONG_PHASE", EngineError.WrongPhase.ToCode());
        Assert.Equal("NOT_SEATED", EngineError.NotInHand.ToCode());
        Assert.Equal("STALE_TURN", EngineError.StaleTurn.ToCode());
        Assert.Equal("ILLEGAL_ACTION", EngineError.InvalidSlot.ToCode());
        Assert.Throws<ArgumentOutOfRangeException>(() => ((EngineError)999).ToCode());
    }

    [Fact]
    public void Hidden_info_events_are_marked()
    {
        Assert.True(typeof(IContainsHiddenInfo).IsAssignableFrom(typeof(CardsDealt)));
        Assert.True(typeof(IContainsHiddenInfo).IsAssignableFrom(typeof(CardsRevealed)));
        foreach (var t in new[] { typeof(HandStarted), typeof(AntesPosted), typeof(LimitRolled), typeof(RevealPhaseStarted), typeof(PlayerReady), typeof(AutoActionTaken) })
            Assert.False(typeof(IContainsHiddenInfo).IsAssignableFrom(t), t.Name);
    }
}
