using Limiar.Persistence;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Limiar.Server.Social;

/// <summary>03 §3.10.2. A normalização só serve para a recusa. O nick aceito fica exatamente como veio.</summary>
internal sealed partial class NicknamePolicy : INicknamePolicy
{
    private readonly HashSet<string> _blocked = new(StringComparer.Ordinal);

    private NicknamePolicy(string[] words)
    {
        foreach (var word in words)
        {
            if (word is not { Length: >= 3 and <= 16 } || !word.All(char.IsAsciiLetterLower) || !_blocked.Add(Fold(word)))
                throw InvalidList();
        }
        foreach (var word in new[] { "limiar", "admin", "administrador", "suporte", "support", "moderador",
            "moderator", "mod", "oficial", "official", "bot", "robo", "staff", "equipe", "sistema", "system" })
            _blocked.Add(Fold(word));
    }

    public static NicknamePolicy Load(string directory)
    {
        try
        {
            var words = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(Path.Combine(directory, "nickname-blocklist.json")));
            return words is { Length: > 0 } ? new(words) : throw InvalidList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw InvalidList();
        }
    }

    private static InvalidOperationException InvalidList() => new("nickname-blocklist.json ausente ou inválido.");

    public static bool Valid(string value) => value.Length is >= 3 and <= 16 && char.IsAsciiLetter(value[0])
        && value[^1] != '_' && !value.Contains("__", StringComparison.Ordinal)
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    [GeneratedRegex(@"\A[A-Za-z]+_[A-Za-z]+_[0-9]{3}\z")]
    private static partial Regex GeneratedName();

    public string SimilarityKey(string value) => Fold(value.Replace("_", ""));

    public bool Allowed(string value, string ownName)
    {
        // O formato gerado só vale para o nome da própria conta (03 §3.10.2).
        if (value != ownName && GeneratedName().IsMatch(value)) return false;
        // Palavras inteiras e blocos entre '_'. Também juntamos blocos para pegar a_d_m_i_n, sem barrar Botelho.
        var parts = value.Split('_');
        for (var i = 0; i < parts.Length; i++)
        {
            var word = "";
            for (var j = i; j < parts.Length; j++)
            {
                word += parts[j];
                for (int n = word.Length; n >= 3; n--)
                {
                    if (_blocked.Contains(Fold(word[..n]))) return false;
                    if (!char.IsAsciiDigit(word[n - 1])) break;
                }
            }
        }
        return true;
    }

    private static string Fold(string word) => string.Create(word.Length, word, (span, source) =>
    {
        for (int i = 0; i < source.Length; i++)
            span[i] = char.ToLowerInvariant(source[i]) switch
            {
                '0' => 'o', '1' or 'l' => 'i', '2' => 'z', '3' => 'e', '4' => 'a', '5' => 's',
                '6' => 'g', '7' => 't', '8' => 'b', '9' => 'g', var c => c,
            };
    });
}
