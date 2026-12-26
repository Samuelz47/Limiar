using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using static Limiar.Engine.Tests.Betting.BetKit;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Betting;

/// <summary>BET-01..BET-09 (04 §B1) e casos de borda de 01 §5.2.</summary>
public class BettingTests
{
    private static void AssertBetting(EngineResult r, long currentBet, long minRaiseIncrement, params int[] acted)
    {
        var b = r.State.Betting!;
        Assert.Equal(currentBet, b.CurrentBet);
        Assert.Equal(minRaiseIncrement, b.MinRaiseIncrement);
        Assert.Equal(acted, b.Acted);
    }

    [Fact] // BET-01
    public void BET_01_ante_is_dead_money_and_round_1_starts_with_currentBet_zero()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);

        Assert.Equal(HandPhase.Betting, r.State.Phase);
        Assert.Equal(1, r.State.BettingRound);
        AssertBetting(r, 0, 10);
        Assert.All(r.State.Players.Values, p =>
        {
            Assert.Equal(0, p.RoundContrib);
            Assert.Equal(10, p.HandContrib);
            Assert.Equal(990, p.Stack);
        });
        Assert.Empty(r.State.Pots);

        var turn = r.Single<TurnStarted>();
        Assert.Equal(0, r.State.ToActSeat);
        Assert.Equal(new TurnStarted(r.State.TurnId, 0, HandPhase.Betting, 1, Now + 1_000 + 10_000), turn);
        Assert.Equal(new LegalActions(CanCheck: true, CallAmount: 0, CanFold: false, MinBet: 10, MinRaiseTo: null,
            MaxRaiseTo: 990, AllInAmount: 990), r.Legal());
        Assert.Equal(2, r.State.TurnId); // janela de revelação = 1
        Assert.Equal(turn.DeadlineMs, r.State.TurnDeadlineMs);
    }

    [Fact] // BET-02
    public void BET_02_fold_when_check_is_possible_is_illegal()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        r.Fails(EngineError.IllegalAction, BetAction.Fold);
        Assert.Equal("ILLEGAL_ACTION", EngineError.IllegalAction.ToCode());

        // Depois de uma aposta, fold passa a ser permitido.
        r = r.Act(BetAction.Bet, 20).Ok();
        Assert.True(r.Legal().CanFold);
        Assert.False(r.Legal().CanCheck);
        r = r.Act(BetAction.Fold).Ok();
        Assert.True(r.State.Players[1].Folded);
        Assert.Equal(new BetPlaced(1, BetAction.Fold, 0, 0, 990, 20, 60, false) { HandContrib = 10, Status = PlayerStatus.Folded }, r.Single<BetPlaced>());
    }

    [Fact] // BET-03
    public void BET_03_bet_below_the_ante_is_an_invalid_amount()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        r.Fails(EngineError.InvalidAmount, BetAction.Bet, 9);
        r.Fails(EngineError.InvalidAmount, BetAction.Bet, 0);
        r.Fails(EngineError.InvalidAmount, BetAction.Bet, -10);
        r.Fails(EngineError.InvalidAmount, BetAction.Bet, 991); // acima do stack
        r.Fails(EngineError.InvalidAmount, BetAction.Bet);      // sem valor
        Assert.Equal("INVALID_AMOUNT", EngineError.InvalidAmount.ToCode());

        r = r.Act(BetAction.Bet, 10).Ok();
        Assert.Equal(new BetPlaced(0, BetAction.Bet, 10, 10, 980, 10, 50, false) { HandContrib = 20, Status = PlayerStatus.Active }, r.Single<BetPlaced>());
        AssertBetting(r, 10, 10, 0);
    }

    [Fact]
    public void Bet_of_the_whole_stack_is_an_all_in()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Bet, 990).Ok();
        Assert.True(r.State.Players[0].AllIn);
        Assert.Equal(0, r.Stack(0));
        AssertBetting(r, 990, 990, 0);
    }

    [Fact] // BET-04
    public void BET_04_min_raise_after_a_bet_of_30_is_to_60()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Bet, 30).Ok();

        var legal = r.Legal();
        Assert.Equal(new TurnStarted(r.State.TurnId, 1, HandPhase.Betting, 1, T + 10_000), r.Single<TurnStarted>());
        Assert.Equal(new LegalActions(CanCheck: false, CallAmount: 30, CanFold: true, MinBet: null, MinRaiseTo: 60,
            MaxRaiseTo: 990, AllInAmount: 990), legal);

        r.Fails(EngineError.InvalidAmount, BetAction.Raise, 59);
        r.Fails(EngineError.InvalidAmount, BetAction.Raise, 991);
        r.Fails(EngineError.InvalidAmount, BetAction.Raise);
        r.Fails(EngineError.IllegalAction, BetAction.Bet, 60); // já há aposta: é raise

        // Raise mínimo: incremento de 30 → próximo raise mínimo para 90.
        r = r.Act(BetAction.Raise, 60).Ok();
        Assert.Equal(new BetPlaced(1, BetAction.Raise, 60, 60, 930, 60, 130, false) { HandContrib = 70, Status = PlayerStatus.Active }, r.Single<BetPlaced>());
        Assert.Equal(90, r.Legal().MinRaiseTo);

        // Raise maior: incremento de 90 → próximo raise mínimo para 240.
        r = r.Act(BetAction.Raise, 150).Ok();
        AssertBetting(r, 150, 90, 2);
        Assert.Equal(240, r.Legal().MinRaiseTo);
        Assert.Equal(150, r.Legal().CallAmount); // assento 3 ainda não pôs nada
    }

    [Fact] // BET-05
    public void BET_05_incomplete_all_in_does_not_reopen_for_players_who_already_acted()
    {
        // Assento 2 fica com 150 depois do ante.
        var r = Round1(10, 1000, 1000, 160, 1000)
            .Act(BetAction.Bet, 100).Ok()   // 0: incremento 100
            .Act(BetAction.Call).Ok();      // 1

        r = r.Act(BetAction.AllIn).Ok();    // 2: 150 → aumenta só 50 (< 100)
        Assert.Equal(new BetPlaced(2, BetAction.AllIn, 150, 150, 0, 150, 390, false) { HandContrib = 160, Status = PlayerStatus.AllIn }, r.Single<BetPlaced>());
        AssertBetting(r, 150, 100, 0, 1, 2); // incremento não muda; ninguém é reaberto

        // Assento 3 ainda não agiu: pode aumentar (para 150 + 100).
        Assert.Equal(new LegalActions(false, 150, true, null, 250, 990, 990), r.Legal());
        r = r.Act(BetAction.Call).Ok();

        // Assento 0 já agiu: só paga ou desiste.
        Assert.Equal(0, r.State.ToActSeat);
        Assert.Equal(new LegalActions(CanCheck: false, CallAmount: 50, CanFold: true, MinBet: null, MinRaiseTo: null,
            MaxRaiseTo: null, AllInAmount: null), r.Legal());
        r.Fails(EngineError.IllegalAction, BetAction.Raise, 250);
        r.Fails(EngineError.IllegalAction, BetAction.AllIn);
        r = r.Act(BetAction.Call).Ok();

        Assert.Equal(1, r.State.ToActSeat);
        r = r.Act(BetAction.Call).Ok();

        // Rodada fechada: todos com 150 na rodada.
        var ended = r.Single<BettingRoundEnded>();
        Assert.Equal(1, ended.Round);
        Assert.False(ended.Skipped);
        Assert.Empty(ended.UncalledReturned);
        Assert.Equal<Pot>([new Pot(640, [0, 1, 2, 3])], ended.Pots);
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
    }

    [Fact] // BET-05 (variante)
    public void BET_05_a_full_raise_after_an_incomplete_all_in_reopens_the_action()
    {
        var r = Round1(10, 1000, 1000, 160, 1000)
            .Act(BetAction.Bet, 100).Ok()
            .Act(BetAction.Call).Ok()
            .Act(BetAction.AllIn).Ok()       // incompleto: 150
            .Act(BetAction.Raise, 250).Ok(); // 3: completo (+100)

        AssertBetting(r, 250, 100, 3);
        Assert.Equal(0, r.State.ToActSeat);
        Assert.Equal(350, r.Legal().MinRaiseTo);
        Assert.Equal(890, r.Legal().AllInAmount); // reaberto: all-in volta a ser permitido
    }

    [Fact] // BET-06
    public void BET_06_complete_all_in_reopens_the_action()
    {
        // Assento 2 fica com 200 depois do ante.
        var r = Round1(10, 1000, 1000, 210, 1000)
            .Act(BetAction.Bet, 100).Ok()
            .Act(BetAction.Call).Ok()
            .Act(BetAction.AllIn).Ok(); // 200: aumenta 100 = incremento → completo

        AssertBetting(r, 200, 100, 2);
        r = r.Act(BetAction.Call).Ok();

        Assert.Equal(0, r.State.ToActSeat);
        Assert.Equal(new LegalActions(CanCheck: false, CallAmount: 100, CanFold: true, MinBet: null, MinRaiseTo: 300,
            MaxRaiseTo: 990, AllInAmount: 890), r.Legal());
        r = r.Act(BetAction.Raise, 300).Ok();
        AssertBetting(r, 300, 100, 0);
        Assert.Equal(1, r.State.ToActSeat);
        r = r.Act(BetAction.Call).Ok();
        Assert.Equal(3, r.State.ToActSeat); // 2 está all-in: pula
    }

    [Fact] // BET-07
    public void BET_07_everyone_all_in_on_the_ante_skips_both_betting_rounds_and_hits_still_happen()
    {
        var r = Round1(10, 10, 5, 10, 8);

        Assert.DoesNotContain(r.Events.OfType<TurnStarted>(), t => t.Phase == HandPhase.Betting);
        var ended = r.Single<BettingRoundEnded>();
        Assert.Equal(1, ended.Round);
        Assert.True(ended.Skipped);
        Assert.Empty(ended.UncalledReturned);
        Assert.Equal<Pot>([new Pot(20, [0, 1, 2, 3]), new Pot(9, [0, 2, 3]), new Pot(4, [0, 2])], ended.Pots);
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase); // compras acontecem
        Assert.Equal(new TurnStarted(r.State.TurnId, 0, HandPhase.HitOrStay, null, Now + 1_000 + 10_000),
            r.Events.OfType<TurnStarted>().Single()); // all-in participa das compras
        Assert.Null(r.State.Betting);
        Assert.Null(r.State.BettingRound);
        Assert.Equal<Pot>(ended.Pots, r.State.Pots);

        var r2 = Round2(r);
        var ended2 = r2.Single<BettingRoundEnded>();
        Assert.Equal(2, ended2.Round);
        Assert.True(ended2.Skipped);
        Assert.Empty(ended2.UncalledReturned);
        Assert.Empty(r2.Events.OfType<TurnStarted>());
        Assert.Equal(HandPhase.Showdown, r2.State.Phase);
        Assert.Equal(typeof(HitPhaseEnded), r2.Events[^2].GetType());
        Assert.Equal<Pot>(r.State.Pots, r2.State.Pots);
    }

    [Fact] // BET-07 (variante: só 1 jogador com fichas)
    public void BET_07_round_is_skipped_when_only_one_player_has_chips_to_bet()
    {
        var r = Round1(10, 1000, 10, 7, 10);
        Assert.True(r.Single<BettingRoundEnded>().Skipped);
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
        Assert.Equal(990, r.Stack(0)); // nada a devolver: ninguém apostou
        Assert.Equal(r.State.Pots.Sum(p => p.Amount), r.State.Players.Values.Sum(p => p.HandContrib));
    }

    [Fact] // BET-08
    public void BET_08_one_player_left_in_round_1_wins_by_forfeit_without_hits_or_showdown()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000)
            .Act(BetAction.Bet, 50).Ok()
            .Act(BetAction.Fold).Ok()
            .Act(BetAction.Fold).Ok();
        Assert.Equal(3, r.State.ToActSeat);

        r = r.Act(BetAction.Fold).Ok();
        Assert.Equal([typeof(BetPlaced), typeof(BettingRoundEnded)], r.Events.Select(e => e.GetType()));
        var ended = r.Single<BettingRoundEnded>();
        Assert.Equal<SeatAmount>([new SeatAmount(0, 50)], ended.UncalledReturned); // a aposta não paga volta
        Assert.Equal<Pot>([new Pot(40, [0])], ended.Pots);
        Assert.Equal(HandPhase.Payout, r.State.Phase); // sem compras, sem showdown
        Assert.Equal(990, r.Stack(0));
        Assert.Equal(10, r.State.Players[0].HandContrib);
        Assert.Null(r.State.ToActSeat);

        // Nenhum comando de aposta ou compra é aceito depois do W.O.
        r.Rejects(new PlaceBet(0, r.State.TurnId, BetAction.Check), EngineError.WrongPhase);
    }

    [Fact] // BET-08 (rodada 2: abertura com 1 só não desistente)
    public void BET_08_round_2_with_a_single_live_player_goes_to_payout()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        var afterHits = r.State with
        {
            Phase = HandPhase.HitOrStay,
            BettingRound = null,
            Betting = null,
            Players = r.State.Players
                .SetItem(1, r.State.Players[1] with { Folded = true })
                .SetItem(2, r.State.Players[2] with { Folded = true })
                .SetItem(3, r.State.Players[3] with { Folded = true }),
        };
        var r2 = BeginRound2(afterHits);
        Assert.Equal(HandPhase.Payout, r2.State.Phase);
        Assert.Equal<Pot>([new Pot(40, [0])], r2.State.Pots);
    }

    [Theory] // BET-09 = POT-03 (01 §10, Exemplo 3)
    [InlineData(1)]
    [InlineData(2)]
    public void BET_09_uncalled_bet_of_180_returns_before_BuildPots(int round)
    {
        // A=0, B=1, C=2, D=3. D fica com 120 depois do ante.
        var r = Round1(10, 1000, 1000, 1000, 130);
        if (round == 2)
        {
            r = r.Act(BetAction.Check).Ok().Act(BetAction.Check).Ok().Act(BetAction.Check).Ok().Act(BetAction.Check).Ok();
            Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
            r = Round2(r);
            Assert.Equal(2, r.Single<TurnStarted>().BettingRound);
            Assert.Equal(2, r.State.BettingRound);
        }

        r = r.Act(BetAction.Check).Ok()      // A
             .Act(BetAction.Check).Ok()      // B
             .Act(BetAction.Bet, 300).Ok()   // C
             .Act(BetAction.AllIn).Ok()      // D: 120
             .Act(BetAction.Fold).Ok();      // A
        Assert.Equal(1, r.State.ToActSeat);
        r = r.Act(BetAction.Fold).Ok();      // B

        var ended = r.Single<BettingRoundEnded>();
        Assert.Equal(round, ended.Round);
        Assert.Equal<SeatAmount>([new SeatAmount(2, 180)], ended.UncalledReturned);
        Assert.Equal(870, r.Stack(2));
        Assert.Equal(130, r.State.Players[2].HandContrib);
        Assert.Equal(130, r.State.Players[3].HandContrib);
        Assert.Equal<Pot>([new Pot(280, [2, 3])], ended.Pots); // 120 de cada + antes
        // P-28: valores finais de todos, já com os 180 devolvidos; quem parou nas compras volta a `stayed`.
        Assert.Equal<SeatChips>([new(0, 990, 10, PlayerStatus.Folded), new(1, 990, 10, PlayerStatus.Folded),
            new(2, 870, 130, round == 1 ? PlayerStatus.Active : PlayerStatus.Stayed), new(3, 0, 130, PlayerStatus.AllIn)], ended.Seats);
        Assert.Equal(round == 1 ? HandPhase.HitOrStay : HandPhase.Showdown, r.State.Phase);
        Assert.All(r.State.Players.Values, p => Assert.Equal(0, p.RoundContrib));
    }

    [Fact]
    public void Uncalled_all_in_excess_returns_and_the_player_is_no_longer_all_in()
    {
        var r = Round1(10, 500, 300, 1000, 1000)
            .Act(BetAction.AllIn).Ok()   // 0: 490
            .Act(BetAction.Call).Ok();   // 1: 290 → all-in por menos
        Assert.True(r.State.Players[1].AllIn);
        Assert.Equal(new BetPlaced(1, BetAction.Call, 290, 290, 0, 490, 820, false) { HandContrib = 300, Status = PlayerStatus.AllIn }, r.Single<BetPlaced>());

        r = r.Act(BetAction.Fold).Ok().Act(BetAction.Fold).Ok();

        Assert.Equal<SeatAmount>([new SeatAmount(0, 200)], r.Single<BettingRoundEnded>().UncalledReturned);
        var a = r.State.Players[0];
        Assert.False(a.AllIn);
        Assert.Equal(200, a.Stack);
        Assert.Equal(300, a.HandContrib);
        Assert.Equal<Pot>([new Pot(620, [0, 1])], r.State.Pots);
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);

        // Na rodada 2 só A tem fichas: rodada pulada.
        var r2 = Round2(r);
        Assert.True(r2.Single<BettingRoundEnded>().Skipped);
        Assert.Equal(HandPhase.Showdown, r2.State.Phase);
    }

    [Fact]
    public void Opening_all_in_below_the_ante_is_incomplete()
    {
        // Assento 1 fica com 5 (< ante) depois do ante.
        var r = Round1(10, 1000, 15, 1000, 1000).Act(BetAction.Check).Ok();
        Assert.Equal(new LegalActions(true, 0, false, null, null, null, 5), r.Legal());
        r.Fails(EngineError.InvalidAmount, BetAction.Bet, 5);
        r.Fails(EngineError.InvalidAmount, BetAction.Bet, 10);

        r = r.Act(BetAction.AllIn).Ok();
        AssertBetting(r, 5, 10, 0, 1);

        // 2 não agiu: pode aumentar para 5 + 10.
        Assert.Equal(new LegalActions(false, 5, true, null, 15, 990, 990), r.Legal());
        r = r.Act(BetAction.Call).Ok().Act(BetAction.Call).Ok();

        // 0 já tinha dado check: só paga ou desiste.
        Assert.Equal(new LegalActions(false, 5, true, null, null, null, null), r.Legal());
        r = r.Act(BetAction.Call).Ok();
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
        Assert.Equal<Pot>([new Pot(60, [0, 1, 2, 3])], r.State.Pots);
    }

    [Fact]
    public void Player_short_of_a_min_raise_can_only_call_fold_or_go_all_in()
    {
        // Assento 1 fica com 50 depois do ante.
        var r = Round1(10, 1000, 60, 1000, 1000).Act(BetAction.Bet, 40).Ok();
        Assert.Equal(new LegalActions(false, 40, true, null, null, null, 50), r.Legal());
        r.Fails(EngineError.InvalidAmount, BetAction.Raise, 50);
        r.Fails(EngineError.InvalidAmount, BetAction.Raise, 80);

        r = r.Act(BetAction.AllIn).Ok(); // +10 < 40: incompleto
        AssertBetting(r, 50, 40, 0, 1);
    }

    [Fact]
    public void All_in_that_is_exactly_a_call_is_allowed_after_the_action_was_closed()
    {
        // 0 aposta, 1 dá all-in incompleto, 2 e 3 pagam: 0 já agiu e deve 50.
        var r = Round1(10, 1000, 160, 1000, 1000)
            .Act(BetAction.Bet, 100).Ok()
            .Act(BetAction.AllIn).Ok()      // 150: incompleto
            .Act(BetAction.Call).Ok()       // 2
            .Act(BetAction.Call).Ok();      // 3
        Assert.Equal(0, r.State.ToActSeat);
        Assert.Null(r.Legal().AllInAmount);

        // Variante com stack curto: o all-in cabe no valor a pagar.
        var s = r.State with { Players = r.State.Players.SetItem(0, r.State.Players[0] with { Stack = 30 }) };
        var legal = BettingRules.Legal(s, 0)!;
        Assert.Equal(30, legal.CallAmount);
        Assert.Equal(30, legal.AllInAmount);
    }

    [Fact]
    public void Illegal_actions_and_amounts_are_rejected_without_changing_state()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        r.Fails(EngineError.IllegalAction, BetAction.Call);        // nada a pagar
        r.Fails(EngineError.IllegalAction, BetAction.Raise, 20);   // ninguém apostou
        r.Fails(EngineError.InvalidAmount, BetAction.Check, 0);    // check não leva valor
        r.Fails(EngineError.InvalidAmount, BetAction.AllIn, 990);
        r.Fails(EngineError.IllegalAction, (BetAction)99);

        r = r.Act(BetAction.Bet, 20).Ok();
        r.Fails(EngineError.IllegalAction, BetAction.Check);       // há valor a pagar
        r.Fails(EngineError.InvalidAmount, BetAction.Call, 20);
        r.Fails(EngineError.InvalidAmount, BetAction.Fold, 0);
    }

    [Fact]
    public void Commands_from_the_wrong_seat_turn_or_phase_are_rejected()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        var turn = r.State.TurnId;

        r.Rejects(new PlaceBet(4, turn, BetAction.Check), EngineError.NotInHand);
        r.Rejects(new PlaceBet(1, turn, BetAction.Check), EngineError.NotYourTurn);
        r.Rejects(new PlaceBet(0, turn - 1, BetAction.Check), EngineError.StaleTurn);
        r.Rejects(new PlaceBet(0, turn + 1, BetAction.Check), EngineError.StaleTurn);
        r.Rejects(new ChooseReveal(0, 1), EngineError.WrongPhase);
        Assert.Equal("NOT_YOUR_TURN", EngineError.NotYourTurn.ToCode());

        // PlaceBet fora das apostas.
        var ctx = Ctx();
        var dealing = HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), ctx).Ok();
        dealing.Rejects(new PlaceBet(0, dealing.State.TurnId, BetAction.Check), EngineError.WrongPhase);
    }

    [Fact] // AFK-01 no nível do motor
    public void Timeout_with_nothing_to_call_checks_and_counts_a_strike()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        var t = HandEngine.Apply(r.State, new TurnTimeout(r.State.TurnId), Ctx()).Ok();

        Assert.Equal([typeof(BetPlaced), typeof(AutoActionTaken), typeof(TurnStarted)], t.Events.Select(e => e.GetType()));
        Assert.Equal(new BetPlaced(0, BetAction.Check, 0, 0, 990, 0, 40, true) { HandContrib = 10, Status = PlayerStatus.Active }, t.Single<BetPlaced>());
        Assert.Equal(new AutoActionTaken(0, "betTimeout"), t.Single<AutoActionTaken>());
        Assert.Equal(1, t.State.ToActSeat);
        Assert.Equal(T + 10_000, t.Single<TurnStarted>().DeadlineMs);
        Assert.Equal(r.State.TurnId + 1, t.State.TurnId);
    }

    [Fact] // AFK-02 no nível do motor
    public void Timeout_facing_a_bet_folds_and_counts_a_strike()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000).Act(BetAction.Bet, 20).Ok();
        var t = HandEngine.Apply(r.State, new TurnTimeout(r.State.TurnId), Ctx()).Ok();

        Assert.Equal(new BetPlaced(1, BetAction.Fold, 0, 0, 990, 20, 60, true) { HandContrib = 10, Status = PlayerStatus.Folded }, t.Single<BetPlaced>());
        Assert.Equal(new AutoActionTaken(1, "betTimeout"), t.Single<AutoActionTaken>());
        Assert.True(t.State.Players[1].Folded);
        Assert.Equal(2, t.State.ToActSeat);
    }

    [Fact] // AFK-05 nas apostas
    public void Stale_timeout_in_betting_is_ignored()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        r.Rejects(new TurnTimeout(r.State.TurnId - 1), EngineError.StaleTurn);
        var next = r.Act(BetAction.Check).Ok();
        next.Rejects(new TurnTimeout(r.State.TurnId), EngineError.StaleTurn);
    }

    [Fact]
    public void Turn_order_skips_folded_and_all_in_players_and_wraps_around()
    {
        // Botão 2 → ordem 3, 4, 0, 1.
        var ctx = Ctx();
        var r = HandEngine.Start(Setup(2, 10, (0, 1000), (1, 1000), (3, 1000), (4, 60)), ctx).Ok();
        foreach (var seat in r.State.ActionOrder)
            r = r.Then(new ChooseReveal(seat, 0), ctx).Ok();
        Assert.Equal(3, r.State.ToActSeat);

        r = r.Act(BetAction.Check).Ok()     // 3
             .Act(BetAction.AllIn).Ok()     // 4: 50 (completo, ≥ ante)
             .Act(BetAction.Fold).Ok()      // 0
             .Act(BetAction.Raise, 100).Ok(); // 1
        Assert.Equal(3, r.State.ToActSeat); // dá a volta e pula 4 (all-in) e 0 (fold)
        r = r.Act(BetAction.Call).Ok();
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
        Assert.Equal<Pot>([new Pot(190, [1, 3, 4]), new Pot(100, [1, 3])], r.State.Pots);
    }

    [Fact]
    public void Legal_is_null_off_turn_or_out_of_betting()
    {
        var r = Round1(10, 1000, 1000, 1000, 1000);
        Assert.Null(BettingRules.Legal(r.State, 1));
        Assert.NotNull(BettingRules.Legal(r.State, 0));

        var dealing = HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), Ctx()).Ok();
        Assert.Null(BettingRules.Legal(dealing.State, 0));
        Assert.Throws<ArgumentNullException>(() => BettingRules.Legal(null!, 0));
    }

    [Fact]
    public void Bet_action_codes_match_the_protocol()
    {
        Assert.Equal("check", BetAction.Check.ToCode());
        Assert.Equal("call", BetAction.Call.ToCode());
        Assert.Equal("bet", BetAction.Bet.ToCode());
        Assert.Equal("raise", BetAction.Raise.ToCode());
        Assert.Equal("allIn", BetAction.AllIn.ToCode());
        Assert.Equal("fold", BetAction.Fold.ToCode());
        Assert.Throws<ArgumentOutOfRangeException>(() => ((BetAction)99).ToCode());
    }
}
