using Limiar.Persistence;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Limiar.Server.Social;

/// <summary>03 §3.10.2. O nick aceito fica exatamente como veio.</summary>
internal sealed partial class NicknamePolicy : INicknamePolicy
{
    // Longas: também no começo ou no fim do nick. Curtas: só como palavra, senão barrariam Botelho e Modesto.
    private static readonly string[] LongReserved = ["admin", "administrador", "administrator", "atendimento", "equipe", "moderacao",
        "moderador", "moderation", "moderator", "oficial", "official", "suporte", "support"];
    private static readonly string[] ShortReserved = ["adm", "bot", "mod", "robo", "sistema", "staff", "system"];

    private static readonly Regex Brand = new(Pattern("limiar", true), Options);
    private static readonly string[] LongReservedPatterns =
        [.. LongReserved.Select(word => Pattern(word, lookalike: true, repeatEdges: true))];
    private static readonly Regex Edges = new(string.Join('|', LongReservedPatterns.Select(p => $@"\A{p}|{p}[0-9]*\z")), Options);
    private static readonly Regex ReservedWords = new($@"\A(?:{string.Join('|', LongReservedPatterns)})[0-9]*\z", Options);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private readonly (Regex Pattern, bool AllowBoundaryCoincidence, HashSet<string>? ExactExceptions)[] _anywhere;
    private readonly Regex[] _exceptions;
    private readonly Regex[] _compounds;
    private readonly Regex _words;

    private sealed record Blocklist(string[]? Anywhere, string[]? ShortAnywhere, string[]? Words, string[]? Exceptions, string[]? Compounds, Dictionary<string, string[]>? ExactExceptions);

    private NicknamePolicy(string[] anywhere, string[] shortAnywhere, string[] words, string[] exceptions, string[] compounds,
        Dictionary<string, string[]> exactExceptions)
    {
        foreach (var list in new[] { anywhere, shortAnywhere, words, exceptions, compounds })
            if (list.Any(w => w is not { Length: >= 2 and <= 16 } || !w.All(char.IsAsciiLetterLower)) || list.Distinct().Count() != list.Length)
                throw InvalidList();
        if (anywhere.Any(w => w.Length < 4) || shortAnywhere.Any(w => w.Length != 4)
            || anywhere.Intersect(shortAnywhere).Any()
            || exactExceptions.Any(x => !anywhere.Contains(x.Key) || x.Value is not { Length: > 0 }
                || x.Value.Any(n => n is null || !Valid(n) || !n.Contains('_'))))
            throw InvalidList();
        _anywhere = [
            .. anywhere.Select(w => (new Regex(Pattern(w), Options), false,
                exactExceptions.TryGetValue(w, out var names) ? new HashSet<string>(names, StringComparer.OrdinalIgnoreCase) : null)),
            .. shortAnywhere.Select(w => (new Regex(Pattern(w), Options), true, (HashSet<string>?)null)),
        ];
        _exceptions = [.. exceptions.Select(w => new Regex(Pattern(w), Options))];
        _compounds = [.. compounds.Select(w => new Regex(Pattern(w) + "[0-9]*", Options))];
        _words = new($@"\A(?:{string.Join('|', words.Concat(ShortReserved).Select(w => Pattern(w, repeatEdges: true)))})[0-9]*\z", Options);
    }

    public static NicknamePolicy Load(string directory)
    {
        try
        {
            var list = JsonSerializer.Deserialize<Blocklist>(File.ReadAllBytes(Path.Combine(directory, "nickname-blocklist.json")),
                JsonSerializerOptions.Web);
            return list is { Anywhere.Length: > 0, ShortAnywhere: not null, Words: not null, Exceptions: not null, Compounds: not null, ExactExceptions: not null }
                ? new(list.Anywhere, list.ShortAnywhere, list.Words, list.Exceptions, list.Compounds, list.ExactExceptions) : throw InvalidList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw InvalidList();
        }
    }

    private static InvalidOperationException InvalidList() => new("nickname-blocklist.json ausente ou inválido.");

    /// <summary>
    /// A letra ou o número que a imita. <paramref name="lookalike"/> iguala também i e l, que se confundem na tela ("Iimiar"):
    /// só para os reservados, porque numa ofensa barraria Vlado.
    /// </summary>
    private static string Symbol(char c, bool lookalike) => c switch
    {
        'i' or 'l' when lookalike => "[il1]",
        'i' => "[i1]", 'l' => "[l1]", 'o' => "[o0]", 'z' => "[z2]", 'e' => "[e3]", 'a' => "[a4]",
        's' => "[s5]", 'g' => "[g69]", 't' => "[t7]", 'b' => "[b8]", _ => c.ToString(),
    };

    private static string Pattern(string word, bool lookalike = false, bool repeatEdges = false)
    {
        var text = "";
        for (int i = 0, end; i < word.Length; i = end)
        {
            for (end = i + 1; end < word.Length && word[end] == word[i];) end++;
            text += $"{Symbol(word[i], lookalike)}{{{end - i}{(repeatEdges || i > 0 && end < word.Length ? "," : "")}}}";
        }
        return text;
    }

    public static bool Valid(string value) => value.Length is >= 3 and <= 16 && char.IsAsciiLetter(value[0])
        && value[^1] != '_' && !value.Contains("__", StringComparison.Ordinal)
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    [GeneratedRegex(@"\A[A-Za-z]+_[A-Za-z]+_[0-9]{3}\z")]
    private static partial Regex GeneratedName();

    [GeneratedRegex(@"\A(?:boot|mood)[0-9]*\z", Options)]
    private static partial Regex CommonWords();

    public string SimilarityKey(string value) => Fold(value.Replace("_", ""));

    public bool Allowed(string value, string ownName)
    {
        // O formato gerado só vale para o nome da própria conta (03 §3.10.2).
        if (GeneratedName().IsMatch(value)) return value == ownName;

        // Partes separadas por '_' ou pela maiúscula (CamelCase). starts[i]: uma parte começa na letra i do nome sem '_'.
        var name = value.Replace("_", "");
        var starts = new bool[name.Length + 1];
        starts[0] = starts[^1] = true;
        for (int i = 1, n = 1; i < value.Length; i++)
        {
            if (value[i] == '_') continue;
            var upper = char.IsAsciiLetterUpper(value[i]);
            starts[n++] = value[i - 1] == '_' || upper && (!char.IsAsciiLetterUpper(value[i - 1])
                || i + 1 < value.Length && char.IsAsciiLetterLower(value[i + 1]));
        }

        if (Brand.IsMatch(name) || Edges.IsMatch(name)) return false;
        // O composto só vale separado do resto: Pica_Pau passa, Pica_Paulo não.
        var compounds = _compounds.SelectMany(x => x.Matches(name)).Where(m => starts[m.Index] && starts[m.Index + m.Length]).ToArray();
        for (var i = 0; i < name.Length; i++)
        {
            if (!starts[i]) continue;
            for (var j = i + 1; j <= name.Length; j++)
            {
                if (!starts[j]) continue;
                var word = name.AsSpan(i, j - i);
                if ((ReservedWords.IsMatch(word) || _words.IsMatch(word) && !CommonWords().IsMatch(word))
                    && !compounds.Any(m => m.Index <= i && m.Index + m.Length >= j))
                    return false;
            }
        }

        var harmless = _exceptions.SelectMany(x => x.Matches(name)).ToArray();
        return !_anywhere.Any(term => term.ExactExceptions?.Contains(value) != true && term.Pattern.Matches(name).Any(m =>
        {
            int start = m.Index, end = start + m.Length;
            bool edge = starts[start] || starts[end];
            if (term.AllowBoundaryCoincidence && !edge && starts.AsSpan(start + 1, m.Length - 1).Contains(true))
                return false;
            return !harmless.Any(x => x.Index <= start && x.Index + x.Length >= end
                && !(starts[start] && x.Index < start) && !(starts[end] && x.Index + x.Length > end));
        }));
    }

    // Chave de semelhança entre nicks de amigos, não a recusa.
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
