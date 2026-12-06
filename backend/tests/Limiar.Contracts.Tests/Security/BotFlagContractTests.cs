using System.Reflection;
using Limiar.Contracts;

namespace Limiar.Contracts.Tests.Security;

/// <summary>
/// SEC-M1-02 (revisão M1-T15, confirmação P-09): "é bot" nunca sai do servidor (04 A2.1). O <c>PlayerSeated.IsBot</c>
/// do engine é uso interno; o contrato não pode ter onde carregá-lo. Teste de reflexão pedido pela correção da
/// M1-T15: nenhum tipo, propriedade, campo, parâmetro de construtor, constante ou valor de enum do
/// <c>Limiar.Contracts</c> fala em bot. O fio é coberto por <c>FrameCaptureTests.Captura_B_mao_com_bots_indistinguiveis</c>.
/// </summary>
public sealed class BotFlagContractTests
{
    private static readonly Assembly Contracts = typeof(ProtocolInfo).Assembly;
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static bool MentionsBot(string? name) => name?.Contains("bot", StringComparison.OrdinalIgnoreCase) == true;

    [Fact]
    public void No_contract_member_can_carry_a_bot_flag()
    {
        var hits = new List<string>();
        foreach (var t in Contracts.GetTypes().Where(t => !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute))))
        {
            if (MentionsBot(t.Name)) hits.Add($"tipo {t.FullName}");
            hits.AddRange(t.GetProperties(All).Where(p => MentionsBot(p.Name)).Select(p => $"{t.Name}.{p.Name}"));
            hits.AddRange(t.GetFields(All).Where(f => MentionsBot(f.Name)).Select(f => $"{t.Name}.{f.Name}"));
            hits.AddRange(t.GetConstructors(All).SelectMany(c => c.GetParameters()).Where(p => MentionsBot(p.Name)).Select(p => $"{t.Name}({p.Name})"));
            hits.AddRange(t.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string) && MentionsBot((string?)f.GetRawConstantValue()))
                .Select(f => $"{t.Name}.{f.Name} = \"{f.GetRawConstantValue()}\""));
        }
        Assert.Empty(hits);
    }
}
