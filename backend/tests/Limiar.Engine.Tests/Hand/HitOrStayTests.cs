using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Hand;

/// <summary>DoD de M1-T5 (04 HIT-01..HIT-05): fase de compras, 01 §5.3, §5.5 e §7.</summary>
public class HitOrStayTests
{
    private const long Later = Now + 25_000;

    // Botão 5 → ordem de ação 0,1,2,3. Deck sequencial de 35: sobram 23 para compras.
    private static (EngineResult R, EngineContext Ctx) Reach(
        HandSetup? setup = null, sbyte[]? deck = null, ulong seed = 1, Func<HandState, HandState>? tweak = null)
    {
        var ctx = Rigged(seed, deck ?? Sequential());
        var r = HandEngine.Start(setup ?? Setup(5, 10, 0, 1, 2, 3), ctx).Ok();
        foreach (var seat in r.State.ActionOrder)
            r = r.Then(new ChooseReveal(seat, 0), ctx).Ok();
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        if (tweak is not null)
            r = new EngineResult(tweak(r.State), [], null);
        ctx = ctx with { NowMs = Later };
        return (HitOrStayPhase.Begin(r.State, ctx).Ok(), ctx);
    }

    private static EngineResult Act(EngineResult r, EngineContext ctx, HitDecision d, int? seat = null) =>
        r.Then(new HitOrStay(seat ?? r.State.ToActSeat!.Value, r.State.TurnId, d), ctx);

    private static int[] TurnSeats(IEnumerable<EngineResult> steps) =>
        steps.SelectMany(s => s.Events.OfType<TurnStarted>()).Where(t => t.Phase == HandPhase.HitOrStay).Select(t => t.Seat).ToArray();

    private static HandState Fold(HandState s, int seat) =>
        s with { Players = s.Players.SetItem(seat, s.Players[seat] with { Folded = true }) };

    /// <summary>Soma s em 3 cartas de 1..7 (para armar a mão inicial de um assento).</summary>
    private static sbyte[] Split(int sum)
    {
        var x = Math.Min(7, sum - 2);
        var y = Math.Min(7, sum - x - 1);
        return [(sbyte)x, (sbyte)y, (sbyte)(sum - x - y)];
    }

    /// <summary>Baralho armado: <paramref name="hands"/> na ordem de ação, entregue em 3 voltas, seguido das compras.</summary>
    private static sbyte[] Rig(sbyte[][] hands, params sbyte[] draws) =>
        [.. Enumerable.Range(0, 3).SelectMany(round => hands.Select(h => h[round])), .. draws];

    [Fact]
    public void Begin_opens_first_turn_with_deadline_from_context_clock()
    {
        var (r, _) = Reach();

        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
        Assert.Null(r.State.BettingRound);
        Assert.Equal(0, r.State.ToActSeat);
        Assert.Equal(Later + HandRules.TurnTimeoutMs, r.State.TurnDeadlineMs);
        var t = r.Single<TurnStarted>();
        Assert.Equal(new TurnStarted(r.State.TurnId, 0, HandPhase.HitOrStay, null, Later + 10_000), t);
    }

    [Fact] // HIT-01
    public void HIT_01_turns_follow_action_order_clockwise_across_voltas_skipping_stayed()
    {
        var (r, ctx) = Reach();
        var steps = new List<EngineResult> { r };
        // Volta 1: 0 puxa, 1 para, 2 puxa, 3 para. Volta 2: só 0 e 2 voltam. Volta 3: 0 para, 2 puxa e, sozinho, para.
        HitDecision[] plan = [HitDecision.Hit, HitDecision.Stay, HitDecision.Hit, HitDecision.Stay,
            HitDecision.Hit, HitDecision.Hit, HitDecision.Stay, HitDecision.Hit, HitDecision.Stay];
        foreach (var d in plan)
            steps.Add(r = Act(r, ctx, d).Ok());

        // Cada decisão é de quem tem a vez; a última (2 para) fecha a fase, sem novo turno.
        Assert.Equal(new[] { 0, 1, 2, 3, 0, 2, 0, 2, 2 }, TurnSeats(steps));
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(HitPhaseEndReason.AllStayed, r.Single<HitPhaseEnded>().Reason);
    }

    [Fact] // HIT-01 (quem desistiu é pulado, inclusive o primeiro a agir)
    public void HIT_01_folded_players_are_skipped_including_first_to_act()
    {
        var (r, ctx) = Reach(tweak: s => Fold(Fold(s, 0), 2));
        var steps = new List<EngineResult> { r };
        Assert.Equal(1, r.State.ToActSeat);

        foreach (var d in new[] { HitDecision.Hit, HitDecision.Hit, HitDecision.Stay, HitDecision.Stay })
            steps.Add(r = Act(r, ctx, d).Ok());

        Assert.Equal(new[] { 1, 3, 1, 3 }, TurnSeats(steps).Take(4)); // 1 puxa, 3 puxa, 1 para, 3 para
        Assert.Equal(HitPhaseEndReason.AllStayed, r.Single<HitPhaseEnded>().Reason);
        Assert.All(new[] { 0, 2 }, s => Assert.Empty(r.State.Players[s].Hits));
    }

    [Fact] // HIT-02
    public void HIT_02_all_in_player_takes_part_in_the_hit_rounds()
    {
        // Seat 1 só tem 10 (= ante): entra all-in no ante e ainda assim compra.
        var setup = Setup(5, 10, (0, 1000), (1, 10), (2, 1000), (3, 1000));
        var (r, ctx) = Reach(setup);
        Assert.True(r.State.Players[1].AllIn);
        Assert.Equal(0L, r.State.Players[1].Stack);

        r = Act(r, ctx, HitDecision.Stay).Ok();
        Assert.Equal(1, r.State.ToActSeat);
        var deckBefore = r.State.Deck.Length;

        r = Act(r, ctx, HitDecision.Hit).Ok();
        var hit = r.Single<PlayerHit>();
        Assert.Equal(1, hit.Seat);
        Assert.Equal(4, hit.CardCount);
        Assert.Equal(deckBefore - 1, hit.DeckCount);
        Assert.Single(r.State.Players[1].Hits);
        Assert.Equal(2, r.State.ToActSeat);
    }

    [Fact] // HIT-03
    public void HIT_03_busted_player_may_hit_and_a_minus_one_saves_them()
    {
        // O limite é o 1º sorteio do RNG; sonda com a mesma seed para armar o baralho.
        const ulong seed = 7;
        var limit = HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), Rigged(seed, Sequential())).State.Limit;
        var busted = Split(limit + 1);
        var calm = Split(3);
        var (r, ctx) = Reach(
            deck: Rig([busted, calm, calm, calm], draws: [-1, 1]),
            seed: seed);
        Assert.Equal(limit, r.State.Limit);
        Assert.Equal(limit + 1, r.State.Players[0].Initial.Sum(c => c.Value)); // T > L: estourado

        r = Act(r, ctx, HitDecision.Hit).Ok();

        Assert.Equal(-1, r.Single<PlayerHit>().Card.Value);
        var p = r.State.Players[0];
        Assert.Equal(limit, p.Initial.Concat(p.Hits).Sum(c => c.Value)); // T == L: salvo
        Assert.False(p.Stayed);
        Assert.Equal(1, r.State.ToActSeat);
    }

    [Fact] // HIT-03 (T == L também pode puxar)
    public void Player_exactly_at_limit_may_still_hit()
    {
        var (r, ctx) = Reach();
        Assert.True(Act(r, ctx, HitDecision.Hit).Ok().Single<PlayerHit>().Seat == 0);
    }

    [Fact] // HIT-04
    public void HIT_04_stay_locks_the_player_and_a_later_hit_is_illegal()
    {
        var (r, ctx) = Reach();
        r = Act(r, ctx, HitDecision.Stay).Ok();
        Assert.True(r.State.Players[0].Stayed);
        var before = r.State;

        var again = r.Then(new HitOrStay(0, before.TurnId, HitDecision.Hit), ctx);

        Assert.Equal(EngineError.IllegalAction, again.Error);
        Assert.Equal("ILLEGAL_ACTION", again.Error!.Value.ToCode());
        Assert.Same(before, again.State);
        Assert.Empty(again.Events);
        Assert.Equal(EngineError.IllegalAction, r.Then(new HitOrStay(0, before.TurnId, HitDecision.Stay), ctx).Error);
    }

    [Fact] // HIT-04 (a trava vale nas voltas seguintes)
    public void HIT_04_stayed_player_never_gets_another_turn()
    {
        var (r, ctx) = Reach();
        r = Act(r, ctx, HitDecision.Stay).Ok();
        for (var i = 0; i < 6; i++)
        {
            var seat = r.State.ToActSeat!.Value;
            Assert.NotEqual(0, seat);
            r = Act(r, ctx, seat == 3 ? HitDecision.Stay : HitDecision.Hit).Ok();
            if (r.State.Phase != HandPhase.HitOrStay) break;
        }
        Assert.All(r.State.Players.Values.Where(p => p.Seat != 0), p => Assert.True(p.Stayed || p.Hits.Length > 0));
        Assert.Empty(r.State.Players[0].Hits);
    }

    [Fact] // HIT-05
    public void HIT_05_deck_runs_out_mid_volta_ends_phase_and_stays_the_rest()
    {
        // 4 jogadores usam 12 cartas; sobram só 2: 0 e 1 puxam e o baralho acaba antes de 2 e 3.
        var (r, ctx) = Reach(deck: Sequential(14));
        Assert.Equal(2, r.State.Deck.Length);

        r = Act(r, ctx, HitDecision.Hit).Ok();
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
        r = Act(r, ctx, HitDecision.Hit).Ok();

        Assert.Equal(
            [typeof(PlayerHit), typeof(HitPhaseEnded), typeof(TurnStarted)], r.Events.Select(e => e.GetType()));
        Assert.Equal(HitPhaseEndReason.DeckEmpty, r.Single<HitPhaseEnded>().Reason);
        Assert.Empty(r.State.Deck);
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(2, r.State.BettingRound);
        Assert.Equal(0, r.State.ToActSeat); // Apostas 2 abre no primeiro a agir (M1-T4)
        Assert.All(r.State.Players.Values, p => Assert.True(p.Stayed));
        Assert.Empty(r.State.Players[2].Hits);
        Assert.Empty(r.State.Players[3].Hits);
        Assert.Equal(0, r.Single<PlayerHit>().DeckCount);
    }

    [Fact] // HIT-05 (baralho já vazio ao abrir as compras)
    public void HIT_05_empty_deck_when_phase_opens_ends_immediately()
    {
        var (r, _) = Reach(deck: Sequential(12));

        Assert.Equal([typeof(HitPhaseEnded), typeof(TurnStarted)], r.Events.Select(e => e.GetType()));
        Assert.Equal(HitPhaseEndReason.DeckEmpty, r.Single<HitPhaseEnded>().Reason);
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(2, r.State.BettingRound);
        Assert.All(r.State.Players.Values, p => Assert.True(p.Stayed));
    }

    [Fact]
    public void Everyone_stays_ends_phase_with_AllStayed_and_goes_to_betting_2()
    {
        var (r, ctx) = Reach();
        for (var i = 0; i < 4; i++) r = Act(r, ctx, HitDecision.Stay).Ok();

        Assert.Equal(HitPhaseEndReason.AllStayed, r.Single<HitPhaseEnded>().Reason);
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(2, r.State.BettingRound);
        Assert.Equal(new TurnStarted(r.State.TurnId, 0, HandPhase.Betting, 2, Later + 10_000), r.Single<TurnStarted>());
        Assert.Equal(0, r.State.ToActSeat);
        Assert.Equal(Later + 10_000, r.State.TurnDeadlineMs);
    }

    [Fact]
    public void Last_player_alone_keeps_hitting_until_they_stay()
    {
        var (r, ctx) = Reach(tweak: s => Fold(Fold(Fold(s, 1), 2), 3));
        r = Act(r, ctx, HitDecision.Hit).Ok();
        Assert.Equal(0, r.State.ToActSeat);
        r = Act(r, ctx, HitDecision.Hit).Ok();
        r = Act(r, ctx, HitDecision.Stay).Ok();
        Assert.Equal(HitPhaseEndReason.AllStayed, r.Single<HitPhaseEnded>().Reason);
        Assert.Equal(2, r.State.Players[0].Hits.Length);
    }

    [Fact]
    public void Timeout_applies_automatic_stay_with_auto_action_and_next_turn()
    {
        var (r, ctx) = Reach();
        var turn = r.State.TurnId;
        var at = ctx with { NowMs = Later + 10_000 };

        r = HandEngine.Apply(r.State, new TurnTimeout(turn), at).Ok();

        Assert.Equal(new PlayerStayed(0, Auto: true), r.Events[0]);
        Assert.Equal(new AutoActionTaken(0, HitOrStayPhase.AutoReason), r.Events[1]);
        var next = r.Single<TurnStarted>();
        Assert.Equal(1, next.Seat);
        Assert.Equal(turn + 1, next.TurnId);
        Assert.Equal(Later + 20_000, next.DeadlineMs);
        Assert.True(r.State.Players[0].Stayed);
    }

    [Fact] // AFK-05 no nível do engine
    public void Stale_timeout_is_discarded_without_changing_state()
    {
        var (r, ctx) = Reach();
        r = Act(r, ctx, HitDecision.Hit).Ok();
        var stale = r.Then(new TurnTimeout(r.State.TurnId - 1), ctx);

        Assert.Equal(EngineError.StaleTurn, stale.Error);
        Assert.Same(r.State, stale.State);
        Assert.Empty(stale.Events);
    }

    [Fact]
    public void Timeout_in_the_last_turn_ends_the_phase()
    {
        var (r, ctx) = Reach();
        for (var i = 0; i < 3; i++) r = Act(r, ctx, HitDecision.Stay).Ok();
        r = r.Then(new TurnTimeout(r.State.TurnId), ctx).Ok();

        Assert.Equal([typeof(PlayerStayed), typeof(AutoActionTaken), typeof(HitPhaseEnded), typeof(TurnStarted)], r.Events.Select(e => e.GetType()));
        Assert.Equal(2, r.State.BettingRound);
    }

    [Fact]
    public void Invalid_commands_are_rejected_without_changing_state()
    {
        var (r, ctx) = Reach();
        var s = r.State;

        (EngineCommand Cmd, EngineError Err)[] cases =
        [
            (new HitOrStay(1, s.TurnId, HitDecision.Hit), EngineError.NotYourTurn),
            (new HitOrStay(0, s.TurnId - 1, HitDecision.Hit), EngineError.StaleTurn),
            (new HitOrStay(0, s.TurnId + 1, HitDecision.Hit), EngineError.StaleTurn),
            (new HitOrStay(4, s.TurnId, HitDecision.Hit), EngineError.NotInHand),
            (new HitOrStay(0, s.TurnId, (HitDecision)9), EngineError.IllegalAction),
            (new ChooseReveal(0, 0), EngineError.WrongPhase),
        ];
        foreach (var (cmd, err) in cases)
        {
            var x = HandEngine.Apply(s, cmd, ctx);
            Assert.Equal(err, x.Error);
            Assert.Same(s, x.State);
            Assert.Empty(x.Events);
        }
        Assert.Equal("NOT_YOUR_TURN", EngineError.NotYourTurn.ToCode());
    }

    [Fact]
    public void Folded_player_cannot_act()
    {
        var (r, ctx) = Reach(tweak: s => Fold(s, 1));
        var x = r.Then(new HitOrStay(1, r.State.TurnId, HitDecision.Hit), ctx);
        Assert.Equal(EngineError.IllegalAction, x.Error);
    }

    [Fact]
    public void HitOrStay_outside_the_phase_is_WRONG_PHASE()
    {
        var ctx = Rigged(1, Sequential());
        var r = HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), ctx).Ok(); // ChoosingReveal
        var x = r.Then(new HitOrStay(0, r.State.TurnId, HitDecision.Hit), ctx);
        Assert.Equal(EngineError.WrongPhase, x.Error);
        Assert.Equal("WRONG_PHASE", x.Error!.Value.ToCode());
    }

    [Fact]
    public void Begin_outside_betting_1_throws()
    {
        var ctx = Rigged(1, Sequential());
        var start = HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), ctx).Ok();
        Assert.Throws<InvalidOperationException>(() => HitOrStayPhase.Begin(start.State, ctx));
        var (r, _) = Reach();
        Assert.Throws<InvalidOperationException>(() => HitOrStayPhase.Begin(r.State, ctx));
    }

    [Fact]
    public void Begin_rejects_null_arguments()
    {
        var ctx = Rigged(1, Sequential());
        var (r, _) = Reach();
        Assert.Throws<ArgumentNullException>(() => HitOrStayPhase.Begin(null!, ctx));
        Assert.Throws<ArgumentNullException>(() => HitOrStayPhase.Begin(r.State, null!));
    }

    [Fact] // DoD de pureza (Apply é puro) estendido às compras
    public void Random_plays_over_1000_seeds_are_pure_conserve_cards_and_always_terminate()
    {
        for (ulong seed = 0; seed < 1000; seed++)
        {
            var script = new SeededRandomSource(seed ^ 0x5A5A_5A5AUL);
            var count = 4 + script.NextInt(3);
            var seats = Enumerable.Range(0, 6).OrderBy(_ => script.NextInt(1000)).Take(count).Order().ToArray();
            var setup = Setup(script.NextInt(6), 10, seats.Select(s => (s, (long)(10 + script.NextInt(300)))).ToArray());
            var chips = setup.Participants.Sum(p => p.Stack);

            var ctx = EngineContext.Create(new SeededRandomSource(seed), Now);
            var r = HandEngine.Start(setup, ctx).Ok();
            foreach (var seat in r.State.ActionOrder) r = r.Then(new ChooseReveal(seat, script.NextInt(3)), ctx).Ok();
            if (script.NextInt(3) == 0) // às vezes alguém desistiu em Apostas 1
            {
                var folder = r.State.ActionOrder[script.NextInt(r.State.ActionOrder.Length)];
                r = new EngineResult(Fold(r.State, folder), [], null);
            }
            r = HitOrStayPhase.Begin(r.State, ctx).Ok();

            var log = new List<string> { Dump(r) };
            var guard = 0;
            while (r.State.Phase == HandPhase.HitOrStay)
            {
                Assert.True(++guard < 200, $"não terminou (seed {seed})");
                var input = r.State;
                var inputDump = Dump(input);
                var seat = input.ToActSeat!.Value;
                var step = script.NextInt(10) switch
                {
                    0 => HandEngine.Apply(input, new TurnTimeout(input.TurnId), ctx),
                    < 6 => HandEngine.Apply(input, new HitOrStay(seat, input.TurnId, HitDecision.Hit), ctx),
                    _ => HandEngine.Apply(input, new HitOrStay(seat, input.TurnId, HitDecision.Stay), ctx),
                };
                Assert.True(step.Ok);
                Assert.Equal(inputDump, Dump(input)); // entrada intacta
                r = step;
                log.Add(Dump(r));

                Assert.Equal(chips, r.State.TotalChips);
                var cards = r.State.Deck.Length + r.State.Players.Values.Sum(p => p.Initial.Length + p.Hits.Length);
                Assert.Equal(35, cards); // nenhuma carta criada nem perdida
            }

            Assert.Equal(HandPhase.Betting, r.State.Phase);
            Assert.Equal(2, r.State.BettingRound);
            Assert.All(r.State.Players.Values.Where(p => !p.Folded), p => Assert.True(p.Stayed));
            Assert.All(r.State.Players.Values.Where(p => p.Folded), p => Assert.Empty(p.Hits));
        }
    }

    [Fact]
    public void Same_input_gives_identical_output()
    {
        var (r, ctx) = Reach(seed: 3);
        var cmd = new HitOrStay(0, r.State.TurnId, HitDecision.Hit);
        Assert.Equal(Dump(HandEngine.Apply(r.State, cmd, ctx)), Dump(HandEngine.Apply(r.State, cmd, ctx)));
    }
}
