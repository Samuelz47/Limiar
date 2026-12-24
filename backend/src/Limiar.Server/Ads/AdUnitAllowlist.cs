using System.Text.RegularExpressions;

namespace Limiar.Server.Ads;

/// <summary>
/// Blocos Rewarded aceitos no SSV (<c>Ads:AdMob:AdUnitIds</c>; P-113, P-560). O Google manda em <c>ad_unit</c> só o número do
/// bloco (<c>2747237135</c>, https://developers.google.com/admob/android/ssv), e o painel do AdMob mostra o ID inteiro
/// (<c>ca-app-pub-&lt;16 dígitos&gt;/&lt;10 dígitos&gt;</c>). A configuração aceita as duas formas e a comparação é pelo número;
/// se os dois lados trouxerem o publisher, ele também precisa bater.
/// <para>
/// Falha fechada: só a chave <b>ausente</b> em Staging ou Development aceita qualquer bloco; nos outros ambientes, sem a chave
/// todo callback é recusado (SEC-R236-01). Chave presente com item vazio ou malformado restringe do mesmo
/// jeito; o item inválido é ignorado e, se nenhum valer, todo callback é recusado. Por isso lê a seção crua: o binder devolve
/// lista vazia, igual à de chave ausente, quando o valor vem sem o índice (<c>Ads__AdMob__AdUnitIds=…</c>).
/// </para>
/// </summary>
public sealed partial class AdUnitAllowlist
{
    public const string Key = "Ads:AdMob:AdUnitIds";

    private readonly List<(string? Publisher, string Unit)> _units = [];

    private AdUnitAllowlist(bool configured, bool restricted) => (Configured, Restricted) = (configured, restricted);

    /// <summary>Se a chave existe na configuração, com qualquer valor.</summary>
    public bool Configured { get; }

    /// <summary><c>false</c> só sem a chave em Staging/Development: aceita qualquer <c>ad_unit</c> assinado (aviso na partida).</summary>
    public bool Restricted { get; }

    /// <summary>Itens válidos.</summary>
    public int Count => _units.Count;

    /// <summary>Itens vazios ou fora do formato, ignorados (erro na partida).</summary>
    public int Invalid { get; private set; }

    public static AdUnitAllowlist From(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var section = configuration.GetSection(Key);
        var items = section.GetChildren().ToList();
        var configured = section.Value is not null || items.Count > 0;
        var list = new AdUnitAllowlist(configured, configured || !(environment.IsStaging() || environment.IsDevelopment()));
        if (section.Value is not null) list.Invalid++; // valor sem índice: não é uma lista
        foreach (var item in items)
        {
            if (TryParse(item.Value?.Trim(), out var unit)) list._units.Add(unit);
            else list.Invalid++;
        }
        return list;
    }

    /// <summary>Se o <c>ad_unit</c> do callback (assinatura já verificada) é de um bloco aceito.</summary>
    public bool Allows(string? adUnit)
    {
        if (!Restricted) return true;
        if (!TryParse(adUnit, out var got)) return false;
        return _units.Exists(u => u.Unit == got.Unit
            && (u.Publisher is null || got.Publisher is null || u.Publisher == got.Publisher));
    }

    private static bool TryParse(string? text, out (string? Publisher, string Unit) unit)
    {
        var m = Format().Match(text ?? "");
        unit = m.Success ? (m.Groups["pub"].Success ? m.Groups["pub"].Value : null, m.Groups["unit"].Value) : default;
        return m.Success;
    }

    [GeneratedRegex(@"\A(?:ca-app-pub-(?<pub>[0-9]{16})/)?(?<unit>[0-9]{10})\z")]
    private static partial Regex Format();
}
