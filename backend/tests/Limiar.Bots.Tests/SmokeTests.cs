namespace Limiar.Bots.Tests;

public class SmokeTests
{
    [Fact]
    public void Assembly_loads() => Assert.NotNull(typeof(Limiar.Bots.AssemblyMarker).Assembly);
}

public class ArchitectureTests
{
    [Fact]
    public void Bots_depends_only_on_Engine_among_Limiar_assemblies()
    {
        var refs = typeof(Limiar.Bots.AssemblyMarker).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name!).Where(n => n.StartsWith("Limiar", StringComparison.Ordinal));
        Assert.All(refs, n => Assert.Equal("Limiar.Engine", n));
    }
}
