using System.Text;
using Limiar.Server.Ads;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

namespace Limiar.Server.Tests.Ads;

/// <summary>
/// P-560: o SSV traz só o número do bloco e a configuração aceita as duas formas. O número <c>2747237135</c> é o exemplo de
/// <c>ad_unit</c> da documentação oficial (https://developers.google.com/admob/android/ssv). Os publishers são o de teste do
/// Google e um inventado; nenhum ID real.
/// </summary>
public sealed class AdUnitAllowlistTests
{
    private const string Number = "2747237135";
    private const string Full = "ca-app-pub-3940256099942544/2747237135";

    private static HostingEnvironment Env(string name) => new() { EnvironmentName = name };

    /// <summary>Em Staging, o ambiente mais permissivo: o que é recusado aqui é recusado em qualquer um.</summary>
    private static AdUnitAllowlist From(params (string Key, string? Value)[] settings) =>
        AdUnitAllowlist.From(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(AdUnitAllowlist.Key + s.Key, s.Value))).Build(),
            Env(Environments.Staging));

    [Theory]
    [InlineData(Full, Number)]
    [InlineData(Number, Number)]
    [InlineData(Full, Full)]
    [InlineData(Number, Full)]
    [InlineData("  " + Full + " ", Number)] // espaço sobrando no .env
    public void Both_forms_match_by_the_number(string configured, string adUnit)
    {
        var list = From((":0", configured));
        Assert.True(list.Allows(adUnit));
        Assert.Equal((true, 1, 0), (list.Restricted, list.Count, list.Invalid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("2747237136")]                              // outro bloco
    [InlineData("747237135")]                               // sufixo do número
    [InlineData("27472371350")]
    [InlineData(" 2747237135")]
    [InlineData("2747237135\n")]
    [InlineData("/2747237135")]
    [InlineData("٢٧٤٧٢٣٧١٣٥")]                              // dígitos que não são ASCII
    [InlineData("ca-app-pub-3940256099942544~2747237135")]  // ID de app, não de bloco
    [InlineData("ca-app-pub-394/2747237135")]
    [InlineData("ca-app-pub-1111111111111111/2747237135")]  // mesmo número, outro publisher
    [InlineData("x/ca-app-pub-3940256099942544/2747237135")]
    public void Empty_malformed_or_foreign_ad_unit_is_refused(string? adUnit) => Assert.False(From((":0", Full)).Allows(adUnit));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/")]
    [InlineData("*")]
    [InlineData("ca-app-pub-3940256099942544/")]
    [InlineData("ca-app-pub-3940256099942544~2747237135")]
    [InlineData(Full + "," + Number)]
    [InlineData("\"" + Full + "\"")]
    public void Invalid_item_is_reported_and_never_opens_the_list(string? configured)
    {
        var alone = From((":0", configured));
        Assert.Equal((true, 0, 1), (alone.Restricted, alone.Count, alone.Invalid));
        Assert.All(new[] { configured, "", Number, Full }, a => Assert.False(alone.Allows(a)));

        var mixed = From((":0", configured), (":1", Full)); // o item válido continua valendo
        Assert.Equal((1, 1), (mixed.Count, mixed.Invalid));
        Assert.True(mixed.Allows(Number));
        Assert.False(mixed.Allows(configured));
    }

    [Theory]
    [InlineData("")]
    [InlineData(Full)]
    public void Value_without_an_index_is_invalid_and_refuses_everything(string value) // Ads__AdMob__AdUnitIds=… sem __0
    {
        var list = From(("", value));
        Assert.Equal((true, 0, 1), (list.Restricted, list.Count, list.Invalid));
        Assert.False(list.Allows(Number));
    }

    [Fact]
    public void Nested_item_in_json_is_invalid_and_refuses_everything()
    {
        using var json = new MemoryStream(Encoding.UTF8.GetBytes("""{"Ads":{"AdMob":{"AdUnitIds":[{"id":"2747237135"}]}}}"""));
        var list = AdUnitAllowlist.From(new ConfigurationBuilder().AddJsonStream(json).Build(), Env(Environments.Staging));
        Assert.Equal((true, 0, 1), (list.Restricted, list.Count, list.Invalid));
        Assert.False(list.Allows(Number));
    }

    [Theory]
    [InlineData("Staging", true)]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    [InlineData("Prod", false)] // nome de ambiente errado também falha fechado
    public void SEC_R236_01_a_missing_key_accepts_any_ad_unit_only_in_staging_and_development(string environment, bool open)
    {
        var list = AdUnitAllowlist.From(new ConfigurationBuilder().Build(), Env(environment));
        Assert.Equal((false, !open, 0, 0), (list.Configured, list.Restricted, list.Count, list.Invalid));
        Assert.Equal(open, list.Allows(Number));
    }

    [Fact]
    public void A_configured_list_works_in_production()
    {
        var list = AdUnitAllowlist.From(new ConfigurationBuilder()
            .AddInMemoryCollection([KeyValuePair.Create(AdUnitAllowlist.Key + ":0", (string?)Full)]).Build(), Env(Environments.Production));
        Assert.True(list.Allows(Number));
        Assert.False(list.Allows("2747237136"));
    }
}
