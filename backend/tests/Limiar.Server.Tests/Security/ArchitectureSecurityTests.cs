using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Integration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Testes de arquitetura de segurança do servidor (04 A2.2 item 3, A3; A6 item 2; M2-T12). As referências são lidas do
/// IL (assinaturas, locais e operandos de cada método, inclusive lambdas e máquinas de estado de <c>async</c>), não só
/// das assinaturas públicas: <c>state.Hand?.HandId</c> dentro de um método conta como referência a <c>HandState</c>.
/// </summary>
public sealed class ArchitectureSecurityTests
{
    private static readonly Assembly Server = typeof(TableHub).Assembly;

    [Fact]
    public void Hubs_never_reference_Engine_Cards()
    {
        var refs = ReferencesFrom("Limiar.Server.Hubs");
        Assert.NotEmpty(refs);
        Assert.Empty(refs.Where(r => r.Target.Namespace == "Limiar.Engine.Cards").Select(Describe));
    }

    /// <summary>SEC-T12-01 fechado (P-04): sem exceções. A tradução para o motor mora em <c>Limiar.Server.Tables</c>.</summary>
    [Fact]
    public void Hubs_never_reference_Engine_Hand()
    {
        var refs = ReferencesFrom("Limiar.Server.Hubs");
        Assert.NotEmpty(refs);
        var forbidden = refs.Where(r => r.Target.Namespace == "Limiar.Engine.Hand").Select(Describe).Distinct().ToList();
        Assert.True(forbidden.Count == 0, string.Join("\n", forbidden));
    }

    [Fact]
    public void Hubs_never_reference_the_projection_shapes_of_the_engine()
    {
        // SeatView/SeatCard/PlayerView (Engine.Projection) carregam cartas; só Projections/ e Tables/ podem tocar neles.
        Assert.Empty(ReferencesFrom("Limiar.Server.Hubs").Where(r => r.Target.Namespace == "Limiar.Engine.Projection").Select(Describe));
    }

    [Fact]
    public void Server_never_references_the_seeded_rng_or_the_testing_assembly()
    {
        // A3: SeededRandomSource (xoshiro256**) só em testes e simulador.
        Assert.DoesNotContain(Server.GetReferencedAssemblies(), a => a.Name is "Limiar.Engine.Testing" or "Limiar.Simulator");
        Assert.DoesNotContain(Server.GetTypes(), t => t.Name.Contains("Seeded", StringComparison.Ordinal));
        Assert.Empty(ReferencesFrom("Limiar.Server").Where(r => r.Target.Name.Contains("Seeded", StringComparison.Ordinal)).Select(Describe));
    }

    [Fact]
    public void Self_check_the_IL_scanner_sees_member_access_inside_async_methods()
    {
        // A violação que o item 3 proíbe, na forma que o TableGateway tinha antes da P-04: HandState não aparece em
        // nenhuma assinatura, só no corpo da máquina de estado do método async.
        var sample = typeof(AsyncHandAccessSample);
        Assert.Contains(ReferencesOf([sample, .. sample.GetNestedTypes(All)]),
            r => r.Target.FullName == "Limiar.Engine.Hand.HandState" && r.From.Contains("<ReadAsync>", StringComparison.Ordinal));

        // E no assembly real: ClientHandCommands é classe estática (não pode ser campo, local nem parâmetro), então só
        // o operando da chamada dentro do PlayAsync (async) a mostra.
        Assert.Contains(ReferencesFrom("Limiar.Server.Hubs"),
            r => r.Target.FullName == "Limiar.Server.Tables.ClientHandCommands"
                && r.From.Contains("TableGateway+<PlayAsync>", StringComparison.Ordinal));
        Assert.Contains(ReferencesFrom("Limiar.Server.Projections"), r => r.Target.Namespace == "Limiar.Engine.Cards");
    }

    /// <summary>Só existe para o autoteste do leitor de IL (nunca é chamada).</summary>
    private static class AsyncHandAccessSample
    {
        public static async Task<Guid?> ReadAsync(TableState state)
        {
            await Task.Yield();
            return state.Hand?.HandId;
        }
    }

    /// <summary>Program real (sem os substitutos dos testes): baralho, limite, botão e atraso dos bots no CSPRNG.</summary>
    [Fact]
    public void Production_wiring_uses_the_crypto_rng_and_a_32_byte_bot_secret()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Jwt:Key", AppHost.JwtKey);
            b.UseSetting("PlayerDirectory:Secret", AppHost.DirectorySecret);
        });
        var services = factory.Services.GetRequiredService<TableActorServices>();
        Assert.IsType<CryptoRandomSource>(services.GameRng);
        Assert.IsType<CryptoRandomSource>(services.BotDelayRng);
        Assert.True(services.BotSecret.Length >= 32);
        Assert.False(services.BotSecret.All(b => b == 0));
        var other = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Jwt:Key", AppHost.JwtKey);
            b.UseSetting("PlayerDirectory:Secret", AppHost.DirectorySecret);
        });
        using (other)
            Assert.False(CryptographicOperations.FixedTimeEquals(services.BotSecret, other.Services.GetRequiredService<TableActorServices>().BotSecret));
    }

    // ------------------------------------------------------------ leitor de IL

    private sealed record Reference(string From, Type Target);

    private static string Describe(Reference r) => $"{r.From} -> {r.Target.FullName}";

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Tipos referenciados por todo tipo do namespace (e aninhados), em assinaturas e no corpo dos métodos.</summary>
    private static List<Reference> ReferencesFrom(string ns) => ReferencesOf(Server.GetTypes()
        .Where(t => t.Namespace == ns || (t.Namespace?.StartsWith(ns + ".", StringComparison.Ordinal) ?? false)));

    private static List<Reference> ReferencesOf(IEnumerable<Type> types)
    {
        var result = new List<Reference>();
        foreach (var type in types)
        {
            var from = type.FullName ?? type.Name;
            void Add(Type? t)
            {
                foreach (var leaf in Flatten(t)) result.Add(new Reference(from, leaf));
            }

            Add(type.BaseType);
            foreach (var i in type.GetInterfaces()) Add(i);
            foreach (var f in type.GetFields(All)) Add(f.FieldType);
            foreach (var p in type.GetProperties(All)) Add(p.PropertyType);
            foreach (var m in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (m is MethodInfo mi) Add(mi.ReturnType);
                foreach (var p in m.GetParameters()) Add(p.ParameterType);
                var body = m.GetMethodBody();
                if (body is null) continue;
                foreach (var l in body.LocalVariables) Add(l.LocalType);
                foreach (var member in Operands(m, body.GetILAsByteArray() ?? []))
                {
                    switch (member)
                    {
                        case Type t: Add(t); break;
                        case FieldInfo f: Add(f.DeclaringType); Add(f.FieldType); break;
                        case MethodBase mb:
                            Add(mb.DeclaringType);
                            if (mb is MethodInfo r) Add(r.ReturnType);
                            foreach (var p in mb.GetParameters()) Add(p.ParameterType);
                            if (mb.IsGenericMethod) foreach (var g in mb.GetGenericArguments()) Add(g);
                            break;
                    }
                }
            }
        }
        return result;
    }

    /// <summary>Membros (tipos, campos, métodos) que o IL de <paramref name="method"/> referencia, na ordem. Também usado por <c>RebuyOnlyThroughMatchmakerTests</c>.</summary>
    internal static IEnumerable<MemberInfo> Operands(MethodBase method, byte[] il)
    {
        var typeArgs = method.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
        var i = 0;
        while (i < il.Length)
        {
            OpCode op;
            if (il[i] == 0xFE)
            {
                op = OpCodesByValue[unchecked((short)(0xFE00 | il[i + 1]))];
                i += 2;
            }
            else
            {
                op = OpCodesByValue[il[i]];
                i += 1;
            }

            switch (op.OperandType)
            {
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    var token = BitConverter.ToInt32(il, i);
                    MemberInfo? member = null;
                    try { member = method.Module.ResolveMember(token, typeArgs, methodArgs); }
                    catch (ArgumentException) { }
                    if (member is not null) yield return member;
                    i += 4;
                    break;
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar: i += 1; break;
                case OperandType.InlineVar: i += 2; break;
                case OperandType.InlineI8:
                case OperandType.InlineR: i += 8; break;
                case OperandType.InlineSwitch: i += 4 + (BitConverter.ToInt32(il, i) * 4); break;
                default: i += 4; break; // InlineBrTarget, InlineI, InlineSig, InlineString, ShortInlineR
            }
        }
    }

    private static IEnumerable<Type> Flatten(Type? t)
    {
        if (t is null) yield break;
        if (t.HasElementType)
        {
            foreach (var e in Flatten(t.GetElementType())) yield return e;
            yield break;
        }
        if (t.IsGenericParameter) yield break;
        yield return t.IsGenericType && !t.IsGenericTypeDefinition ? t.GetGenericTypeDefinition() : t;
        if (t.IsGenericType)
            foreach (var a in t.GetGenericArguments())
                foreach (var e in Flatten(a)) yield return e;
    }
}
