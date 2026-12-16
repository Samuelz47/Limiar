using System.Text;

namespace Limiar.Server.Auth;

/// <summary>
/// Auth guest (03 §3.7, D-050). Seção <c>Auth</c>. O pepper vem SEMPRE do ambiente (<c>Auth__DevicePepper</c>), nunca
/// do código nem do <c>appsettings.json</c>: com ele, o hash do aparelho e do IP não se reverte por força bruta.
/// </summary>
public sealed class GuestAuthOptions
{
    public const string Section = "Auth";
    public const string ConnectionStringName = "Limiar";
    public const int MinPepperBytes = 32;

    public string DevicePepper { get; set; } = "";

    /// <summary>02 §7: máx. 3 contas guest por IP em 24 h.</summary>
    public int MaxGuestsPerIp { get; set; } = 3;

    public int GuestIpWindowHours { get; set; } = 24;

    /// <summary>03 §3.7: refresh de 180 dias.</summary>
    public int RefreshDays { get; set; } = 180;

    /// <summary>04 A4: auth 10/min/IP.</summary>
    public int RequestsPerMinutePerIp { get; set; } = 10;

    public byte[] PepperBytes()
    {
        var bytes = Encoding.UTF8.GetBytes(DevicePepper ?? "");
        if (bytes.Length < MinPepperBytes)
            throw new InvalidOperationException(
                $"Auth:DevicePepper ausente ou menor que {MinPepperBytes} bytes. Defina Auth__DevicePepper no ambiente (openssl rand -base64 32).");
        return bytes;
    }
}
