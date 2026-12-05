using System.Net;
using System.Net.Sockets;

namespace Limiar.Server.Matchmaking;

/// <summary>
/// Rede do jogador para a exclusão do matchmaking (03 §4 passo 2, anti-colusão de 04):
/// <list type="bullet">
/// <item>IPv4 (e IPv4 mapeado em IPv6, <c>::ffff:a.b.c.d</c>): prefixo <b>/24</b> (<c>a.b.c</c>).</item>
/// <item>IPv6: prefixo <b>/64</b>. É a menor sub-rede que um provedor entrega a um cliente (uma casa ou um
/// aparelho móvel recebe pelo menos um /64), então dois aparelhos na mesma rede doméstica caem no mesmo
/// prefixo, e clientes diferentes da mesma operadora não.</item>
/// </list>
/// IP ausente ou inválido → <c>null</c> (sem exclusão por rede; a de <c>device_hash</c> continua).
/// </summary>
public static class NetworkPrefix
{
    public static string? Of(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip.Trim(), out var address))
            return null;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => $"v4:{bytes[0]}.{bytes[1]}.{bytes[2]}",
            AddressFamily.InterNetworkV6 => "v6:" + Convert.ToHexStringLower(bytes, 0, 8),
            _ => null,
        };
    }
}
