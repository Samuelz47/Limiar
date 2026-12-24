using System.Security.Cryptography;
using System.Text;
using Limiar.Server.Auth;

namespace Limiar.Server.Projections;

/// <summary>
/// O que um assento mostra de quem está sentado (03 §3.5 <c>Seat</c>). <c>PublicId</c> é o <c>playerId</c> do fio:
/// opaco e por mesa, nunca o <c>userId</c> nem o id interno do assento. Bots e humanos têm o mesmo formato (o
/// "é bot" nunca sai do servidor, 04 A2.1).
/// </summary>
public sealed record PlayerPublicProfile(string PublicId, string DisplayName, string AvatarSku, string CardBackSku);

/// <summary>
/// Resolve o perfil público de um assento a partir do id interno (<c>SeatState.PlayerId</c>). Chamado na thread da
/// mesa: não pode bloquear nem fazer I/O (perfil e cosméticos ficam em memória, carregados ao sentar).
/// </summary>
public interface IPlayerDirectory
{
    PlayerPublicProfile Describe(string tableId, string playerId);
}

/// <summary>
/// Saldo da carteira do jogador para o <c>RebuyOffer.walletBalance</c> (03 §3.6). Chamado na thread da mesa: leitura
/// em memória, sem bloquear. O saldo é dado do próprio dono e só vai no frame individual dele.
/// </summary>
public interface IWalletBalanceReader
{
    long GetBalance(string playerId);
}

/// <summary>
/// Diretório padrão: <c>PublicId</c> = HMAC-SHA256(segredo, mesa ‖ id) truncado, então é estável na mesa, diferente entre
/// mesas e não reversível sem o segredo. O nome vem de <see cref="SeatNames"/>, preenchido pelo Matchmaker antes de o jogador
/// sentar (M4-T35). Sem registro (mesa montada fora do Matchmaker: simulador e testes), sai um nome do mesmo formato derivado
/// do HMAC. Os cosméticos ainda são placeholders iguais para bots e humanos.
/// </summary>
public sealed class OpaquePlayerDirectory : IPlayerDirectory
{
    private static readonly string[] FreeAvatars = ["avatar_fox", "avatar_owl"];
    private const string DefaultCardBack = "back_plain";

    private readonly byte[] _secret;

    private readonly SeatNames? _names;

    public OpaquePlayerDirectory(byte[] secret, SeatNames? names = null)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length < 32)
            throw new ArgumentException("O segredo do diretório precisa de ≥ 32 bytes.", nameof(secret));
        _secret = [.. secret];
        _names = names;
    }

    public PlayerPublicProfile Describe(string tableId, string playerId)
    {
        ArgumentNullException.ThrowIfNull(tableId);
        ArgumentNullException.ThrowIfNull(playerId);

        var mac = HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes($"{tableId.Length}:{tableId}|{playerId}"));
        var publicId = "p_" + Convert.ToHexStringLower(mac.AsSpan(0, 6));
        var name = _names?.Find(tableId, playerId) ?? DisplayNames.FromHash(mac.AsSpan(10, 6));
        var avatar = FreeAvatars[mac[8] % FreeAvatars.Length];
        return new PlayerPublicProfile(publicId, name, avatar, DefaultCardBack);
    }
}
