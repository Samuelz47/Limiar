using System.Reflection;
using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;

namespace Limiar.Contracts.Tests;

public class ArchitectureTests
{
    private const string PublicNs = "Limiar.Contracts.Public";
    private const string PrivateNs = "Limiar.Contracts.Private";
    private static readonly Assembly Asm = typeof(ProtocolInfo).Assembly;

    private static bool IsPrivate(Type t) => t.Namespace is PrivateNs;

    /// <summary>Tipos referenciados por um tipo (base, interfaces, propriedades, campos, genéricos, construtores, métodos), recursivamente nos genéricos/arrays.</summary>
    private static IEnumerable<Type> Referenced(Type t)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var direct = new List<Type?> { t.BaseType };
        direct.AddRange(t.GetInterfaces());
        direct.AddRange(t.GetProperties(all).Select(p => p.PropertyType));
        direct.AddRange(t.GetFields(all).Select(f => f.FieldType));
        direct.AddRange(t.GetConstructors(all).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType));
        foreach (var m in t.GetMethods(all))
        {
            direct.Add(m.ReturnType);
            direct.AddRange(m.GetParameters().Select(p => p.ParameterType));
        }

        foreach (var d in direct)
            foreach (var leaf in Flatten(d))
                yield return leaf;
    }

    private static IEnumerable<Type> Flatten(Type? t)
    {
        if (t is null) yield break;
        if (t.HasElementType) { foreach (var e in Flatten(t.GetElementType())) yield return e; yield break; }
        yield return t;
        if (t.IsGenericType)
            foreach (var a in t.GetGenericArguments())
                foreach (var e in Flatten(a)) yield return e;
    }

    [Fact]
    public void Public_never_references_Private_recursively()
    {
        var publicTypes = Asm.GetTypes().Where(t => t.Namespace == PublicNs).ToList();
        Assert.NotEmpty(publicTypes);

        var seen = new HashSet<Type>();
        var queue = new Queue<Type>(publicTypes);
        var violations = new List<string>();
        while (queue.Count > 0)
        {
            var t = queue.Dequeue();
            if (!seen.Add(t)) continue;
            foreach (var r in Referenced(t))
            {
                if (IsPrivate(r)) violations.Add($"{t.FullName} -> {r.FullName}");
                if (r.Assembly == Asm && r.Namespace is PublicNs) queue.Enqueue(r);
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Self_check_detects_a_private_reference()
    {
        // Garante que o verificador não é vacuamente verde: ele enxerga referências por propriedade, genérico e base.
        Assert.Contains(Referenced(typeof(TableSnapshotPayload)), t => t == typeof(SeatDto));
        Assert.Contains(Referenced(typeof(TurnDto)), t => t == typeof(LegalDtoBase) && IsPrivate(t));
        Assert.Contains(Referenced(typeof(CardsDealtPayload)), t => t == typeof(OwnCardDto) && IsPrivate(t));
        Assert.Contains(Referenced(typeof(OwnCardDto)), t => t == typeof(CardDtoBase));
    }

    [Fact]
    public void Only_Public_and_Private_namespaces_hold_dtos_with_card_values()
    {
        // Cartas com valor só existem em Private (própria) ou como carta aberta em Public.
        var withValue = Asm.GetTypes().Where(t => typeof(CardDtoBase).IsAssignableFrom(t) && t.GetProperty("Value") is not null).ToList();
        Assert.Equivalent(new[] { typeof(PublicCardDto), typeof(OwnCardDto) }, withValue);
        Assert.Equal(PrivateNs, typeof(OwnCardDto).Namespace);
    }

    [Fact]
    public void HiddenCardDto_has_no_property_that_can_carry_a_card_value()
    {
        var names = typeof(HiddenCardDto).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(p => p.Name).Where(n => n != "EqualityContract").ToList();
        Assert.Equal(["FaceUp"], names);
        Assert.Null(typeof(HiddenCardDto).GetProperty("Value"));
        foreach (var forbidden in new[] { "Value", "Rank", "Suit", "Slot", "Origin", "Id", "Index" })
            Assert.DoesNotContain(forbidden, names);
        var fields = typeof(HiddenCardDto).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(f => f.Name).ToList();
        Assert.Empty(fields);
    }

    [Fact]
    public void HiddenCardDto_serializes_as_only_faceUp_false()
    {
        Assert.Equal("{\"faceUp\":false}", System.Text.Json.JsonSerializer.Serialize<CardDtoBase>(HiddenCardDto.Instance, ContractJson.Options));
    }

    [Fact]
    public void Private_payload_types_live_in_Private_and_public_types_do_not_expose_legal_or_own_cards()
    {
        Assert.DoesNotContain(Asm.GetTypes().Where(t => t.Namespace == PublicNs), t => typeof(LegalDtoBase).IsAssignableFrom(t));
        Assert.DoesNotContain(Asm.GetTypes().Where(t => t.Namespace == PublicNs), t => t == typeof(OwnCardDto));
    }

    [Fact]
    public void Reveal_choice_of_the_snapshot_lives_in_Private()
    {
        // D-024: "qual slot foi escolhido" é só do dono (04 A2.1) → RevealChoiceDto e o RevealWindowDto que o carrega.
        Assert.Equal(PrivateNs, typeof(RevealChoiceDto).Namespace);
        Assert.Equal(PrivateNs, typeof(RevealWindowDto).Namespace);
        Assert.Contains(Referenced(typeof(RevealWindowDto)), t => t == typeof(RevealChoiceDto));
        Assert.Contains(Referenced(typeof(TableSnapshotPayload)), t => t == typeof(RevealWindowDto));
    }
}
