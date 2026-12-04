using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Table;

/// <summary>Atalhos para dirigir a <see cref="TableEngine"/> nos testes (sala rookie: ante 10, buy-in 200..1000).</summary>
internal static class TableKit
{
    public const long Now = 1_796_320_800_000;
    public static readonly TableConfig Rookie = new(10, 200, 1000);

    public static EngineContext Ctx(long now = Now, ulong seed = 7) => EngineContext.Create(new SeededRandomSource(seed), now);

    public static EngineContext Rigged(params sbyte[] deck) =>
        new(new SeededRandomSource(7), new RiggedDeckProvider(deck), Now);

    /// <summary>
    /// Mesa com os assentos 0..n-1 sentados (ids "p0".."pN") e o botão posicionado para que a 1ª mão tenha
    /// o botão no último assento: ordem de ação 0, 1, 2, …
    /// </summary>
    public static TableResult Seated(params long[] stacks)
    {
        var state = TableState.Create(Rookie);
        for (var i = 0; i < stacks.Length; i++)
            state = TableEngine.Apply(state, new SitDown(i, $"p{i}", stacks[i]), Ctx()).Ok().State;
        state = state with { ButtonSeat = stacks.Length - 2 };
        return new TableResult(state, [], null);
    }

    public static TableResult Seated(int players) => Seated(Enumerable.Repeat(1000L, players).ToArray());

    public static TableResult Ok(this TableResult r)
    {
        Assert.True(r.Ok, $"Esperava sucesso, veio {r.Error} / {r.HandError}");
        return r;
    }

    public static TableResult Then(this TableResult r, TableCommand cmd, EngineContext? ctx = null) =>
        TableEngine.Apply(r.State, cmd, ctx ?? Ctx());

    public static TableResult Rejects(this TableResult r, TableCommand cmd, TableError error, EngineError? hand = null, EngineContext? ctx = null)
    {
        var before = Dump(r.State);
        var bad = TableEngine.Apply(r.State, cmd, ctx ?? Ctx());
        Assert.Equal(error, bad.Error);
        Assert.Equal(hand, bad.HandError);
        Assert.Same(r.State, bad.State);
        Assert.Empty(bad.Events);
        Assert.Equal(before, Dump(r.State));
        return r;
    }

    public static TableResult Start(this TableResult r, EngineContext? ctx = null) =>
        r.Then(new StartHand(Guid.NewGuid()), ctx).Ok();

    public static HandState Hand(this TableResult r) => r.State.Hand!;

    public static int ToAct(this TableResult r) => r.Hand().ToActSeat!.Value;

    public static SeatState Seat(this TableResult r, int seat) => r.State.Seats[seat]!;

    public static TableResult Play(this TableResult r, EngineCommand cmd, EngineContext? ctx = null) =>
        r.Then(new PlayHand(cmd), ctx).Ok();

    /// <summary>Todos os assentos da mão mostram o slot 0, menos os de <paramref name="except"/>.</summary>
    public static TableResult RevealAll(this TableResult r, params int[] except)
    {
        foreach (var seat in r.Hand().ActionOrder.Where(s => !except.Contains(s)))
            r = r.Play(new ChooseReveal(seat, 0));
        return r;
    }

    public static TableResult Bet(this TableResult r, BetAction action, long? amount = null) =>
        r.Play(new PlaceBet(r.ToAct(), r.Hand().TurnId, action, amount));

    public static TableResult Decide(this TableResult r, HitDecision decision) =>
        r.Play(new HitOrStay(r.ToAct(), r.Hand().TurnId, decision));

    public static TableResult Timeout(this TableResult r, EngineContext? ctx = null) =>
        r.Play(new TurnTimeout(r.Hand().TurnId), ctx);

    /// <summary>Termina a mão com ações voluntárias passivas: Check (ou Call) nas apostas e Stay nas compras.</summary>
    public static TableResult PlayOut(this TableResult r)
    {
        while (r.State.Phase == TablePhase.InHand)
        {
            var h = r.Hand();
            r = h.Phase switch
            {
                HandPhase.ChoosingReveal => r.RevealAll(h.Players.Values.Where(p => p.ChosenSlot is not null || p.Folded).Select(p => p.Seat).ToArray()),
                HandPhase.Betting => r.Bet(BettingRules.Legal(h, h.ToActSeat!.Value)!.CanCheck ? BetAction.Check : BetAction.Call),
                _ => r.Decide(HitDecision.Stay),
            };
        }
        return r;
    }

    public static T Single<T>(this TableResult r) where T : DomainEvent => Assert.Single(r.Events.OfType<T>());

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public static string Dump(TableState s) => JsonSerializer.Serialize(s, Json);

    public static string Dump(ImmutableArray<DomainEvent> events) =>
        string.Join("\n", events.Select(e => e.GetType().Name + JsonSerializer.Serialize(e, e.GetType(), Json)));
}
