using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Limiar.Bots.Tests.Security;

/// <summary>
/// Revisão de segurança (M1-T15, 04 A3): a aleatoriedade dos bots vem só do <c>IRandomSource</c> do
/// <see cref="BotContext"/> e da semente com chave (<see cref="BotSeed"/>). Nada de <c>System.Random</c>,
/// relógio ambiente ou <c>Guid</c> aleatório, que tornariam a decisão não reprodutível (BOT-02) ou previsível.
/// </summary>
public class BotsSecurityTests
{
    private static readonly string[] ForbiddenAmbient =
    [
        "System.Random",
        "System.DateTime::get_Now",
        "System.DateTime::get_UtcNow",
        "System.DateTime::get_Today",
        "System.DateTimeOffset::get_Now",
        "System.DateTimeOffset::get_UtcNow",
        "System.Environment::get_TickCount",
        "System.Environment::get_TickCount64",
        "System.Diagnostics.Stopwatch",
        "System.TimeProvider",
        "System.Guid::NewGuid",
        "System.Threading.Timer",
        "System.Console",
    ];

    [Fact]
    public void Bots_never_touch_ambient_randomness_or_time()
    {
        using var stream = File.OpenRead(typeof(BotPolicy).Assembly.Location);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();

        string Name(TypeReferenceHandle h)
        {
            var t = md.GetTypeReference(h);
            var ns = md.GetString(t.Namespace);
            var name = md.GetString(t.Name);
            if (t.ResolutionScope.Kind == HandleKind.TypeReference)
                return $"{Name((TypeReferenceHandle)t.ResolutionScope)}+{name}";
            return ns.Length == 0 ? name : $"{ns}.{name}";
        }

        var refs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in md.TypeReferences)
            refs.Add(Name(h));
        foreach (var h in md.MemberReferences)
        {
            var m = md.GetMemberReference(h);
            if (m.Parent.Kind == HandleKind.TypeReference)
                refs.Add($"{Name((TypeReferenceHandle)m.Parent)}::{md.GetString(m.Name)}");
        }

        // Controle positivo: a varredura enxerga a semente com chave.
        Assert.Contains("System.Security.Cryptography.HMACSHA256::HashData", refs);

        Assert.DoesNotContain(refs, r => ForbiddenAmbient.Any(f => r == f || r.StartsWith(f + "::", StringComparison.Ordinal)));
    }
}
