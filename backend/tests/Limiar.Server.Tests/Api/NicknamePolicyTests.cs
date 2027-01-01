using System.Text.Json;
using Limiar.Server.Auth;
using Limiar.Server.Social;

namespace Limiar.Server.Tests.Api;

/// <summary>SOC-02 (SEC-S1-40): a recusa do nick, com a lista real do servidor.</summary>
public sealed class NicknamePolicyTests
{
    private static readonly NicknamePolicy Policy = NicknamePolicy.Load(Path.Combine(AppContext.BaseDirectory, "config"));

    [Theory(DisplayName = "SOC-02 nick recusado")]
    [InlineData("LimiarSuporte SuporteLimiar LimiarOficial AdminLimiar EquipeLimiar ModLimiar OLimiar2 Iimiar Liimiar L1m1ar")]
    [InlineData("Adm Moderacao Admin Adm1n JoaoAdmin99 joaosuporte SuP0rt3 AdminJoao Eu_Suporte_1 a_d_m_i_n Suuporte")]
    [InlineData("Bot B_0_t Bot99 BotFeliz FelizBot ModBob BobMOD ADMBob Staff Robo_7")]
    [InlineData("Hitler Nazi Estupro EstupradorX Buceta Bucetinha FilhoDaPuta Caralhoo Caralhudo K4ralho Piroca Piroka Pirocudo minhaputA Fodido")]
    [InlineData("F_u_c_k FuCkYou NaziRei DisPuta dis_puta Niggerr Cu Cu_123 FdP Corvo_Puta99 Pussy C0ck Dick_1 Vagina Porra Porra_Da")]
    // Ambíguas (decisão final de Samuel, 2026-12-31)
    [InlineData("Viado V1ad0 ViadoX Viada Bicha Bichas B1ch4 Sou_Bicha Sapatao Sapat4o Puta Vadia Vadias Vagabunda Prostituta Retardado Retardada")]
    [InlineData("Faggot Fag Dyke Bitch Slut Whore Hooker Prostitute Retard Retarded Tranny")]
    [InlineData("Macaco Macaca M4c4c0 MACACO Macacoo Maaacaco Mac_aco Ma_ca_co Macako Makaco Makako Macaquinho Macaquice SeuMacaco macacos macaco99 Macaca_O")]
    [InlineData("Pica Pic4 P_i_c_a Pica99 Minha_Pica PicaGrande Pica_Paulo PicaPauzao Pica_Pau_Pica Van_Dykes_Dyke")]
    [InlineData("Arrombado Vagabundo Cuzao Bunda Bixa Viadagem Pedo")]
    public void Refused(string names) =>
        Assert.Equal("", string.Join(" ", names.Split(" ").Where(n => Policy.Allowed(n, ""))));

    [Theory(DisplayName = "SOC-02 nome comum aceito")]
    [InlineData("Botelho Modesto Modelo Moderno Boot Botafogo Adamastor Ademir Admiral Stafford Robson Similar Preliminar")]
    [InlineData("Deputado Computador ComputaTudo Disputa Reputacao Maputo Caputo Temporal Tropical Picasso Epica Esmeralda")]
    [InlineData("Enviado EnviadoDoCeu Desviado Aviador Viaduto Vlado Vladimir Lotario Notario Rotario")]
    [InlineData("Nazira Nazir Nazinho Nazinha Ashkenazi Ignazio Nazareno Benazir AnaZilda Ana_Zilda Luna_Zita Nigeria Niger Yamashita Yoshito Shitake")]
    // Xingamento leve e palavrão não sexual, em português e em inglês
    [InlineData("Otario Otaria Babaca Merda SeuMerda Corno Bosta Imbecil Escroto Bundao Idiota Trouxa Shit Bastard")]
    [InlineData("Pica_Pau PicaPau picapau Picapau99 Pica_Pau_99 PICA_PAU O_Pica_Pau Picasso Picape Picanha Picareta Tipica Van_Dyke VanDyke")]
    [InlineData("Macacao Macae Macau Macarrao Macacu Bichano Bichara Bichao Bichinho Lagartixa Porrada Porradeiro Retardatario")]
    [InlineData("Computadora Deputada Disputado Reputado Amputado Imputar Putin Vadiar Evadia Sapato Sapateiro Cassia Passaro Classico")]
    [InlineData("Cuzco Curitiba Penicilina Peninsula Raccoon Tycoon Hancock Hitchcock Dickens Dickinson Essex Sussex Analia Analise Titsuki")]
    [InlineData("SummerDay Summerday OpenIsland Scunthorpe Therapist Peacock Cocktail Canal Uranus Janus Grape Sexta_Feira")]
    [InlineData("Escuro Cuca Cuiaba Bichano Abundancia Unicornio Invadia Cortesao Documento Cassandra Isis Pinto Corvo_Azul")]
    [InlineData("Maria Joao123 Ana Pedro Lucas_10 Gabi Rafael Beatriz Thiago Leticia Xx_Lobo_xX DragaoNegro Capivara Babacar")]
    [InlineData("Mood LunaZita Snigger Slutsky Nightingale Callisto Carapicuiba Jaguatirica BeijaFlor Waterloo")]
    [InlineData("Carlos_Luta Lucas_Lutador Chris_Luther")]
    [InlineData("Silvia_Dores Via_Do_Sol Vampiro_Calmo Por_Razao Vapor_Raro Dona_Zilda Diana_Zita")]
    public void Accepted(string names) =>
        Assert.Equal("", string.Join(" ", names.Split(" ").Where(n => !Policy.Allowed(n, ""))));

    [Fact(DisplayName = "SOC-02 toda exceção serve para algum termo da lista: sem ele, sai")]
    public void Exceptions_are_used()
    {
        using var list = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "config", "nickname-blocklist.json")));
        string[] Terms(string key) => [.. list.RootElement.GetProperty(key).EnumerateArray().Select(x => x.GetString()!)];
        var anywhere = Terms("anywhere").Concat(Terms("shortAnywhere")).ToArray();
        var words = Terms("words");
        foreach (var entry in list.RootElement.GetProperty("exactExceptions").EnumerateObject())
        {
            Assert.Contains(entry.Name, anywhere);
            Assert.All(entry.Value.EnumerateArray(), name =>
                Assert.Contains(entry.Name, name.GetString()!.Replace("_", ""), StringComparison.OrdinalIgnoreCase));
        }
        Assert.All(Terms("exceptions"), e => Assert.Contains(anywhere, w => e.Contains(w, StringComparison.Ordinal)));
        Assert.All(Terms("compounds"), e => Assert.Contains(words, w => e.Contains(w, StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "SOC-02 todo nome gerado vale para a própria conta e só para ela")]
    public void Generated()
    {
        foreach (var name in from a in DisplayNames.AllAdjectives from b in DisplayNames.AllAnimals select $"{a}_{b}_123")
        {
            Assert.True(Policy.Allowed(name, name), name);
            Assert.False(Policy.Allowed(name, "Outro_Lobo_123"), name);
        }
    }
}
