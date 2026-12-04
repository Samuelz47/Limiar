using Limiar.Engine.Rng;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Rng;

public class RngTests
{
    [Fact] // LIM-01
    public void LIM_01_limit_is_uniform_5_to_12()
    {
        const int n = 80_000;
        var rng = new SeededRandomSource(7);
        var counts = new int[13];
        for (var i = 0; i < n; i++) counts[LimitRoller.Roll(rng)]++;
        Assert.Equal(0, counts[..5].Sum());
        for (var l = 5; l <= 12; l++)
            Assert.InRange(counts[l] / (double)n, 0.120, 0.130);
    }

    [Fact]
    public void Seeded_source_is_deterministic_and_in_range()
    {
        var a = new SeededRandomSource(99);
        var b = new SeededRandomSource(99);
        for (var i = 0; i < 1000; i++)
        {
            var x = a.NextInt(35);
            Assert.Equal(x, b.NextInt(35));
            Assert.InRange(x, 0, 34);
        }
    }

    [Fact]
    public void Crypto_source_stays_in_range_and_rejects_invalid_bound()
    {
        var rng = new CryptoRandomSource();
        for (var i = 0; i < 1000; i++) Assert.InRange(rng.NextInt(8), 0, 7);
        Assert.Throws<ArgumentOutOfRangeException>(() => rng.NextInt(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SeededRandomSource(1).NextInt(0));
    }

    [Fact]
    public void Engine_assembly_does_not_contain_SeededRandomSource()
    {
        Assert.Null(typeof(IRandomSource).Assembly.GetType("Limiar.Engine.Testing.SeededRandomSource"));
        Assert.DoesNotContain(typeof(IRandomSource).Assembly.GetTypes(), t => t.Name == "SeededRandomSource");
    }
}
