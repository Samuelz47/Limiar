using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Limiar.Server.Purchases;

/// <summary>
/// Compra pelo Google Play (03 §3.9.13), em <c>Purchases:Google</c>. Vazio: a venda na loja fica fechada. Pela metade: a partida falha.
/// O JSON da conta de serviço só vem do ambiente, em base64, e nunca vai ao log.
/// </summary>
public sealed partial class GooglePurchaseOptions
{
    public const string Section = "Purchases:Google";

    public string PackageName { get; set; } = "";
    public string ServiceAccountJson { get; set; } = "";
    public string PushServiceAccount { get; set; } = "";
    public string PushAudience { get; set; } = "";

    public bool Configured => PackageName.Length > 0;

    public void Validate()
    {
        string[] values = [PackageName, ServiceAccountJson, PushServiceAccount, PushAudience];
        if (values.All(v => v.Length == 0)) return;
        if (values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"{Section}: preencha PackageName, ServiceAccountJson, PushServiceAccount e PushAudience, ou nenhum.");
        if (!AppIdFormat().IsMatch(PackageName)) throw new InvalidOperationException($"{Section}:PackageName fora do formato.");
        using var key = ReadServiceAccount().Key;
    }

    /// <summary>E-mail e chave RSA da conta de serviço. O erro não repete nada do conteúdo.</summary>
    internal (string Email, RSA Key) ReadServiceAccount()
    {
        try
        {
            using var json = JsonDocument.Parse(Convert.FromBase64String(ServiceAccountJson));
            var rsa = RSA.Create();
            rsa.ImportFromPem(json.RootElement.GetProperty("private_key").GetString());
            return (json.RootElement.GetProperty("client_email").GetString()!, rsa);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or KeyNotFoundException or ArgumentException or CryptographicException or InvalidOperationException)
        {
            throw new InvalidOperationException($"{Section}:ServiceAccountJson não é o JSON de uma conta de serviço em base64.");
        }
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+\z")]
    internal static partial Regex AppIdFormat();
}

/// <summary>Compra pela App Store (03 §3.9.13), em <c>Purchases:Apple</c>. Mesmas regras do Google.</summary>
public sealed partial class ApplePurchaseOptions
{
    public const string Section = "Purchases:Apple";

    public string BundleId { get; set; } = "";
    public string AppAppleId { get; set; } = "";
    public string IssuerId { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string PrivateKey { get; set; } = "";

    public bool Configured => BundleId.Length > 0;

    public void Validate()
    {
        string[] values = [BundleId, AppAppleId, IssuerId, KeyId, PrivateKey];
        if (values.All(v => v.Length == 0)) return;
        if (values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"{Section}: preencha BundleId, AppAppleId, IssuerId, KeyId e PrivateKey, ou nenhum.");
        if (!long.TryParse(AppAppleId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            throw new InvalidOperationException($"{Section}:AppAppleId tem de ser só o número do app.");
        using var key = ReadKey();
    }

    internal ECDsa ReadKey()
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(Encoding.ASCII.GetString(Convert.FromBase64String(PrivateKey)));
            return key;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new InvalidOperationException($"{Section}:PrivateKey não é um .p8 em base64.");
        }
    }
}
