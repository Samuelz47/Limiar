using FsCheck;
using FsCheck.Fluent;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Properties;

/// <summary>Um passo do roteiro: números crus que o interpretador converte num comando (legal ou ilegal) para o estado atual.</summary>
public readonly record struct Step(int Mode, int Pick, int Frac, int Noise);

/// <summary>
/// Roteiro de uma mão para os testes de propriedade (M1-T13): seed do baralho, participantes,
/// stacks, ante e uma sequência de <see cref="Step"/>. Só números, para o FsCheck encolher bem.
/// </summary>
public sealed record HandPlan(ulong Seed, int Button, long Ante, (int Seat, long Stack)[] Seats, int HitPercent, Step[] Steps)
{
    public override string ToString() =>
        $"seed={Seed} button={Button} ante={Ante} seats=[{string.Join(", ", Seats.Select(s => $"{s.Seat}:{s.Stack}"))}] hit={HitPercent}% " +
        $"steps=[{string.Join(" ", Steps.Select(s => $"{s.Mode}/{s.Pick}/{s.Frac}/{s.Noise}"))}]";
}

/// <summary>O que o interpretador garante sobre um comando que ele mesmo montou.</summary>
public enum Expect
{
    /// <summary>Pode ser aceito ou recusado (ação crua, valores aleatórios).</summary>
    Any,
    /// <summary>Montado a partir de <see cref="LegalActions"/> ou de uma escolha/timeout válidos: tem que ser aceito.</summary>
    Accepted,
    /// <summary>Fase errada, assento errado, turno velho, slot ou assento inexistente: tem que ser recusado.</summary>
    Rejected,
}

/// <summary>Um comando aplicado: estado antes, comando, resultado e relógio usado.</summary>
public sealed record Executed(
    HandState Before, string BeforeDump, EngineCommand Command, EngineResult Result, Expect Expect, long NowMs);

/// <summary>Execução completa de um roteiro: Start + passos + (se preciso) timeouts até o fim da mão.</summary>
public sealed record Trace(
    long TotalChips, EngineResult Start, IReadOnlyList<Executed> Steps, bool Finished)
{
    public HandState Final => Steps.Count == 0 ? Start.State : Steps[^1].Result.State;
}

public static class HandPlans
{
    public const int Cases = 10_000;

    // ---- geradores -------------------------------------------------------------------------------

    private static readonly int[][] SeatSets =
        Enumerable.Range(0, 1 << HandRules.SeatCount)
            .Where(mask => int.PopCount(mask) is >= HandRules.MinPlayers and <= HandRules.MaxPlayers)
            .Select(mask => Enumerable.Range(0, HandRules.SeatCount).Where(i => (mask & (1 << i)) != 0).ToArray())
            .ToArray();

    private static Gen<Step> StepGen =>
        from mode in Gen.Frequency(
            (6, Gen.Choose(0, 4)),   // ação legal (a partir de LegalActions)
            (2, Gen.Constant(5)),    // ação crua, possivelmente ilegal
            (1, Gen.Constant(6)),    // timeout válido
            (4, Gen.Choose(7, 9)))   // ilegal garantido
        from pick in Gen.Choose(0, 1000)
        from frac in Gen.Choose(0, 1000)
        from noise in Gen.Choose(0, 1000)
        select new Step(mode, pick, frac, noise);

    private static Gen<long> StackGen(long ante) =>
        Gen.Frequency(
            (2, Gen.Choose(1, (int)(3 * ante)).Select(x => (long)x)),    // stack curto: ante all-in, all-ins incompletos
            (5, Gen.Choose(1, 600).Select(x => (long)x)),
            (2, Gen.Choose(1, 3_000).Select(x => (long)x)));

    public static Gen<HandPlan> PlanGen =>
        from seed in Gen.Choose(0, int.MaxValue)
        from set in Gen.Elements(SeatSets)
        from button in Gen.Choose(0, HandRules.SeatCount - 1)
        from ante in Gen.Elements(5L, 10L, 15L, 20L)
        from stacks in StackGen(ante).ArrayOf(set.Length)
        from hit in Gen.Elements(30, 55, 90, 100)   // 100%: ninguém para, o baralho acaba
        from length in Gen.Choose(0, 160)
        from steps in StepGen.ArrayOf(length)
        select new HandPlan((ulong)seed, button, ante, [.. set.Zip(stacks)], hit, steps);

    public static Arbitrary<HandPlan> Arb => PlanGen.ToArbitrary();

    // ---- execução --------------------------------------------------------------------------------

    /// <summary>Teto de comandos de "acabamento" (timeouts): 6 × 35 compras + rodadas de aposta finitas (INV-11).</summary>
    private const int FinishBudget = 1_000;

    public static Trace Run(HandPlan plan)
    {
        var setup = Setup(plan.Button, plan.Ante, plan.Seats);
        var ctx = EngineContext.Create(new SeededRandomSource(plan.Seed), Now + 1_000);
        var start = HandEngine.Start(setup, ctx);
        var total = plan.Seats.Sum(s => s.Stack);

        var steps = new List<Executed>(plan.Steps.Length + 32);
        var state = start.State;
        var clock = Now + 1_000;

        foreach (var step in plan.Steps)
        {
            var (command, expect) = Interpret(state, step, plan.HitPercent);
            state = Execute(state, command, expect, ref clock, ctx, steps);
        }

        var budget = FinishBudget;
        while (state.Phase is HandPhase.ChoosingReveal or HandPhase.Betting or HandPhase.HitOrStay && budget-- > 0)
            state = Execute(state, new TurnTimeout(state.TurnId), Expect.Accepted, ref clock, ctx, steps);

        return new Trace(total, start, steps, Finished: state.Phase is not (HandPhase.ChoosingReveal or HandPhase.Betting or HandPhase.HitOrStay));
    }

    private static HandState Execute(
        HandState state, EngineCommand command, Expect expect, ref long clock, EngineContext ctx, List<Executed> steps)
    {
        clock += 1_000;
        var beforeDump = Dump(state);
        var result = HandEngine.Apply(state, command, ctx with { NowMs = clock });
        steps.Add(new Executed(state, beforeDump, command, result, expect, clock));
        return result.State;
    }

    // ---- interpretador ---------------------------------------------------------------------------

    private static readonly int[] BadSlots = [-1, 3, 4, 100, int.MinValue, int.MaxValue];

    /// <summary>Converte um <see cref="Step"/> num comando para o estado atual, dizendo o que o motor deve fazer com ele.</summary>
    public static (EngineCommand Command, Expect Expect) Interpret(HandState s, Step st, int hitPercent)
    {
        var order = s.ActionOrder;
        var anySeat = order[st.Pick % order.Length];

        return s.Phase switch
        {
            HandPhase.ChoosingReveal => InterpretReveal(s, st, anySeat),
            HandPhase.Betting => InterpretBetting(s, st, anySeat),
            HandPhase.HitOrStay => InterpretHits(s, st, anySeat, hitPercent),
            _ => (AnyCommand(s, st, anySeat), Expect.Rejected), // mão encerrada: nada é aceito
        };
    }

    private static (EngineCommand, Expect) InterpretReveal(HandState s, Step st, int anySeat) => st.Mode switch
    {
        <= 5 => (new ChooseReveal(anySeat, st.Frac % HandRules.InitialCards), Expect.Accepted),
        6 => (new TurnTimeout(s.TurnId), Expect.Accepted),
        7 => (new ChooseReveal(anySeat, BadSlots[st.Frac % BadSlots.Length]), Expect.Rejected),
        8 => (new ChooseReveal(NonParticipant(s, st.Pick), st.Frac % HandRules.InitialCards), Expect.Rejected),
        _ => (st.Frac % 3) switch
        {
            0 => (new TurnTimeout(StaleTurnId(s, st)), Expect.Rejected),
            1 => (new PlaceBet(anySeat, s.TurnId, BetAction.Check), Expect.Rejected),
            _ => (new HitOrStay(anySeat, s.TurnId, HitDecision.Hit), Expect.Rejected),
        },
    };

    private static (EngineCommand, Expect) InterpretBetting(HandState s, Step st, int anySeat)
    {
        var toAct = s.ToActSeat!.Value;
        var p = s.Players[toAct];
        switch (st.Mode)
        {
            case <= 4:
                return (LegalBet(s, st), Expect.Accepted);
            case 5:
            {
                var action = (BetAction)(st.Pick % 6);
                long? amount = st.Noise % 3 == 0 ? null : st.Frac % (p.Stack + p.RoundContrib + 30) - 5;
                return (new PlaceBet(toAct, s.TurnId, action, amount), Expect.Any);
            }
            case 6:
                return (new TurnTimeout(s.TurnId), Expect.Accepted);
            case 7:
            {
                var others = s.ActionOrder.Where(x => x != toAct).ToArray();
                var other = st.Frac % 2 == 0 ? others[st.Pick % others.Length] : NonParticipant(s, st.Pick);
                return (new PlaceBet(other, s.TurnId, BetAction.Fold), Expect.Rejected);
            }
            case 8:
                return (LegalBet(s, st) with { TurnId = StaleTurnId(s, st) }, Expect.Rejected);
            default:
                return (st.Frac % 3) switch
                {
                    0 => (new ChooseReveal(anySeat, 0), Expect.Rejected),
                    1 => (new HitOrStay(toAct, s.TurnId, HitDecision.Stay), Expect.Rejected),
                    _ => (new TurnTimeout(StaleTurnId(s, st)), Expect.Rejected),
                };
        }
    }

    /// <summary>Comando montado só com o que <see cref="BettingRules.Legal"/> permite: o motor tem que aceitar sempre.</summary>
    private static PlaceBet LegalBet(HandState s, Step st)
    {
        var seat = s.ToActSeat!.Value;
        var legal = BettingRules.Legal(s, seat)!;
        var options = new List<PlaceBet>(6);
        if (legal.CanCheck) options.Add(new PlaceBet(seat, s.TurnId, BetAction.Check));
        if (legal.CallAmount > 0) options.Add(new PlaceBet(seat, s.TurnId, BetAction.Call));
        if (legal.CanFold) options.Add(new PlaceBet(seat, s.TurnId, BetAction.Fold));
        if (legal.AllInAmount is not null) options.Add(new PlaceBet(seat, s.TurnId, BetAction.AllIn));
        if (legal is { MinBet: { } minBet, MaxRaiseTo: { } maxBet })
            options.Add(new PlaceBet(seat, s.TurnId, BetAction.Bet, Between(minBet, maxBet, st.Noise)));
        if (legal is { MinRaiseTo: { } minRaise, MaxRaiseTo: { } maxRaise })
            options.Add(new PlaceBet(seat, s.TurnId, BetAction.Raise, Between(minRaise, maxRaise, st.Noise)));
        return options[st.Pick % options.Count];
    }

    /// <summary>Valor em [min, max], com os extremos aparecendo com frequência (min e all-in disfarçado de aposta).</summary>
    private static long Between(long min, long max, int noise) => (noise % 4) switch
    {
        0 => min,
        1 => max,
        _ => min + (max - min) * (noise % 1000) / 1000,
    };

    private static (EngineCommand, Expect) InterpretHits(HandState s, Step st, int anySeat, int hitPercent)
    {
        var toAct = s.ToActSeat!.Value;
        switch (st.Mode)
        {
            case <= 4:
                return (new HitOrStay(toAct, s.TurnId, st.Frac % 100 < hitPercent ? HitDecision.Hit : HitDecision.Stay), Expect.Accepted);
            case 5:
            {
                var turn = st.Noise % 4 == 0 ? StaleTurnId(s, st) : s.TurnId;
                return (new HitOrStay(anySeat, turn, st.Frac % 2 == 0 ? HitDecision.Hit : HitDecision.Stay), Expect.Any);
            }
            case 6:
                return (new TurnTimeout(s.TurnId), Expect.Accepted);
            case 7:
            {
                var others = s.ActionOrder.Where(x => x != toAct).ToArray();
                var other = st.Frac % 2 == 0 ? others[st.Pick % others.Length] : NonParticipant(s, st.Pick);
                return (new HitOrStay(other, s.TurnId, HitDecision.Hit), Expect.Rejected);
            }
            case 8:
                return (new HitOrStay(toAct, StaleTurnId(s, st), HitDecision.Hit), Expect.Rejected);
            default:
            {
                // Quem já parou ou desistiu nunca age de novo (HIT-04); sem ninguém assim, comando de outra fase.
                var done = s.ActionOrder.Where(x => s.Players[x].Stayed || s.Players[x].Folded).ToArray();
                return st.Frac % 3 == 0 && done.Length > 0
                    ? (new HitOrStay(done[st.Pick % done.Length], s.TurnId, HitDecision.Hit), Expect.Rejected)
                    : st.Frac % 2 == 0
                        ? (new PlaceBet(toAct, s.TurnId, BetAction.Check), Expect.Rejected)
                        : (new ChooseReveal(anySeat, 0), Expect.Rejected);
            }
        }
    }

    /// <summary>Qualquer comando, para estados encerrados.</summary>
    private static EngineCommand AnyCommand(HandState s, Step st, int anySeat) => (st.Mode % 4) switch
    {
        0 => new ChooseReveal(anySeat, st.Frac % HandRules.InitialCards),
        1 => new PlaceBet(anySeat, s.TurnId, (BetAction)(st.Frac % 6), st.Noise),
        2 => new HitOrStay(anySeat, s.TurnId, st.Frac % 2 == 0 ? HitDecision.Hit : HitDecision.Stay),
        _ => new TurnTimeout(s.TurnId),
    };

    /// <summary>TurnId diferente do atual (anterior ou futuro).</summary>
    private static long StaleTurnId(HandState s, Step st) =>
        st.Noise % 2 == 0 ? s.TurnId - 1 - st.Frac % 3 : s.TurnId + 1 + st.Frac % 5;

    /// <summary>Assento que não está na mão: livre (0..5 fora da mão) ou fora do intervalo.</summary>
    private static int NonParticipant(HandState s, int pick)
    {
        var free = Enumerable.Range(0, HandRules.SeatCount).Where(i => !s.Players.ContainsKey(i)).Concat([-1, 6, 99]).ToArray();
        return free[pick % free.Length];
    }
}
