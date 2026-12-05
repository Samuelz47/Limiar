using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Limiar.Engine.Testing;

/// <summary>
/// Referências externas de um assembly, para os testes de arquitetura/segurança (04 A3, M1-T15).
/// <para>
/// Com cobertura ligada (<c>--collect "XPlat Code Coverage"</c>), o coverlet reescreve o assembly em disco e
/// injeta o tipo <c>Coverlet.Core.Instrumentation.Tracker.*</c>, que usa <c>DateTime.UtcNow</c>,
/// <c>Guid.NewGuid</c> e <c>Environment</c>. Por isso os membros são lidos do IL dos métodos do próprio
/// assembly, ignorando os tipos injetados; varrer a tabela <c>MemberRef</c> inteira daria falso positivo no CI.
/// </para>
/// </summary>
public static class MetadataScanner
{
    private const string InstrumentationNamespacePrefix = "Coverlet.";

    private static readonly Dictionary<short, OperandType> OpCodeOperands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value, o => o.OperandType);

    /// <summary>
    /// <c>Tipo</c> para toda referência a tipo externo e <c>Tipo::Membro</c> para todo membro externo
    /// usado no IL de métodos que não são de instrumentação de cobertura.
    /// Com <paramref name="namespacePrefix"/>, só o IL dos tipos desse namespace (e dos aninhados neles) entra.
    /// </summary>
    public static HashSet<string> References(Assembly assembly, string? namespacePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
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
        if (namespacePrefix is null)
            foreach (var h in md.TypeReferences)
                refs.Add(Name(h));

        void AddMember(MemberReferenceHandle h)
        {
            var m = md.GetMemberReference(h);
            if (m.Parent.Kind == HandleKind.TypeReference)
                refs.Add($"{Name((TypeReferenceHandle)m.Parent)}::{md.GetString(m.Name)}");
        }

        foreach (var typeHandle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(typeHandle);
            if (IsInstrumentation(md, type))
                continue;
            if (namespacePrefix is not null && !InNamespace(md, type, namespacePrefix))
                continue;
            foreach (var methodHandle in type.GetMethods())
            {
                var method = md.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                    continue;
                foreach (var token in Tokens(pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader()))
                {
                    var handle = MetadataTokens.EntityHandle(token);
                    switch (handle.Kind)
                    {
                        case HandleKind.MemberReference:
                            AddMember((MemberReferenceHandle)handle);
                            break;
                        case HandleKind.MethodSpecification:
                            var spec = md.GetMethodSpecification((MethodSpecificationHandle)handle);
                            if (spec.Method.Kind == HandleKind.MemberReference)
                                AddMember((MemberReferenceHandle)spec.Method);
                            break;
                        case HandleKind.TypeReference when namespacePrefix is not null:
                            refs.Add(Name((TypeReferenceHandle)handle));
                            break;
                    }
                }
            }
        }

        return refs;
    }

    private static bool InNamespace(MetadataReader md, TypeDefinition type, string prefix)
    {
        while (type.GetDeclaringType() is { IsNil: false } declaring)
            type = md.GetTypeDefinition(declaring);
        var ns = md.GetString(type.Namespace);
        return ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal);
    }

    private static bool IsInstrumentation(MetadataReader md, TypeDefinition type)
    {
        while (true)
        {
            if (md.GetString(type.Namespace).StartsWith(InstrumentationNamespacePrefix, StringComparison.Ordinal))
                return true;
            var declaring = type.GetDeclaringType();
            if (declaring.IsNil)
                return false;
            type = md.GetTypeDefinition(declaring);
        }
    }

    /// <summary>Tokens de metadados dos operandos de cada instrução do corpo do método.</summary>
    private static IEnumerable<int> Tokens(BlobReader il)
    {
        var tokens = new List<int>();
        while (il.RemainingBytes > 0)
        {
            short code = il.ReadByte();
            if (code == 0xFE)
                code = unchecked((short)(0xFE00 | il.ReadByte()));
            switch (OpCodeOperands[code])
            {
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                case OperandType.InlineSig:
                    tokens.Add(il.ReadInt32());
                    break;
                case OperandType.InlineString:
                case OperandType.InlineI:
                case OperandType.InlineBrTarget:
                case OperandType.ShortInlineR:
                    il.Offset += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    il.Offset += 8;
                    break;
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                case OperandType.ShortInlineBrTarget:
                    il.Offset += 1;
                    break;
                case OperandType.InlineVar:
                    il.Offset += 2;
                    break;
                case OperandType.InlineSwitch:
                    var n = il.ReadInt32();
                    il.Offset += 4 * n;
                    break;
                case OperandType.InlineNone:
                    break;
                default:
                    throw new InvalidOperationException($"Operando IL desconhecido no opcode 0x{code:X4}.");
            }
        }
        return tokens;
    }
}
