using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Hand;

internal static class HandTestKit
{
    public const long Now = 1_796_320_800_000;
    public static readonly Guid HandId = Guid.Parse("6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f");

    /// <summary>Baralho armado com 35 cartas distintas por posição: 1..7 em ciclo, índice recuperável pela posição.</summary>
    public static sbyte[] Sequential(int count = 35) => Enumerable.Range(0, count).Select(i => (sbyte)(i % 7 + 1)).ToArray();

    public static HandSetup Setup(int button, long ante, params (int Seat, long Stack)[] seats) =>
        new(HandId, 418, ante, button, [.. seats.Select(s => new SeatStack(s.Seat, s.Stack))], Now);

    public static HandSetup Setup(int button, long ante, params int[] seats) =>
        Setup(button, ante, seats.Select(s => (s, 1000L)).ToArray());

    public static EngineContext Rigged(ulong seed, params sbyte[] deck) =>
        new(new SeededRandomSource(seed), new RiggedDeckProvider(deck));

    public static EngineResult Ok(this EngineResult r)
    {
        Assert.True(r.Ok, $"Esperava sucesso, veio {r.Error}");
        return r;
    }

    public static EngineResult Then(this EngineResult r, EngineCommand cmd, EngineContext ctx) =>
        HandEngine.Apply(r.State, cmd, ctx);

    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    /// <summary>Forma canônica para comparar estados/eventos (ImmutableArray não tem igualdade estrutural).</summary>
    public static string Dump(HandState s) => JsonSerializer.Serialize(s, Json);

    public static string Dump(ImmutableArray<DomainEvent> events) =>
        string.Join("\n", events.Select(e => e.GetType().Name + JsonSerializer.Serialize(e, e.GetType(), Json)));

    public static string Dump(EngineResult r) => $"{r.Error}\n{Dump(r.State)}\n{Dump(r.Events)}";

    public static T Single<T>(this EngineResult r) where T : DomainEvent => Assert.Single(r.Events.OfType<T>());
}
