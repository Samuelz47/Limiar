using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Betting;

internal static class BetKit
{
    /// <summary>Relógio do servidor usado nos comandos de aposta.</summary>
    public const long T = Now + 3_000;

    public static EngineContext Ctx() => Rigged(1, Sequential()) with { NowMs = T };

    /// <summary>
    /// Mão com os assentos 0..n-1 (botão 5 → ordem 0,1,2,…), stacks dados <b>antes</b> do ante,
    /// todos mostram o slot 0. Devolve o resultado da revelação (Apostas 1 aberta ou pulada).
    /// </summary>
    public static EngineResult Round1(long ante, params long[] stacks)
    {
        var ctx = Rigged(1, Sequential()) with { NowMs = Now + 1_000 };
        var r = HandEngine.Start(Setup(5, ante, stacks.Select((s, i) => (i, s)).ToArray()), ctx).Ok();
        foreach (var seat in r.State.ActionOrder)
            r = r.Then(new ChooseReveal(seat, 0), ctx).Ok();
        return r;
    }

    /// <summary>Comando do jogador da vez, com o <c>turnId</c> atual.</summary>
    public static PlaceBet Cmd(HandState s, BetAction action, long? amount = null) =>
        new(s.ToActSeat!.Value, s.TurnId, action, amount);

    public static EngineResult Act(this EngineResult r, BetAction action, long? amount = null) =>
        HandEngine.Apply(r.State, Cmd(r.State, action, amount), Ctx());

    public static EngineResult Fails(this EngineResult r, EngineError expected, BetAction action, long? amount = null) =>
        r.Rejects(Cmd(r.State, action, amount), expected);

    public static EngineResult Rejects(this EngineResult r, EngineCommand cmd, EngineError expected)
    {
        var before = Dump(r.State);
        var bad = HandEngine.Apply(r.State, cmd, Ctx());
        Assert.Equal(expected, bad.Error);
        Assert.Same(r.State, bad.State);
        Assert.Empty(bad.Events);
        Assert.Equal(before, Dump(r.State));
        return r;
    }

    /// <summary>Todos param nas compras (M1-T5); devolve o resultado do último Stay, que abre (ou pula) Apostas 2.</summary>
    public static EngineResult Round2(EngineResult r)
    {
        Assert.Equal(HandPhase.HitOrStay, r.State.Phase);
        while (r.State.Phase == HandPhase.HitOrStay)
            r = HandEngine.Apply(r.State, new HitOrStay(r.State.ToActSeat!.Value, r.State.TurnId, HitDecision.Stay), Ctx()).Ok();
        return r;
    }

    /// <summary>Abre Apostas 2 direto sobre um estado montado à mão (casos que o fluxo normal não alcança).</summary>
    public static EngineResult BeginRound2(HandState state)
    {
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var s = BettingRound.Begin(state, 2, Ctx(), events);
        return new EngineResult(s, events.ToImmutable(), null);
    }

    public static LegalActions Legal(this EngineResult r) => BettingRules.Legal(r.State, r.State.ToActSeat!.Value)!;

    public static long Stack(this EngineResult r, int seat) => r.State.Players[seat].Stack;
}
