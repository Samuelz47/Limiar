using Limiar.Engine.Testing;
using Limiar.Server.Auth;
using Limiar.Server.Projections;
using Limiar.Server.Social;

namespace Limiar.Server.Tests.Social;

/// <summary>03 §3.10.8 C8: elenco de nomes dos bots da sala privada.</summary>
public sealed class PrivateBotNamesTests
{
    private static readonly NicknamePolicy Policy = NicknamePolicy.Load(Path.Combine(AppContext.BaseDirectory, "config"));

    private static string[] Draw(int count, ulong seed, params string[] namesInUse) =>
        [.. PrivateBotNames.Draw(count, namesInUse, new SeededRandomSource(seed), Policy)];

    [Fact]
    public void Cinquenta_nomes_distintos_tambem_na_chave_de_semelhanca()
    {
        Assert.Equal(50, PrivateBotNames.Roster.Length);
        Assert.Equal(50, PrivateBotNames.Roster.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(50, PrivateBotNames.Roster.Select(Policy.SimilarityKey).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Todos_passam_no_formato_e_no_filtro_de_nick() =>
        Assert.Empty(PrivateBotNames.Roster.Where(n => !NicknamePolicy.Valid(n) || !Policy.Allowed(n, "")));

    [Fact]
    public void Nenhum_esta_no_elenco_publico()
    {
        // O elenco público sai do segredo, mas todo nome dele (e o sorteado fora dele) é do gerador.
        Assert.DoesNotContain(PrivateBotNames.Roster, DisplayNames.IsGenerated);
        var shared = SeatNames.BotRoster(new byte[32]).Select(Policy.SimilarityKey).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(PrivateBotNames.Roster, n => shared.Contains(Policy.SimilarityKey(n)));
    }

    [Fact]
    public void Sorteia_sem_repetir_e_so_do_elenco()
    {
        for (var seed = 0UL; seed < 500; seed++)
        {
            var names = Draw(PrivateBotNames.MaxBots, seed);
            Assert.Equal(4, names.Distinct(StringComparer.Ordinal).Count());
            Assert.All(names, n => Assert.Contains(n, PrivateBotNames.Roster));
        }
    }

    [Theory]
    [InlineData("Nando", "Nando")]
    [InlineData("NANDO", "Nando")]
    [InlineData("N4nd0", "Nando")]
    [InlineData("Ju_Mel", "Ju_mel")]
    [InlineData("jumel", "Ju_mel")]
    [InlineData("Rafa_2_7", "Rafa27")]
    public void Nome_parecido_com_o_de_um_humano_fica_fora(string nick, string botName)
    {
        Assert.True(PrivateBotNames.Collides(botName, nick, Policy));
        // Só o nome do humano e um outro ficam livres: o sorteio tem de devolver o outro.
        var inUse = PrivateBotNames.Roster.Where(n => n != botName && n != "Zeca").Append(nick).ToArray();
        Assert.Equal(["Zeca"], Draw(PrivateBotNames.MaxBots, 7, inUse));
    }

    [Fact]
    public void Nick_diferente_nao_colide() =>
        Assert.DoesNotContain(PrivateBotNames.Roster, n => PrivateBotNames.Collides(n, "Corvo_Azul", Policy));

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public void Elenco_insuficiente_devolve_so_os_livres(int free)
    {
        var expected = PrivateBotNames.Roster.Take(free).ToArray();
        var names = Draw(PrivateBotNames.MaxBots, 1, [.. PrivateBotNames.Roster.Skip(free)]);
        Assert.Equal(expected.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void Quantidade_fora_de_0_a_4_e_recusada(int count) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Draw(count, 1));

    [Fact]
    public void Zero_nomes() => Assert.Empty(Draw(0, 1));

    [Fact]
    public void Mesma_seed_mesmo_resultado()
    {
        Assert.Equal(Draw(4, 42, "Gabi"), Draw(4, 42, "Gabi"));
        Assert.NotEqual(Draw(4, 42), Draw(4, 43));
    }
}
