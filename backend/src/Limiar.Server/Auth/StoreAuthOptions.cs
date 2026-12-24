using System.Text.RegularExpressions;

namespace Limiar.Server.Auth;

/// <summary>
/// Vínculo com o Google Play Games (03 §3.8.10), em <c>Auth:Google</c>. Vazio: a rota responde <c>501</c>. Pela metade: a
/// partida falha. O segredo só vem do ambiente.
/// </summary>
public sealed partial class GoogleGamesOptions
{
    public const string Section = "Auth:Google";

    public string GamesApplicationId { get; set; } = "";
    public string WebClientId { get; set; } = "";
    public string WebClientSecret { get; set; } = "";

    public bool Configured => GamesApplicationId.Length > 0;

    public void Validate()
    {
        string[] values = [GamesApplicationId, WebClientId, WebClientSecret];
        if (values.All(v => v.Length == 0)) return;
        if (values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"{Section}: preencha GamesApplicationId, WebClientId e WebClientSecret, ou nenhum dos três.");
        if (!ApplicationIdFormat().IsMatch(GamesApplicationId)) // entra no caminho da URL
            throw new InvalidOperationException($"{Section}:GamesApplicationId tem de ser só o número do projeto do Play Games.");
    }

    [GeneratedRegex(@"^[0-9]{1,32}\z")]
    private static partial Regex ApplicationIdFormat();
}

/// <summary>
/// Vínculo com o Game Center (03 §3.8.10), em <c>Auth:Apple</c>. Só preencher depois da prova em iPhone (P-540): até lá o formato
/// do <c>teamPlayerId</c> e o hash da assinatura são premissas.
/// </summary>
public sealed class AppleGamesOptions
{
    public const string Section = "Auth:Apple";

    public string BundleId { get; set; } = "";

    public bool Configured => BundleId.Length > 0;
}
