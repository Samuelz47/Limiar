using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Hand;

public class DealingTests
{
    [Theory] // DEAL-01
    [InlineData(5, new[] { 0, 1, 2, 3, 4, 5 })]
    [InlineData(2, new[] { 3, 4, 5, 0, 1, 2 })]
    public void DEAL_01_six_players_get_3_cards_each_in_action_order_and_17_remain(int button, int[] expectedOrder)
    {
        var deck = Sequential();
        var r = HandEngine.Start(Setup(button, 10, 0, 1, 2, 3, 4, 5), Rigged(1, deck)).Ok();

        Assert.Equal(expectedOrder, r.State.ActionOrder);
        Assert.Equal(expectedOrder[0], r.State.FirstToActSeat);

        var dealt = r.Single<CardsDealt>();
        Assert.Equal(17, dealt.DeckCount);
        Assert.Equal(17, r.State.Deck.Length);
        Assert.Equal(expectedOrder, dealt.Hands.Select(h => h.Seat));

        // 1 carta por vez na ordem de ação, 3 voltas: o i-ésimo da ordem recebe deck[i], deck[i+6], deck[i+12].
        for (var i = 0; i < 6; i++)
        {
            var seat = expectedOrder[i];
            sbyte[] expected = [deck[i], deck[i + 6], deck[i + 12]];
            Assert.Equal(expected, r.State.Players[seat].Initial.Select(c => c.Value));
            Assert.Equal(expected, dealt.Hands[i].Cards.Select(c => c.Value));
        }
        Assert.Equal(deck.Skip(18), r.State.Deck.Select(c => c.Value));
    }

    [Fact]
    public void Start_emits_dealing_events_in_spec_order()
    {
        var r = HandEngine.Start(Setup(3, 10, 0, 1, 3, 4), Rigged(7, Sequential())).Ok();

        Assert.Equal(
            [typeof(HandStarted), typeof(AntesPosted), typeof(LimitRolled), typeof(CardsDealt), typeof(RevealPhaseStarted)],
            r.Events.Select(e => e.GetType()));

        var started = r.Single<HandStarted>();
        Assert.Equal(new[] { 4, 0, 1, 3 }, started.Participants);
        Assert.Equal(4, started.FirstToActSeat);
        Assert.Equal(3, started.ButtonSeat);
        Assert.Equal(35, started.DeckCount);
        Assert.Equal(418, started.HandNumber);
        Assert.Equal(10, started.Ante);

        Assert.Equal(23, r.Single<CardsDealt>().DeckCount);

        var window = r.Single<RevealPhaseStarted>();
        Assert.Equal(Now + 10_000, window.DeadlineMs);
        Assert.Equal(1, window.TurnId);
        Assert.Equal(r.State.TurnId, window.TurnId);
        Assert.Equal(HandPhase.ChoosingReveal, r.State.Phase);
    }

    [Fact]
    public void Limit_is_rolled_with_injected_rng_after_ante_and_before_dealing()
    {
        // Baralho armado não consome RNG: o 1º NextInt da fonte é o sorteio do limite (01 §3).
        for (ulong seed = 0; seed < 50; seed++)
        {
            var expected = 5 + new SeededRandomSource(seed).NextInt(8);
            var r = HandEngine.Start(Setup(0, 10, 1, 2, 3, 4), Rigged(seed, Sequential())).Ok();
            Assert.Equal(expected, r.State.Limit);
            Assert.Equal(expected, r.Single<LimitRolled>().Limit);
        }
    }

    [Fact]
    public void Default_context_shuffles_a_full_deck_each_hand()
    {
        var ctx = EngineContext.Create(new SeededRandomSource(3));
        var a = HandEngine.Start(Setup(0, 10, 0, 1, 2, 3, 4, 5), ctx).Ok().State;
        var b = HandEngine.Start(Setup(0, 10, 0, 1, 2, 3, 4, 5), ctx).Ok().State;
        foreach (var s in new[] { a, b })
        {
            var all = s.Deck.Concat(s.Players.Values.SelectMany(p => p.Initial)).ToList();
            Assert.Equal(35, all.Count);
            Assert.Equal(77, all.Sum(c => c.Value));
        }
        Assert.NotEqual(Dump(a), Dump(b));
    }

    [Fact]
    public void Antes_are_dead_money_posted_in_action_order()
    {
        var r = HandEngine.Start(Setup(1, 10, (0, 500), (2, 300), (3, 1000), (5, 80)), Rigged(1, Sequential())).Ok();
        var posted = r.Single<AntesPosted>().Posted;
        Assert.Equal(new[] { 2, 3, 5, 0 }, posted.Select(p => p.Seat));
        Assert.All(posted, p => { Assert.Equal(10, p.Amount); Assert.False(p.AllIn); });

        Assert.Equal(490, r.State.Players[0].Stack);
        Assert.Equal(70, r.State.Players[5].Stack);
        Assert.All(r.State.Players.Values, p =>
        {
            Assert.Equal(10, p.HandContrib);
            Assert.Equal(0, p.RoundContrib); // ante não conta como aposta da rodada (BET-01)
        });
        Assert.Equal(500 + 300 + 1000 + 80, r.State.TotalChips);
    }

    [Fact] // BET-10 (parte do ante; elegibilidade aos potes é coberta em M1-T6 sobre HandContrib)
    public void BET_10_stack_below_ante_goes_all_in_with_what_it_has()
    {
        var r = HandEngine.Start(Setup(0, 10, (1, 4), (2, 10), (3, 200), (4, 200)), Rigged(1, Sequential())).Ok();
        var posted = r.Single<AntesPosted>().Posted.ToDictionary(p => p.Seat);

        Assert.Equal(new AntePost(1, 4, AllIn: true, Stack: 0), posted[1]);
        Assert.Equal(new AntePost(2, 10, AllIn: true, Stack: 0), posted[2]); // stack == ante: zera e fica all-in
        Assert.Equal(new AntePost(3, 10, AllIn: false, Stack: 190), posted[3]);

        var short1 = r.State.Players[1];
        Assert.True(short1.AllIn);
        Assert.Equal(0, short1.Stack);
        Assert.Equal(4, short1.HandContrib);
        // Contribui menos que os demais: BuildPots (01 §10) o deixa elegível só ao pote principal.
        Assert.True(r.State.Players.Values.Where(p => p.Seat != 1).All(p => p.HandContrib > short1.HandContrib));

        // All-in no ante continua na mão: recebe cartas e escolhe a revelada.
        Assert.Equal(3, short1.Initial.Length);
        Assert.Equal(4 + 10 + 200 + 200, r.State.TotalChips);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2 })]
    [InlineData(new[] { 0, 1, 2, 3, 4, 5, 5 })]
    public void Start_rejects_wrong_player_count_or_duplicate_seats(int[] seats) =>
        Assert.ThrowsAny<ArgumentException>(() => HandEngine.Start(Setup(0, 10, seats), Rigged(1, Sequential())));

    [Fact]
    public void Start_rejects_invalid_setup()
    {
        var ctx = Rigged(1, Sequential());
        Assert.ThrowsAny<ArgumentException>(() => HandEngine.Start(Setup(0, 0, 0, 1, 2, 3), ctx));
        Assert.ThrowsAny<ArgumentException>(() => HandEngine.Start(Setup(6, 10, 0, 1, 2, 3), ctx));
        Assert.ThrowsAny<ArgumentException>(() => HandEngine.Start(Setup(0, 10, 0, 1, 2, 6), ctx));
        Assert.ThrowsAny<ArgumentException>(() => HandEngine.Start(Setup(0, 10, (0, 100), (1, 0), (2, 100), (3, 100)), ctx));
        Assert.ThrowsAny<InvalidOperationException>(() => HandEngine.Start(Setup(0, 10, 0, 1, 2, 3), Rigged(1, Sequential(11))));
    }
}
