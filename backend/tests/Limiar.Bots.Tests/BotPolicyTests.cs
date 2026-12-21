using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using static Limiar.Bots.Tests.BotKit;

namespace Limiar.Bots.Tests;

/// <summary>BOT-01 (01 §9.4) e a tabela de decisão de 01 §9.3, perfil a perfil, sobre mãos reais do engine.</summary>
public class Bot01ExampleTests
{
    [Fact] // BOT-01: U, P_bust, Est e H do exemplo
    public void BOT_01_reading_matches_the_worked_example()
    {
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals);
        var r = HandReading.Read(SeatViewProjector.Project(state, 0), Params.Strength);

        Assert.Equal(8, r.Total);
        Assert.Equal(new Dictionary<int, int> { [-1] = 7, [1] = 6, [2] = 5, [3] = 4, [4] = 3, [5] = 2, [6] = 2, [7] = 0 }, r.Unseen);
        Assert.Equal(29, r.UnseenCount);
        Assert.Equal(55, r.UnseenSum);
        Assert.Equal(55.0 / 29, r.MeanU, 12);
        Assert.Equal(16, r.BustCount);
        Assert.Equal(16.0 / 29, r.PBust, 12);

        // Est = aberta + 2 × meanU: 10,79 (> L → 1), 8,79 (round 9 ≠ 8 → 0), 5,79 (T maior → 1).
        Assert.Equal([1, 2, 3], r.Opponents.Select(o => o.Seat));
        Assert.Equal([10.79, 8.79, 5.79], r.Opponents.Select(o => Math.Round(o.Est, 2)));
        Assert.Equal([1.0, 0.0, 1.0], r.Opponents.Select(o => o.Beat));
        Assert.Equal(0.4 * 8 / 9 + 0.59 * 2 / 3, r.Strength, 12);
        Assert.Equal(0.749, Math.Round(r.Strength, 3));
    }

    [Theory] // BOT-01: toCall == 0 → Conservador ¼ pote, Agressivo ⅜ pote, Blefador ⅜ pote (pote = 4 antes de 10)
    [InlineData(BotProfile.Conservative, 10)]
    [InlineData(BotProfile.Aggressive, 20)] // ⅜ × 40 = 15 → 20
    [InlineData(BotProfile.Bluffer, 20)]
    public void BOT_01_betting_with_nothing_to_call(BotProfile profile, long bet)
    {
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals);
        Assert.Equal(0, state.ToActSeat);

        var d = Decide(Params, state, 0, profile);

        Assert.False(d.IsFallback);
        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.Bet, bet), d.Command);
    }

    [Theory] // BOT-01: P_bust = 16/29 ≈ 0,552 → todos os perfis param
    [InlineData(BotProfile.Conservative)]
    [InlineData(BotProfile.Aggressive)]
    [InlineData(BotProfile.Bluffer)]
    public void BOT_01_every_profile_stays(BotProfile profile)
    {
        var (state, ctx) = Betting1(9, Bot01Hands, Bot01Reveals);
        state = AllCheck(state, ctx);
        Assert.Equal(HandPhase.HitOrStay, state.Phase);
        Assert.Equal(0, state.ToActSeat);

        var d = Decide(NoNoise, state, 0, profile);

        Assert.Equal(new HitOrStay(0, state.TurnId, HitDecision.Stay), d.Command);
    }
}

public class RevealRuleTests
{
    // L = 12. Bot (assento 0) com 4, 4, 3 = 11: forte (H ≈ 0,97). Oponentes ainda com as 3 fechadas.
    private static readonly sbyte[][] Strong = [[4, 3, 4], [1, 1, 1], [2, 2, 2], [-1, -1, -1]];
    // L = 5. Bot com 6, 7, −1 = 12: estourado (H = 0).
    private static readonly sbyte[][] Weak = [[6, 7, -1], [1, 1, 1], [2, 2, 2], [-1, -1, -1]];

    [Fact]
    public void Conservative_shows_the_median_and_aggressive_the_highest()
    {
        var (state, _) = Dealt(5, [[6, -1, 2], [1, 1, 1], [2, 2, 2], [3, 3, 3]]);

        Assert.Equal(new ChooseReveal(0, 2), Decide(Params, state, 0, BotProfile.Conservative).Command); // −1 < 2 < 6
        Assert.Equal(new ChooseReveal(0, 0), Decide(Params, state, 0, BotProfile.Aggressive).Command);
    }

    [Fact]
    public void Ties_are_resolved_by_slot_deterministically()
    {
        var (state, _) = Dealt(5, [[2, 5, 2], [1, 1, 1], [2, 2, 2], [3, 3, 3]]);

        Assert.Equal(new ChooseReveal(0, 2), Decide(Params, state, 0, BotProfile.Conservative).Command); // (2,s0) (2,s2) (5,s1)
        Assert.Equal(new ChooseReveal(0, 1), Decide(Params, state, 0, BotProfile.Aggressive).Command);

        (state, _) = Dealt(5, [[5, 2, 5], [1, 1, 1], [2, 2, 2], [3, 3, 3]]);
        Assert.Equal(new ChooseReveal(0, 0), Decide(Params, state, 0, BotProfile.Conservative).Command); // (2,s1) (5,s0) (5,s2)
        Assert.Equal(new ChooseReveal(0, 0), Decide(Params, state, 0, BotProfile.Aggressive).Command);   // maior empatada → menor slot
    }

    [Theory]
    [InlineData(true, 999_999, 1)] // forte → mostra a menor (3, slot 1)
    [InlineData(true, 0, 0)]       // forte + inversão (20%) → mostra a maior (4, menor slot)
    [InlineData(false, 999_999, 1)] // fraco → mostra a maior (7, slot 1)
    [InlineData(false, 0, 2)]       // fraco + inversão → mostra a menor (−1, slot 2)
    public void Bluffer_hides_strength_and_inverts_with_chance(bool strong, int roll, int slot)
    {
        var (state, _) = strong ? Dealt(12, Strong) : Dealt(5, Weak);
        var h = HandReading.Read(SeatViewProjector.Project(state, 0), Params.Strength).Strength;
        Assert.True(strong ? h >= 0.60 : h < 0.60);

        var d = Decide(Params, state, 0, BotProfile.Bluffer, new ScriptedRandomSource(roll));

        Assert.Equal(new ChooseReveal(0, slot), d.Command);
    }

    [Fact]
    public void No_decision_after_choosing_or_outside_the_bot_turn()
    {
        var (state, ctx) = Dealt(5, [[6, -1, 2], [1, 1, 1], [2, 2, 2], [3, 3, 3]]);
        state = Ok(HandEngine.Apply(state, new ChooseReveal(0, 1), ctx));
        var policy = new BotPolicy(Params);

        Assert.Null(policy.Decide(Context(state, 0, BotProfile.Aggressive))); // já escolheu
        Assert.NotNull(policy.Decide(Context(state, 1, BotProfile.Aggressive)));

        for (var s = 1; s < 4; s++)
            state = Ok(HandEngine.Apply(state, new ChooseReveal(s, 0), ctx));
        Assert.Equal(0, state.ToActSeat);
        Assert.Null(policy.Decide(Context(state, 1, BotProfile.Aggressive))); // apostas: não é a vez do 1
    }
}

public class DrawRuleTests
{
    private static HandState HitPhase(int limit, sbyte[][] hands)
    {
        var (state, ctx) = Betting1(limit, hands, [0, 0, 0, 0]);
        state = AllCheck(state, ctx);
        Assert.Equal(HandPhase.HitOrStay, state.Phase);
        Assert.Equal(0, state.ToActSeat);
        return state;
    }

    private static HitDecision Draw(HandState state, BotProfile profile) =>
        ((HitOrStay)Decide(NoNoise, state, 0, profile).Command).Decision;

    [Theory]
    [InlineData(BotProfile.Conservative)]
    [InlineData(BotProfile.Aggressive)]
    [InlineData(BotProfile.Bluffer)]
    public void Total_equal_to_limit_always_stays(BotProfile profile)
    {
        var state = HitPhase(5, [[-1, 4, 2], [1, 1, 1], [2, 2, 2], [3, 3, 3]]);
        Assert.Equal(HitDecision.Stay, Draw(state, profile));
    }

    [Theory]
    [InlineData(BotProfile.Conservative)]
    [InlineData(BotProfile.Aggressive)]
    [InlineData(BotProfile.Bluffer)]
    public void Safe_hand_hits(BotProfile profile)
    {
        // L = 12, T = 1: nenhuma carta estoura (P_bust = 0).
        var state = HitPhase(12, [[1, 1, -1], [1, 2, 2], [2, 3, 3], [3, 4, 4]]);
        Assert.Equal(0.0, HandReading.Read(SeatViewProjector.Project(state, 0), Params.Strength).PBust);
        Assert.Equal(HitDecision.Hit, Draw(state, profile));
    }

    [Theory] // P_bust = 9/29 ≈ 0,310: acima do limiar base de todos (0,28 / 0,27 / 0,30), mas abaixo do limiar + bônus (0,33 / 0,32 / 0,35)
    [InlineData(true, BotProfile.Aggressive, HitDecision.Hit)]
    [InlineData(false, BotProfile.Aggressive, HitDecision.Stay)]
    [InlineData(true, BotProfile.Conservative, HitDecision.Hit)]
    [InlineData(false, BotProfile.Conservative, HitDecision.Stay)]
    [InlineData(true, BotProfile.Bluffer, HitDecision.Hit)]
    [InlineData(false, BotProfile.Bluffer, HitDecision.Stay)]
    public void Estimate_bonus_raises_the_bust_threshold(bool opponentsLookValid, BotProfile profile, HitDecision expected)
    {
        sbyte[][] hands = opponentsLookValid
            ? [[4, -1, -1], [-1, 1, 1], [-1, 2, 2], [-1, 3, 3]]  // mostram −1: Est ≈ 4,4 ∈ (T, L]
            : [[4, -1, -1], [1, 2, 2], [1, 2, 2], [1, 3, 3]];   // mostram 1: Est ≈ 6,0 > L
        var state = HitPhase(5, hands);
        var r = HandReading.Read(SeatViewProjector.Project(state, 0), Params.Strength);
        Assert.Equal(2, r.Total);
        Assert.Equal(9.0 / 29, r.PBust, 12);
        Assert.Equal(opponentsLookValid, r.AnyValidEstimateAbove);

        Assert.Equal(expected, Draw(state, profile));
    }

    [Theory] // T > L: Hit só se T − L ≤ 2 e P_neg ≥ 0,15 (aqui P_neg = 7/29 ≈ 0,24)
    [InlineData(new sbyte[] { 3, 2, 2 }, HitDecision.Hit)]  // T = 7, L = 5: +2
    [InlineData(new sbyte[] { 3, 3, 2 }, HitDecision.Stay)] // T = 8: +3
    public void Busted_hand_hits_only_close_to_the_limit_with_minus_ones_left(sbyte[] bot, HitDecision expected)
    {
        var state = HitPhase(5, [bot, [1, 1, 1], [2, 4, 4], [4, 5, 5]]);
        var r = HandReading.Read(SeatViewProjector.Project(state, 0), Params.Strength);
        Assert.True(r.Busted);
        Assert.Equal(0.0, r.Strength);
        Assert.Equal(7.0 / 29, r.PNeg, 12);

        foreach (var profile in Profiles)
            Assert.Equal(expected, Draw(state, profile));
    }

    [Fact] // ε = 5%: Hit ↔ Stay, medido sobre as sementes reais de 20.000 turnos
    public void Noise_flips_about_five_percent_of_draw_decisions()
    {
        var (state, ctx) = Betting1(9, Bot01Hands, Bot01Reveals);
        state = AllCheck(state, ctx);
        const int n = 20_000;
        var flipped = 0;
        for (var turn = 0; turn < n; turn++)
        {
            var at = state with { TurnId = state.TurnId + turn };
            if (((HitOrStay)Decide(Params, at, 0, BotProfile.Conservative).Command).Decision == HitDecision.Hit)
                flipped++;
        }
        Assert.InRange(flipped / (double)n, 0.045, 0.055);
    }
}

public class BettingRuleTests
{
    // Bot no assento 1 com 3, 4, 1 (o mesmo H ≈ 0,756 do BOT-01); o assento 0 mostra 7 e aposta 20.
    private static readonly sbyte[][] FacingBet = [[7, 1, 1], [3, 4, 1], [5, 2, 2], [2, 3, 3]];

    // L = 12. Assento 1 com 4, 3, 4 = 11 e todos os outros estimados abaixo (H = 0,957).
    private static readonly sbyte[][] StrongAtSeat1 = [[1, 1, 1], [4, 3, 4], [1, 2, 2], [1, 3, 3]];

    private static HandState AfterOpeningBet(sbyte[][] hands, long bet = 20, long[]? stacks = null, int limit = 9)
    {
        var (state, ctx) = Betting1(limit, hands, [0, 0, 0, 0], stacks);
        return Ok(HandEngine.Apply(state, new PlaceBet(0, state.TurnId, BetAction.Bet, bet), ctx));
    }

    [Theory] // toCall = 20, pote = 60 → PO = 20/80 = 0,25
    [InlineData(BotProfile.Conservative, BetAction.Call, null)] // 0,749 < 0,93; ≥ 0,25 + 0,25
    [InlineData(BotProfile.Aggressive, BetAction.Call, null)]   // < 0,95; ≥ 0,25 + 0,30
    [InlineData(BotProfile.Bluffer, BetAction.Call, null)]      // < 0,93; ≥ 0,25 + 0,22
    public void Facing_a_bet_raise_or_call_by_profile(BotProfile profile, BetAction action, long? amount)
    {
        var state = AfterOpeningBet(FacingBet);
        Assert.Equal(1, state.ToActSeat);

        var d = Decide(NoNoise, state, 1, profile);

        Assert.False(d.IsFallback);
        Assert.Equal(new PlaceBet(1, state.TurnId, action, amount), d.Command);
    }

    [Theory] // Mão quase máxima (H ≥ 0,95) enfrentando aposta: raise 2 × 20
    [InlineData(BotProfile.Conservative)]
    [InlineData(BotProfile.Aggressive)]
    [InlineData(BotProfile.Bluffer)]
    public void Very_strong_hand_raises_a_bet(BotProfile profile)
    {
        var state = AfterOpeningBet(StrongAtSeat1, limit: 12);

        var d = Decide(NoNoise, state, 1, profile);

        Assert.False(d.IsFallback);
        Assert.Equal(new PlaceBet(1, state.TurnId, BetAction.Raise, 40), d.Command);
    }

    [Theory]
    [InlineData(BotProfile.Conservative)]
    [InlineData(BotProfile.Aggressive)]
    [InlineData(BotProfile.Bluffer)] // 3 oponentes ativos: sem blefe de raise
    public void Busted_hand_folds_to_a_bet(BotProfile profile)
    {
        var state = AfterOpeningBet([[5, 1, 1], [6, 6, 5], [2, 3, 3], [4, 2, 2]]);

        var d = Decide(NoNoise, state, 1, profile, new ScriptedRandomSource(0));

        Assert.Equal(new PlaceBet(1, state.TurnId, BetAction.Fold), d.Command);
    }

    [Theory] // Blefador fraco com ≤ 2 oponentes ativos: raise 2 × currentBet com 15% de chance
    [InlineData(0, BetAction.Raise, 40L)]
    [InlineData(999_999, BetAction.Fold, null)]
    public void Bluffer_bluff_raises_against_two_opponents(int roll, BetAction action, long? amount)
    {
        var (state, ctx) = Betting1(9, [[5, 1, 1], [2, 3, 3], [6, 6, 5], [4, 2, 2]], [0, 0, 0, 0]);
        state = Ok(HandEngine.Apply(state, new PlaceBet(0, state.TurnId, BetAction.Bet, 20), ctx));
        state = Ok(HandEngine.Apply(state, new PlaceBet(1, state.TurnId, BetAction.Fold), ctx));
        Assert.Equal(2, state.ToActSeat);

        var d = Decide(NoNoise, state, 2, BotProfile.Bluffer, new ScriptedRandomSource(roll));

        Assert.Equal(new PlaceBet(2, state.TurnId, action, amount), d.Command);
    }

    [Theory] // Blefador fraco com toCall == 0: Bet ⅜ pote com 25% de chance
    [InlineData(0, BetAction.Bet, 20L)]
    [InlineData(999_999, BetAction.Check, null)]
    public void Bluffer_bluff_bets_when_checked_to(int roll, BetAction action, long? amount)
    {
        var (state, _) = Betting1(9, [[6, 6, 5], [5, 1, 1], [2, 3, 3], [4, 2, 2]], [0, 0, 0, 0]);

        var d = Decide(NoNoise, state, 0, BotProfile.Bluffer, new ScriptedRandomSource(roll));

        Assert.Equal(new PlaceBet(0, state.TurnId, action, amount), d.Command);
    }

    [Theory] // D-103: H vai no máximo a 0,99, então o all-in por força (1,00) não dispara
    [InlineData(BotProfile.Conservative, 10L)]
    [InlineData(BotProfile.Aggressive, 20L)]
    [InlineData(BotProfile.Bluffer, 20L)]
    public void Strongest_hand_does_not_shove_by_strength(BotProfile profile, long bet)
    {
        var (state, _) = Betting1(11, [[4, 3, 4], [1, 1, 1], [1, 2, 2], [1, 3, 3]], [0, 0, 0, 0]);
        Assert.Equal(0.99, HandReading.Read(SeatViewProjector.Project(state, 0), Params.Strength).Strength, 12);

        var d = Decide(NoNoise, state, 0, profile);

        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.Bet, bet), d.Command);
    }

    [Fact] // O atalho continua no código: com o limiar baixado no arquivo, a mão forte vai all-in
    public void Lower_all_in_threshold_still_shoves()
    {
        var p = NoNoise with { Betting = NoNoise.Betting with { Conservative = NoNoise.Betting.Conservative with { AllInMinH = 0.90 } } };
        var (state, _) = Betting1(11, [[4, 3, 4], [1, 1, 1], [1, 2, 2], [1, 3, 3]], [0, 0, 0, 0]);

        var d = Decide(p, state, 0, BotProfile.Conservative);

        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.AllIn), d.Command);
    }

    [Fact] // Bet ¼ pote = 10 > 50% de um stack de 15 → AllIn
    public void Bet_committing_more_than_half_the_stack_becomes_all_in()
    {
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals, stacks: [25, 1000, 1000, 1000]);

        var d = Decide(NoNoise, state, 0, BotProfile.Conservative);

        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.AllIn), d.Command);
    }

    [Fact] // stack < ante: não há Bet legal; a única agressão é o AllIn
    public void Short_stack_that_wants_to_bet_goes_all_in()
    {
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals, stacks: [15, 1000, 1000, 1000]);
        Assert.Null(BettingRules.Legal(state, 0)!.MinBet);

        var d = Decide(NoNoise, state, 0, BotProfile.Conservative);

        Assert.False(d.IsFallback);
        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.AllIn), d.Command);
    }

    [Fact] // Arredondado ao ante: pote 4 × 15 = 60 → ¼ = 15; ⅜ = 22,5 → 30
    public void Bet_amount_is_rounded_to_a_multiple_of_the_ante()
    {
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals, ante: 15);

        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.Bet, 15), Decide(NoNoise, state, 0, BotProfile.Conservative).Command);
        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.Bet, 30), Decide(NoNoise, state, 0, BotProfile.Bluffer).Command);
    }

    [Fact] // Ruído: Fold → Call
    public void Noise_turns_fold_into_call()
    {
        var state = AfterOpeningBet([[5, 1, 1], [6, 6, 5], [2, 3, 3], [4, 2, 2]]);

        var d = Decide(Params, state, 1, BotProfile.Conservative, new ScriptedRandomSource(0));

        Assert.Equal(new PlaceBet(1, state.TurnId, BetAction.Call), d.Command);
    }

    [Theory] // Ruído: Call → Fold ou raise mínimo (currentBet 20 + incremento 20 = 40), nunca all-in
    [InlineData(0, BetAction.Fold, null)]
    [InlineData(1, BetAction.Raise, 40L)]
    public void Noise_turns_call_into_fold_or_min_raise(int neighbour, BetAction action, long? amount)
    {
        var state = AfterOpeningBet(FacingBet);

        var d = Decide(Params, state, 1, BotProfile.Aggressive, new ScriptedRandomSource(0, neighbour));

        Assert.Equal(new PlaceBet(1, state.TurnId, action, amount), d.Command);
    }

    [Fact] // Ruído: raise → Call
    public void Noise_turns_raise_into_call()
    {
        var state = AfterOpeningBet(StrongAtSeat1, limit: 12);

        var d = Decide(Params, state, 1, BotProfile.Conservative, new ScriptedRandomSource(0));

        Assert.Equal(new PlaceBet(1, state.TurnId, BetAction.Call), d.Command);
    }

    [Fact] // Ruído nunca empurra para all-in: Fold → Call não acontece quando o call seria all-in
    public void Noise_never_turns_fold_into_an_all_in_call()
    {
        var state = AfterOpeningBet([[5, 1, 1], [6, 6, 5], [2, 3, 3], [4, 2, 2]], bet: 40, stacks: [1000, 30, 1000, 1000]);
        Assert.Equal(20, BettingRules.Legal(state, 1)!.CallAmount); // stack 20 ≤ toCall 40

        var d = Decide(Params, state, 1, BotProfile.Conservative, new ScriptedRandomSource(0));

        Assert.Equal(new PlaceBet(1, state.TurnId, BetAction.Fold), d.Command);
    }

    [Fact]
    public void Missing_legal_object_in_a_betting_turn_is_a_fallback_to_the_timeout_action()
    {
        var state = AfterOpeningBet(FacingBet);
        var ctx = Context(state, 1, BotProfile.Aggressive) with { Legal = null };

        var d = new BotPolicy(Params).Decide(ctx)!;

        Assert.True(d.IsFallback);
        Assert.Equal(new PlaceBet(1, state.TurnId, BetAction.Fold), d.Command);
    }

    [Fact] // Legal inconsistente com a projeção: a ação calculada é ilegal → ação de timeout, marcada como BOT_FALLBACK
    public void Illegal_computed_action_falls_back_to_the_timeout_action_and_is_flagged()
    {
        var (state, _) = Betting1(9, Bot01Hands, Bot01Reveals);
        var legal = new LegalActions(CanCheck: false, CallAmount: 0, CanFold: true, MinBet: null, MinRaiseTo: null, MaxRaiseTo: null, AllInAmount: null);
        var ctx = Context(state, 0, BotProfile.Conservative) with { Legal = legal };

        var d = new BotPolicy(NoNoise).Decide(ctx)!;

        Assert.True(d.IsFallback);
        Assert.Contains("ilegal", d.FallbackReason);
        Assert.Equal(new PlaceBet(0, state.TurnId, BetAction.Fold), d.Command);
    }

    [Theory]
    [InlineData(BetAction.Check, null, true)]
    [InlineData(BetAction.Fold, null, false)]  // D-006
    [InlineData(BetAction.Call, null, false)]
    [InlineData(BetAction.Bet, 9L, false)]     // abaixo do ante
    [InlineData(BetAction.Bet, 10L, true)]
    [InlineData(BetAction.Bet, 990L, true)]
    [InlineData(BetAction.Bet, 991L, false)]   // acima do stack
    [InlineData(BetAction.Raise, 20L, false)]  // ninguém apostou
    [InlineData(BetAction.AllIn, null, true)]
    [InlineData(BetAction.AllIn, 990L, false)] // amount só em bet/raise
    public void IsLegal_matches_the_engine(BetAction action, long? amount, bool legal)
    {
        var (state, ctx) = Betting1(9, Bot01Hands, Bot01Reveals);
        var cmd = new PlaceBet(0, state.TurnId, action, amount);

        Assert.Equal(legal, BotPolicy.IsLegal(cmd, BettingRules.Legal(state, 0)!, out _));
        Assert.Equal(legal, HandEngine.Apply(state, cmd, ctx).Ok);
    }
}
