using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Auth;

/// <summary>Opções do JWT HS256. A chave vem SEMPRE de configuração (<c>Jwt:Key</c>), nunca do código.</summary>
public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public const int MinKeyBytes = 32;

    public string Issuer { get; set; } = "limiar";
    public string Audience { get; set; } = "limiar-app";
    public string Key { get; set; } = "";
    public int AccessMinutes { get; set; } = 15;

    public SymmetricSecurityKey SigningKey()
    {
        var bytes = Encoding.UTF8.GetBytes(Key);
        if (bytes.Length < MinKeyBytes)
            throw new InvalidOperationException($"Jwt:Key ausente ou menor que {MinKeyBytes} bytes. Defina Jwt__Key no ambiente.");
        return new SymmetricSecurityKey(bytes);
    }
}
