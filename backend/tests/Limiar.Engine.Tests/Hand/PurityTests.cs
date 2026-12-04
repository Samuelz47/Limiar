using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Hand;

/// <summary>DoD de M1-T3: <c>Apply</c> é puro — mesmo input dá o mesmo output (1.000 seeds) e o estado de entrada nunca muda.</summary>
public class PurityTests
{
    private static string Run(ulong seed)
    {
        // O roteiro (mesa e comandos) vem de uma fonte; o motor usa outra, ambas derivadas da seed.
        var script = new SeededRandomSource(seed ^ 0xA5A5_A5A5UL);
        var ctx = EngineContext.Create(new SeededRandomSource(seed));

        var count = 4 + script.NextInt(3);
        var seats = Enumerable.Range(0, 6).OrderBy(_ => script.NextInt(1000)).Take(count).Order().ToArray();
        var ante = 5L * (1 + script.NextInt(4));
        var setup = Setup(script.NextInt(6), ante, seats.Select(s => (s, (long)(1 + script.NextInt(400)))).ToArray());
        var totalBefore = setup.Participants.Sum(p => p.Stack);

        var r = HandEngine.Start(setup, ctx);
        var log = new List<string> { Dump(r) };
        Assert.Equal(totalBefore, r.State.TotalChips); // conservação

        for (var step = 0; step < 12 && r.State.Phase == HandPhase.ChoosingReveal; step++)
        {
            EngineCommand cmd = script.NextInt(10) switch
            {
                0 => new TurnTimeout(r.State.TurnId - script.NextInt(2)),
                1 => new ChooseReveal(script.NextInt(6), script.NextInt(5) - 1),
                _ => new ChooseReveal(seats[script.NextInt(seats.Length)], script.NextInt(3)),
            };
            var input = r.State;
            var inputDump = Dump(input);
            r = HandEngine.Apply(input, cmd, ctx);

            Assert.Equal(inputDump, Dump(input)); // entrada não foi alterada
            if (!r.Ok) { Assert.Same(input, r.State); Assert.Empty(r.Events); }
            Assert.Equal(totalBefore, r.State.TotalChips);
            log.Add($"{cmd}\n{Dump(r)}");
        }
        return string.Join("\n---\n", log);
    }

    [Fact]
    public void Apply_is_deterministic_for_1000_seeds()
    {
        var distinct = new HashSet<string>();
        for (ulong seed = 0; seed < 1000; seed++)
        {
            var a = Run(seed);
            Assert.Equal(a, Run(seed));
            distinct.Add(a);
        }
        Assert.Equal(1000, distinct.Count); // seeds diferentes realmente exercitam cenários diferentes
    }

    [Fact]
    public void Apply_with_same_input_twice_gives_identical_output()
    {
        for (ulong seed = 0; seed < 1000; seed++)
        {
            var start = HandEngine.Start(Setup(0, 10, 1, 2, 3, 4, 5), EngineContext.Create(new SeededRandomSource(seed))).Ok();
            var cmd = new TurnTimeout(start.State.TurnId);
            var x = HandEngine.Apply(start.State, cmd, EngineContext.Create(new SeededRandomSource(seed + 1)));
            var y = HandEngine.Apply(start.State, cmd, EngineContext.Create(new SeededRandomSource(seed + 1)));
            Assert.Equal(Dump(x), Dump(y));
        }
    }
}
