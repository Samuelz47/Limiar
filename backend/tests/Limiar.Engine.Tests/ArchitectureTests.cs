using System.Xml.Linq;
using Limiar.Engine;

namespace Limiar.Engine.Tests;

public class ArchitectureTests
{
    private static string BackendRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Limiar.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Limiar.sln não encontrada.");
    }

    [Fact]
    public void Engine_csproj_has_zero_PackageReference()
    {
        var csproj = Path.Combine(BackendRoot(), "src", "Limiar.Engine", "Limiar.Engine.csproj");
        var doc = XDocument.Load(csproj);
        Assert.Empty(doc.Descendants("PackageReference"));
    }

    [Fact]
    public void Engine_references_only_the_BCL()
    {
        var refs = typeof(AssemblyMarker).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal) && n != "netstandard" && n != "mscorlib");
        Assert.Empty(refs);
    }

    [Fact]
    public void Engine_does_not_reference_Testing_Bots_or_Server()
    {
        var names = typeof(AssemblyMarker).Assembly.GetReferencedAssemblies().Select(a => a.Name);
        Assert.DoesNotContain("Limiar.Engine.Testing", names);
        Assert.DoesNotContain("Limiar.Bots", names);
        Assert.DoesNotContain("Limiar.Server", names);
    }
}
