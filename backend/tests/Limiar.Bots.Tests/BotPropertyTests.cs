using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Testing;
using static Limiar.Bots.Tests.BotKit;

namespace Limiar.Bots.Tests;

/// <summary>
/// Joga mãos inteiras pelo <see cref="HandEngine"/> real com bots em todos os assentos (perfis, stacks,
/// antes e tamanhos de mesa sorteados por seed). Cada decisão é aplicada pela mesma validação dos humanos.
/// </summary>
internal static class BotTable
{
    public sealed record Turn(HandState State, int Seat, BotProfile Profile, BotDecision Decision, EngineResult Result);

    public static IEnumerable<Turn> Play(ulong seed, BotPolicy policy)
    {
        var script = new SeededRandomSource(seed ^ 0xB07_5EED_0000_0000UL);
        var ctx = EngineContext.Create(new SeededRandomSource(seed));

        var count = 4 + script.NextInt(3);
        var seats = Enumerable.Range(0, HandRules.SeatCount).OrderBy(_ => script.NextInt(1 << 20)).Take(count).Order().ToArray();
        var ante = 5L * (1 + script.NextInt(4));
        // Stacks variados, incluindo menores que o ante, para exercitar all-in no ante, apostas curtas e all-in incompleto.
        var stacks = seats.Select(s => new SeatStack(s, script.NextInt(4) == 0 ? 1 + script.NextInt((int)ante * 3) : 1 + script.NextInt(2000)));
        var profiles = seats.ToDictionary(s => s, _ => Profiles[script.NextInt(Profiles.Length)]);
        var handId = new Guid((int)(seed >> 32), (short)seed, (short)(seed >> 16), 1, 2, 3, 4, 5, 6, 7, 8);

        var state = HandEngine.Start(
            new HandSetup(handId, (long)seed, ante, seats[script.NextInt(seats.Length)], [.. stacks], 0), ctx).State;

        for (var guard = 0; guard < 1_000; guard++)
        {
            int seat;
            if (state.Phase == HandPhase.ChoosingReveal)
                seat = state.ActionOrder.First(s => state.Players[s].ChosenSlot is null);
            else if (state.ToActSeat is { } toAct)
                seat = toAct;
            else
                yield break; // Showdown / Pagamento / fim

            var decision = policy.Decide(Context(state, seat, profiles[seat]))
                ?? throw new InvalidOperationException($"Bot do assento {seat} sem decisão em {state.Phase}.");
            var result = HandEngine.Apply(state, decision.Command, ctx);
            yield return new Turn(state, seat, profiles[seat], decision, result);
            if (!result.Ok)
                yield break;
            state = result.State;
        }
        throw new InvalidOperationException($"Mão da seed {seed} não terminou (INV-11).");
    }
}

public class BotPropertyTests
{
    [Fact] // BOT-03: 100.000 contextos → 0 ações ilegais, 0 BOT_FALLBACK
    public void BOT_03_hundred_thousand_contexts_without_illegal_actions()
    {
        var policy = new BotPolicy(Params);
        var decisions = 0;
        var byPhase = new Dictionary<HandPhase, int>();
        var actions = new HashSet<string>();

        for (var seed = 1UL; decisions < 100_000; seed++)
        {
            foreach (var t in BotTable.Play(seed, policy))
            {
                decisions++;
                Assert.False(t.Decision.IsFallback, $"BOT_FALLBACK seed={seed} turn={t.State.TurnId} seat={t.Seat}: {t.Decision.FallbackReason}");
                Assert.True(t.Result.Ok, $"Ação ilegal seed={seed} turn={t.State.TurnId} seat={t.Seat}: {t.Decision.Command} → {t.Result.Error}");
                byPhase[t.State.Phase] = byPhase.GetValueOrDefault(t.State.Phase) + 1;
                actions.Add(t.Decision.Command switch
                {
                    PlaceBet b => b.Action.ToString(),
                    HitOrStay h => h.Decision.ToString(),
                    _ => "Reveal",
                });
            }
        }

        // A amostra cobre todas as fases e todas as ações (senão o "0 ilegais" não diria nada).
        Assert.All(new[] { HandPhase.ChoosingReveal, HandPhase.Betting, HandPhase.HitOrStay }, p => Assert.True(byPhase.GetValueOrDefault(p) > 1_000, $"{p}: {byPhase.GetValueOrDefault(p)}"));
        Assert.Superset(
            new HashSet<string> { "Reveal", "Hit", "Stay", "Check", "Bet", "Call", "Raise", "AllIn", "Fold" },
            actions);
    }

    [Fact] // BOT-02: mesma entrada + mesma seed → mesma decisão; a política não guarda estado entre chamadas
    public void BOT_02_same_input_and_seed_give_the_same_decision()
    {
        var policy = new BotPolicy(Params);
        var checkedTurns = 0;
        for (var seed = 1UL; seed <= 300; seed++)
        {
            foreach (var t in BotTable.Play(seed, policy))
            {
                // Outra instância e chamadas intercaladas: nada pode vazar de uma decisão para a outra.
                var again = new BotPolicy(Params).Decide(Context(t.State, t.Seat, t.Profile));
                policy.Decide(Context(t.State, t.State.ActionOrder.First(s => s != t.Seat), t.Profile));
                var third = policy.Decide(Context(t.State, t.Seat, t.Profile));

                Assert.Equal(t.Decision, again);
                Assert.Equal(t.Decision, third);
                checkedTurns++;
            }
        }
        Assert.True(checkedTurns > 5_000);
    }

    [Fact]
    public void BOT_02_whole_hands_replay_identically_from_the_seed()
    {
        var policy = new BotPolicy(Params);
        for (var seed = 1UL; seed <= 50; seed++)
        {
            var a = BotTable.Play(seed, policy).Select(t => t.Decision).ToList();
            var b = BotTable.Play(seed, new BotPolicy(Params)).Select(t => t.Decision).ToList();
            Assert.Equal(a, b);
        }
    }

    [Fact]
    public void BotSeed_is_stable_and_depends_on_hand_seat_turn_and_secret()
    {
        var hand = Guid.Parse("6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f");
        var baseSeed = BotSeed.Compute(hand, 2, 57, BotKit.TestSecret);

        // Valor fixo: a semente não pode mudar entre versões/plataformas sem quebrar a reprodução de bugs.
        Assert.Equal(baseSeed, BotSeed.Compute(hand, 2, 57, BotKit.TestSecret));
        Assert.Equal(0xA1663F3293981429UL, baseSeed);
        Assert.NotEqual(baseSeed, BotSeed.Compute(hand, 3, 57, BotKit.TestSecret));
        Assert.NotEqual(baseSeed, BotSeed.Compute(hand, 2, 58, BotKit.TestSecret));
        Assert.NotEqual(baseSeed, BotSeed.Compute(Guid.Empty, 2, 57, BotKit.TestSecret));
        Assert.NotEqual(baseSeed, BotSeed.Compute(hand, 2, 57, "segredo-do-servidor-com-32-bytes"u8));
    }

    [Theory] // SEC-P09-01: sem segredo, ou com segredo curto, a semente não é calculada
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    public void BotSeed_refuses_a_secret_shorter_than_32_bytes(int length)
    {
        var error = Assert.Throws<ArgumentException>(() => BotSeed.Compute(Guid.Empty, 0, 0, new byte[length]));
        Assert.Equal("secret", error.ParamName);
    }

    [Fact]
    public void BotSeed_accepts_32_bytes_and_requires_the_secret_argument()
    {
        _ = BotSeed.Compute(Guid.Empty, 0, 0, new byte[32]);
        var secret = typeof(BotSeed).GetMethod(nameof(BotSeed.Compute))!.GetParameters()[3];
        Assert.False(secret.HasDefaultValue);
    }

    [Fact] // SEC-P09-03: o código que vai para o log em Warning só diz a fase
    public void FallbackCode_names_only_the_phase()
    {
        Assert.Equal("betting", new BotDecision(new PlaceBet(0, 1, BetAction.Fold), true, "betting: Raise 120 ilegal").FallbackCode);
        Assert.Equal("reveal", new BotDecision(new ChooseReveal(0, 0), true, "reveal: x").FallbackCode);
        Assert.Equal("hit", new BotDecision(new HitOrStay(0, 1, HitDecision.Stay), true, "hitOrStay: x").FallbackCode);
    }

    [Fact] // 01 §9.1: Conservador 40%, Agressivo 30%, Blefador 30%
    public void Profile_picker_follows_the_configured_weights()
    {
        var rng = new SeededRandomSource(7);
        const int n = 100_000;
        var counts = Enumerable.Range(0, n).Select(_ => BotProfilePicker.Pick(rng, Params.ProfileWeights))
            .GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count() / (double)n);

        Assert.InRange(counts[BotProfile.Conservative], 0.39, 0.41);
        Assert.InRange(counts[BotProfile.Aggressive], 0.29, 0.31);
        Assert.InRange(counts[BotProfile.Bluffer], 0.29, 0.31);
        Assert.Equal(BotProfile.Bluffer, BotProfilePicker.Pick(rng, new ProfileWeights(0, 0, 1)));
    }

    [Fact] // Fora da vez, no showdown ou fora da mão: nada a decidir
    public void No_decision_when_there_is_nothing_to_decide()
    {
        var policy = new BotPolicy(Params);
        var last = BotTable.Play(3, policy).Last();
        Assert.True(last.Result.Ok);
        var end = last.Result.State;
        Assert.True(end.Phase is HandPhase.Showdown or HandPhase.Payout or HandPhase.Complete);

        foreach (var seat in end.ActionOrder)
            Assert.Null(policy.Decide(Context(end, seat, BotProfile.Aggressive)));

        var outside = Enumerable.Range(0, HandRules.SeatCount).FirstOrDefault(s => !end.Players.ContainsKey(s), -1);
        if (outside >= 0)
            Assert.Null(policy.Decide(new BotContext(SeatViewProjector.Project(end, outside), null, BotProfile.Aggressive, new SeededRandomSource(1))));

        Assert.Throws<ArgumentException>(() =>
            policy.Decide(new BotContext(SeatViewProjector.Project(end, null), null, BotProfile.Aggressive, new SeededRandomSource(1))));
    }
}
