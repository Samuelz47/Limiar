namespace Limiar.Bots.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_loads() => Assert.NotNull(typeof(Limiar.Bots.AssemblyMarker).Assembly);
}
