using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;

namespace Limiar.Engine.Tests.Security;

/// <summary>
/// Revisão de segurança do engine (M1-T15, 04 A2/A3). Varreduras estáticas que travam o que a revisão
/// aprovou: qualquer evento novo que carregue carta, slot, total/estouro/rank ou marca de bot, e qualquer
/// nova fonte de aleatoriedade ou de tempo no engine, quebra o teste e volta para o Security.
/// Achados citados: <c>docs/security/m1-t15-engine-review.md</c>.
/// </summary>
public class EngineSecurityTests
{
    private static readonly Assembly Engine = typeof(AssemblyMarker).Assembly;

    private static readonly Type[] Events =
        [.. Engine.GetTypes().Where(t => t.IsSubclassOf(typeof(DomainEvent)) && !t.IsAbstract).OrderBy(t => t.Name)];

    // ------------------------------------------------------------------ 04 A3: RNG

    [Fact] // Só o CSPRNG de produção implementa IRandomSource no engine (SeededRandomSource só em Engine.Testing)
    public void Only_CryptoRandomSource_implements_IRandomSource_in_the_engine()
    {
        Assert.Equal([typeof(CryptoRandomSource)], Implementations<IRandomSource>());
        Assert.Equal([typeof(ShuffledDeckProvider)], Implementations<IDeckProvider>());
    }

    [Fact] // Regra de ouro 2 e 7: sem Random global, sem relógio ambiente, sem Guid aleatório no engine
    public void Engine_never_touches_ambient_randomness_or_time()
    {
        var refs = MetadataReferences(Engine);

        // Controle positivo: a varredura enxerga referências a membros.
        Assert.Contains("System.Security.Cryptography.RandomNumberGenerator::GetInt32", refs);

        Assert.DoesNotContain(refs, r => ForbiddenAmbient.Any(f => r == f || r.StartsWith(f + "::", StringComparison.Ordinal)));
    }

    internal static readonly string[] ForbiddenAmbient =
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

    // ------------------------------------------------------------------ 04 A2: dados ocultos em eventos

    [Fact] // Eventos com valor de carta são exatamente os auditados; os que carregam carta fechada são marcados
    public void Events_with_card_values_are_exactly_the_audited_set()
    {
        var withCards = Events.Where(t => Reaches(t, x => x == typeof(Card))).ToArray();
        var hidden = Events.Where(t => typeof(IContainsHiddenInfo).IsAssignableFrom(t)).ToArray();

        // Ocultos: só para o dono (CardsDealt) ou com o slot só para o dono (CardsRevealed).
        Assert.Equal([typeof(CardsDealt), typeof(CardsRevealed)], hidden);
        // Públicos por regra: compra é aberta (01 §5.3); showdown só existe com ≥ 2 não desistentes (01 §5.4).
        Assert.Equal(
            [typeof(CardsDealt), typeof(CardsRevealed), typeof(PlayerHit), typeof(ShowdownRevealed)],
            withCards);
    }

    [Fact] // 04 A2.3: total, estouro e rank só no ShowdownRevealed
    public void Total_busted_and_rank_exist_only_in_ShowdownRevealed() =>
        Assert.Equal([typeof(ShowdownRevealed)], EventsWithProperty(n => n is "Total" or "Busted" or "Rank" or "IsBust"));

    [Fact] // 04 A2.1: o slot escolhido não vai para os outros. Só eventos auditados carregam slot (SEC-M1-03)
    public void Slot_appears_only_in_CardsRevealed_and_ShowdownRevealed() =>
        Assert.Equal(
            [typeof(CardsRevealed), typeof(ShowdownRevealed)],
            EventsWithProperty(n => n.Contains("Slot", StringComparison.Ordinal)));

    [Fact] // 04 A2.1: "é bot" nunca sai do servidor. Único evento com a marca: PlayerSeated (SEC-M1-02, M2-T4 filtra)
    public void Bot_flag_appears_only_in_PlayerSeated() =>
        Assert.Equal([typeof(PlayerSeated)], EventsWithProperty(n => n.Contains("Bot", StringComparison.OrdinalIgnoreCase)));

    [Fact] // O baralho (ordem, próxima carta) nunca aparece em evento: só contagens
    public void No_event_exposes_the_deck() =>
        Assert.Empty(EventsWithProperty(n => n is "Deck" or "NextCard" or "Top"));

    // ------------------------------------------------------------------ auxiliares

    private static Type[] Implementations<T>() =>
        [.. Engine.GetTypes().Where(t => typeof(T).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract).OrderBy(t => t.Name)];

    private static Type[] EventsWithProperty(Func<string, bool> name) =>
        [.. Events.Where(t => Reaches(t, _ => false, name))];

    /// <summary>
    /// O grafo de tipos do evento (propriedades públicas, argumentos genéricos e elementos de array, só
    /// dentro de tipos do Limiar) alcança um tipo que satisfaz <paramref name="type"/> ou uma propriedade
    /// cujo nome satisfaz <paramref name="propertyName"/>?
    /// </summary>
    private static bool Reaches(Type root, Func<Type, bool> type, Func<string, bool>? propertyName = null)
    {
        var seen = new HashSet<Type>();
        return Walk(root);

        bool Walk(Type t)
        {
            if (type(t)) return true;
            if (!seen.Add(t)) return false;
            if (t.IsArray) return Walk(t.GetElementType()!);
            if (t.IsGenericType && t.GetGenericArguments().Any(Walk)) return true;
            if (t.Namespace?.StartsWith("Limiar", StringComparison.Ordinal) != true) return false;
            return t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Any(p => (propertyName?.Invoke(p.Name) ?? false) || Walk(p.PropertyType));
        }
    }

    /// <summary>Tipos e membros externos referenciados pelo IL do assembly (<c>Tipo</c> e <c>Tipo::Membro</c>).</summary>
    internal static HashSet<string> MetadataReferences(Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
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
        return refs;
    }
}
