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
    [InlineData("Hitler Nazi Viado Estupro Buceta FilhoDaPuta SeuMerda Caralhoo suamerda M3_rd4 MeerdaX RuimMerdaAli minhaputA")]
    [InlineData("F_u_c_k FuCkYou Shit5 5hitt V1ad0 NaziRei DisPuta dis_puta Niggerr Cu Cu_123 FdP Corvo_Puta99")]
    public void Refused(string names) =>
        Assert.Equal("", string.Join(" ", names.Split(" ").Where(n => Policy.Allowed(n, ""))));

    [Theory(DisplayName = "SOC-02 nome comum aceito")]
    [InlineData("Botelho Modesto Modelo Moderno Boot Botafogo Adamastor Ademir Admiral Stafford Robson Similar Preliminar")]
    [InlineData("Deputado Computador ComputaTudo Disputa Reputacao Maputo Caputo Temporal Tropical Picasso Epica Esmeralda")]
    [InlineData("Enviado EnviadoDoCeu Desviado Aviador Viaduto Vlado Vladimir Lotario Notario Rotario")]
    [InlineData("Nazira Nazir Ignazio Nazareno Benazir AnaZilda Ana_Zilda Luna_Zita Nigeria Niger Yamashita Yoshito Shitake")]
    [InlineData("SummerDay Summerday OpenIsland Scunthorpe Therapist Peacock Cocktail Canal Uranus Janus Grape Sexta_Feira")]
    [InlineData("Escuro Cuca Cuiaba Bichano Abundancia Unicornio Invadia Cortesao Documento Cassandra Isis Pinto Corvo_Azul")]
    [InlineData("Maria Joao123 Ana Pedro Lucas_10 Gabi Rafael Beatriz Thiago Leticia Xx_Lobo_xX DragaoNegro Capivara Babacar")]
    public void Accepted(string names) =>
        Assert.Equal("", string.Join(" ", names.Split(" ").Where(n => !Policy.Allowed(n, ""))));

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
