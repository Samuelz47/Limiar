using System.Collections.Immutable;
using Limiar.Engine.Rng;
using Limiar.Persistence;

namespace Limiar.Server.Social;

/// <summary>
/// Nomes dos bots da sala privada (03 §3.10.8, C8): elenco só da sala, à parte do elenco público de
/// <see cref="Projections.SeatNames"/>. Quem já está na sala fica com o nome; o bot nunca recebe um parecido.
/// </summary>
internal static class PrivateBotNames
{
    /// <summary>A sala tem 4 lugares.</summary>
    public const int MaxBots = 4;

    public static ImmutableArray<string> Roster { get; } =
    [
        "Biazinha", "Rafa27", "Nando", "Ju_mel", "Caio83", "Lari", "Dudu_7", "TatiLua", "guizao", "Mari22",
        "ViniLeve", "Bela_09", "Gabi", "LeoDoSol", "Nati31", "Pedrinho", "LuanaR", "Gui_88", "NinaAzul", "Dani",
        "Fefe12", "Zeca", "Manu_21", "Iago", "LilaFlor", "Caju", "Pingo42", "Sol_de_Maio", "Tuca", "Melzinha",
        "Pipoca7", "LuaClara", "Cafezinho", "Kiwi_3", "Brisa", "Jujuba", "ChuvaMansa", "Biscoito9", "Tico", "Amora",
        "Sabia", "PeDeVento", "CocoVerde", "Nuvem17", "Canela", "MarAzul", "Cacau_5", "Jabuti", "Girassol", "Pimenta8",
    ];

    /// <summary>O nome de bot e o nick têm a mesma chave de semelhança (para o nick que chega depois do sorteio).</summary>
    public static bool Collides(string botName, string nick, INicknamePolicy policy) =>
        policy.SimilarityKey(botName) == policy.SimilarityKey(nick);

    /// <summary>
    /// Sorteia <paramref name="count"/> nomes, sem repetir e sem nenhum parecido com os de <paramref name="namesInUse"/>
    /// (nicks dos humanos presentes e nomes de bots já na sala). Se o elenco livre não bastar, devolve todos os livres:
    /// quem chama confere o tamanho.
    /// </summary>
    public static ImmutableArray<string> Draw(int count, IReadOnlyCollection<string> namesInUse, IRandomSource rng,
        INicknamePolicy policy)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxBots);

        var used = namesInUse.Select(policy.SimilarityKey).ToHashSet(StringComparer.Ordinal);
        var free = Roster.Where(name => !used.Contains(policy.SimilarityKey(name))).ToList();
        var drawn = ImmutableArray.CreateBuilder<string>();
        while (drawn.Count < count && free.Count > 0)
        {
            var index = rng.NextInt(free.Count);
            drawn.Add(free[index]);
            free.RemoveAt(index);
        }
        return drawn.ToImmutable();
    }
}
