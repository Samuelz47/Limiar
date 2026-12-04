using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Projection;
using Limiar.Engine.Rng;

namespace Limiar.Bots.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Bots_depends_only_on_Engine_among_Limiar_assemblies()
    {
        var refs = typeof(Limiar.Bots.AssemblyMarker).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name!).Where(n => n.StartsWith("Limiar", StringComparison.Ordinal));
        Assert.All(refs, n => Assert.Equal("Limiar.Engine", n));
    }

    /// <summary>Tipos do engine que dão acesso ao estado completo (cartas fechadas, baralho) ou o alteram.</summary>
    private static readonly string[] Forbidden =
    [
        "Limiar.Engine.Hand.HandState",
        "Limiar.Engine.Hand.PlayerHand",
        "Limiar.Engine.Hand.HandEngine",
        "Limiar.Engine.Hand.EngineContext",
        "Limiar.Engine.Hand.EngineResult",
        "Limiar.Engine.Betting.BettingState",
        "Limiar.Engine.Betting.BettingRules",
        "Limiar.Engine.Projection.SeatViewProjector",
        "Limiar.Engine.Cards.IDeckProvider",
        "Limiar.Engine.Cards.ShuffledDeckProvider",
    ];

    private static HashSet<string> ReferencedTypes()
    {
        using var stream = File.OpenRead(typeof(BotPolicy).Assembly.Location);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        return md.TypeReferences
            .Select(h => md.GetTypeReference(h))
            .Select(t => $"{md.GetString(t.Namespace)}.{md.GetString(t.Name)}")
            .ToHashSet();
    }

    [Fact] // BOT-04: o assembly dos bots não referencia HandState nem nada que leve a ela
    public void BOT_04_bots_never_reference_the_full_hand_state()
    {
        var refs = ReferencedTypes();

        // Controle positivo: a varredura enxerga os tipos do engine que o bot usa de fato.
        Assert.Contains("Limiar.Engine.Projection.SeatView", refs);
        Assert.Contains("Limiar.Engine.Betting.LegalActions", refs);

        Assert.Empty(refs.Intersect(Forbidden));
    }

    [Fact] // BOT-04: o contexto é só a projeção do assento + Legal + perfil + RNG (01 §9.1)
    public void BOT_04_context_carries_only_the_seat_projection()
    {
        var ctor = Assert.Single(typeof(BotContext).GetConstructors());
        Assert.Equal(
            [typeof(SeatView), typeof(LegalActions), typeof(BotProfile), typeof(IRandomSource)],
            ctor.GetParameters().Select(p => p.ParameterType));

        var decide = typeof(BotPolicy).GetMethod(nameof(BotPolicy.Decide))!;
        Assert.Equal([typeof(BotContext)], decide.GetParameters().Select(p => p.ParameterType));
    }

    [Fact] // Stateless: a política só guarda os parâmetros (somente leitura)
    public void Policy_has_no_mutable_state()
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        Assert.All(typeof(BotPolicy).GetFields(all), f => Assert.True(f.IsInitOnly || f.IsLiteral, $"{f.Name} é mutável"));
        Assert.All(typeof(BotPolicy).GetProperties(all), p => Assert.Null(p.SetMethod));
    }
}
