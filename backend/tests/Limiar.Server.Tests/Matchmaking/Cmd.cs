using System.Security.Cryptography;
using System.Text;
using Limiar.Server.Matchmaking;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// <c>commandId</c> de teste com nome legível (M4-T18, C1): a recompra só aceita o <c>Guid</c> do hub, então os testes
/// dão nome ao comando e o convertem num <c>Guid</c> fixo.
/// </summary>
internal static class Cmd
{
    public static Guid Id(string name) => new(MD5.HashData(Encoding.UTF8.GetBytes(name)));

    /// <summary>Chave da recompra no ledger para o comando <paramref name="name"/> do usuário.</summary>
    public static string RebuyKey(string userId, string name) => Matchmaker.RebuyKey(userId, Id(name));
}
