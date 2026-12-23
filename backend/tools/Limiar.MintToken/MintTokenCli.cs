using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Limiar.Server.Auth;
using Microsoft.Extensions.Options;

namespace Limiar.MintToken;

/// <summary>Entrada e saída do <see cref="MintTokenCli"/> (o <c>Program</c> passa o console; os testes, buffers).</summary>
public sealed record MintTokenIo(
    Func<string, string?> GetEnvironmentVariable,
    TextReader? Stdin,
    bool StdinIsRedirected,
    TextWriter Stdout,
    TextWriter Stderr,
    TimeProvider Time);

/// <summary>
/// Emite um token de tester para o staging (M3-T16, P-20, D-038): JWT HS256 assinado pelo <see cref="DevTokenIssuer"/>
/// do servidor, com <c>sub</c> = <c>tester_&lt;nome&gt;</c>, <c>name</c> = <c>&lt;nome&gt;</c> e vida de 24 h por padrão,
/// no máximo 30 dias. O token passa no mesmo <c>JwtBearer</c> do servidor (iss, aud, vida e chave), sem afrouxar nada.
/// <para>Regras de sigilo (DoD 2):</para>
/// <list type="bullet">
/// <item>A chave entra só pela variável <c>Jwt__Key</c> (mesmo nome do servidor) ou por <c>--key-stdin</c> (pipe).
/// Opção com cara de chave na linha de comando é recusada: o argumento fica no histórico do shell e na lista de processos.</item>
/// <item>Nenhuma mensagem ecoa valor de argumento, a chave ou a mensagem de exceção da biblioteca de JWT.</item>
/// <item>stdout recebe só o JWT (para <c>$(...)</c>); todo o resto vai para stderr.</item>
/// </list>
/// </summary>
public static class MintTokenCli
{
    public const string KeyVariable = "Jwt__Key";
    public const string IssuerVariable = "Jwt__Issuer";
    public const string AudienceVariable = "Jwt__Audience";
    public const string SubjectPrefix = "tester_";

    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitUsage = 2;

    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(30);

    /// <summary>2 a 24 caracteres <c>[a-z0-9-]</c>, começando por letra. Nunca cabe uma chave válida (≥ 32 bytes).</summary>
    private static readonly Regex TesterName = new("^[a-z][a-z0-9-]{1,23}\\z", RegexOptions.CultureInvariant);

    private static readonly Regex Lifetime = new("^([0-9]{1,6})([mhd])\\z", RegexOptions.CultureInvariant);

    private const string KeyInArgumentMessage =
        "a chave nunca entra por argumento (fica no histórico do shell e na lista de processos). "
        + "Use a variável Jwt__Key ou --key-stdin. Se você digitou a chave real na linha de comando, considere-a "
        + "exposta e rotacione o JWT_KEY do staging (isso revoga todos os tokens).";

    private const string PaddedKeyMessage =
        "aviso: a chave começa ou termina com espaço, aspas ou BOM (o valor não é exibido). Ela é usada como chegou: "
        + "se o servidor responder 401, mande a chave sem esses caracteres (no .env, o valor do JWT_KEY vai sem aspas).";

    public const string Usage =
        """
        Limiar.MintToken: token de tester para o staging (M3-T16).

        uso:
          Jwt__Key=... Limiar.MintToken --name <nome> [--ttl <vida>]
          <comando que imprime a chave> | Limiar.MintToken --key-stdin --name <nome> [--ttl <vida>]

          --name <nome>   tester: 2 a 24 caracteres [a-z0-9-], começando por letra. sub = tester_<nome>
          --ttl <vida>    <n>m, <n>h ou <n>d; padrão 24h, máximo 30d
          --key-stdin     lê a chave (uma linha) do stdin, que precisa vir de um pipe
          -h, --help      esta ajuda

        A chave nunca entra por argumento. Jwt__Issuer e Jwt__Audience (opcionais) seguem o servidor.
        stdout recebe só o JWT; avisos vão para stderr. Ver infra/README.md, "Token de tester".
        """;

    public static int Run(IReadOnlyList<string> args, MintTokenIo io)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(io);

        string? name = null;
        string? ttlText = null;
        var keyStdin = false;

        // 0) Chave digitada na linha de comando, em qualquer posição (inclusive junto do --help): avisa da rotação.
        if (args.Any(LooksLikeKeyValue)) return Fail(io, ExitUsage, KeyInArgumentMessage);

        // 1) Estrutura da linha de comando. Nenhum valor de argumento é ecoado: pode ser a chave colada por engano.
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string option = arg;
            string? inline = null;
            var eq = arg.IndexOf('=', StringComparison.Ordinal);
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 0)
            {
                option = arg[..eq];
                inline = arg[(eq + 1)..];
            }

            switch (option)
            {
                case "-h":
                case "--help":
                    io.Stderr.WriteLine(Usage);
                    return ExitOk;
                case "--name":
                    if (name is not null) return Fail(io, ExitUsage, "--name repetido.");
                    if (!TryValue(args, ref i, inline, out name)) return Fail(io, ExitUsage, "falta o valor de --name.");
                    break;
                case "--ttl":
                    if (ttlText is not null) return Fail(io, ExitUsage, "--ttl repetido.");
                    if (!TryValue(args, ref i, inline, out ttlText)) return Fail(io, ExitUsage, "falta o valor de --ttl.");
                    break;
                case "--key-stdin":
                    if (inline is not null)
                        return Fail(io, ExitUsage, "--key-stdin não recebe valor: a chave vem pelo stdin. " + KeyInArgumentMessage);
                    keyStdin = true;
                    break;
                default:
                    if (LooksLikeKeyOption(option)) return Fail(io, ExitUsage, KeyInArgumentMessage);
                    return Fail(io, ExitUsage,
                        $"argumento {(i + 1).ToString(CultureInfo.InvariantCulture)} não reconhecido (o valor não é exibido). Use --help.");
            }
        }

        // 2) Chave: variável de ambiente OU stdin, nunca as duas.
        var envKey = io.GetEnvironmentVariable(KeyVariable);
        string key;
        if (keyStdin)
        {
            if (!string.IsNullOrEmpty(envKey))
                return Fail(io, ExitUsage, $"{KeyVariable} definida e --key-stdin ao mesmo tempo: use só uma fonte para a chave.");
            if (io.Stdin is null || !io.StdinIsRedirected)
                return Fail(io, ExitUsage, "--key-stdin espera a chave por pipe (ex.: ssh <vps> \"...\" | Limiar.MintToken --key-stdin ...).");
            key = StripOneNewline(io.Stdin.ReadToEnd());
            if (key.Contains('\n', StringComparison.Ordinal) || key.Contains('\r', StringComparison.Ordinal))
                return Fail(io, ExitUsage, "o stdin tem mais de uma linha: mande só a chave.");
        }
        else if (!string.IsNullOrEmpty(envKey))
        {
            key = envKey;
        }
        else
        {
            return Fail(io, ExitUsage, $"chave ausente: defina {KeyVariable} no ambiente do comando ou use --key-stdin. Use --help.");
        }

        if (LooksPadded(key)) io.Stderr.WriteLine("Limiar.MintToken: " + PaddedKeyMessage);

        // Mesmo mínimo do servidor (JwtOptions.SigningKey): abaixo disso o JwtBearer nem sobe.
        if (Encoding.UTF8.GetByteCount(key) < JwtOptions.MinKeyBytes)
            return Fail(io, ExitError,
                $"chave com menos de {JwtOptions.MinKeyBytes.ToString(CultureInfo.InvariantCulture)} bytes: o servidor não aceita. "
                + "Confira se veio a linha JWT_KEY inteira do .env do staging.");

        // Chave que também apareceu na linha de comando já vazou para o histórico do shell.
        foreach (var arg in args)
        {
            if (arg.Contains(key, StringComparison.Ordinal)) return Fail(io, ExitUsage, KeyInArgumentMessage);
        }

        // 3) Nome e vida.
        if (name is null) return Fail(io, ExitUsage, "falta --name <nome> (o tester). Use --help.");
        if (!TesterName.IsMatch(name))
            return Fail(io, ExitUsage,
                "nome de tester inválido (o valor não é exibido): use 2 a 24 caracteres [a-z0-9-], começando por letra (ex.: --name ana).");

        var lifetime = DefaultLifetime;
        if (ttlText is not null)
        {
            var m = Lifetime.Match(ttlText);
            if (!m.Success)
                return Fail(io, ExitUsage, "--ttl inválido (o valor não é exibido): use <n>m, <n>h ou <n>d, de 1m até 30d (padrão 24h).");
            var n = int.Parse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            if (n <= 0) return Fail(io, ExitUsage, "--ttl precisa ser maior que zero.");
            lifetime = m.Groups[2].Value switch
            {
                "m" => TimeSpan.FromMinutes(n),
                "h" => TimeSpan.FromHours(n),
                _ => TimeSpan.FromDays(n),
            };
            if (lifetime > MaxLifetime)
                return Fail(io, ExitUsage, "--ttl acima do máximo de 30 dias: recusado. Um token de tester vive no máximo 30d.");
        }

        // 4) Emissão pelo emissor do servidor: iss/aud/claims/algoritmo idênticos aos do /dev/token e do auth do hub.
        var options = new JwtOptions { Key = key, AccessMinutes = (int)lifetime.TotalMinutes };
        if (io.GetEnvironmentVariable(IssuerVariable) is { Length: > 0 } issuer) options.Issuer = issuer;
        if (io.GetEnvironmentVariable(AudienceVariable) is { Length: > 0 } audience) options.Audience = audience;

        IssuedToken issued;
        try
        {
            issued = new DevTokenIssuer(Options.Create(options), io.Time).Issue(SubjectPrefix + name, name);
        }
        catch (Exception ex)
        {
            // A mensagem da biblioteca não é exibida: não há garantia de que ela não carregue material da chave.
            return Fail(io, ExitError, $"falha ao emitir o token ({ex.GetType().Name}); a mensagem original não é exibida.");
        }
        finally
        {
            options.Key = ""; // string é imutável: só solta a referência. O processo vive milissegundos.
        }

        io.Stdout.WriteLine(issued.AccessToken);
        var expires = DateTimeOffset.FromUnixTimeMilliseconds(issued.AccessExpiresAtMs);
        io.Stderr.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Token de tester emitido: sub={issued.UserId}, exp={expires:yyyy-MM-dd'T'HH:mm:ss'Z'} ({Describe(lifetime)}), iss={options.Issuer}, aud={options.Audience}."));
        io.Stderr.WriteLine("Não commite nem cole este token em issue, PR ou chat. Rotacionar o JWT_KEY do staging revoga todos os tokens.");
        return ExitOk;
    }

    private static bool TryValue(IReadOnlyList<string> args, ref int i, string? inline, out string? value)
    {
        if (inline is not null)
        {
            value = inline;
            return true;
        }
        if (i + 1 >= args.Count)
        {
            value = null;
            return false;
        }
        value = args[++i];
        return true;
    }

    /// <summary><c>--key</c>, <c>--jwt-key</c>, <c>--Jwt__Key</c>, <c>-k</c>, <c>--secret</c>…: tudo que pareça passar a chave por argumento.</summary>
    private static bool LooksLikeKeyOption(string option)
    {
        if (!option.StartsWith('-')) return false;
        var o = option.ToLowerInvariant();
        return o is "-k" || o.Contains("key", StringComparison.Ordinal) || o.Contains("secret", StringComparison.Ordinal)
            || o.Contains("password", StringComparison.Ordinal);
    }

    /// <summary>
    /// Nenhum valor válido (nome: 24 caracteres; vida: 7) chega ao mínimo da chave: um argumento, ou o valor de
    /// <c>--opção=valor</c>, desse tamanho é tratado como a chave colada na linha de comando.
    /// </summary>
    private static bool LooksLikeKeyValue(string arg)
    {
        var eq = arg.StartsWith("--", StringComparison.Ordinal) ? arg.IndexOf('=', StringComparison.Ordinal) : -1;
        return Encoding.UTF8.GetByteCount(arg.AsSpan(eq + 1)) >= JwtOptions.MinKeyBytes;
    }

    /// <summary>Espaço, aspas ou BOM nas pontas: sinal de chave copiada com sujeira, que assina diferente.</summary>
    private static bool LooksPadded(string key)
    {
        static bool Dirty(char c) => char.IsWhiteSpace(c) || c is '"' or '\'' or '\uFEFF';
        return key.Length > 0 && (Dirty(key[0]) || Dirty(key[^1]));
    }

    private static string StripOneNewline(string s)
    {
        if (s.EndsWith("\r\n", StringComparison.Ordinal)) return s[..^2];
        if (s.EndsWith('\n')) return s[..^1];
        return s;
    }

    private static string Describe(TimeSpan lifetime) =>
        lifetime.TotalDays >= 2 && lifetime.TotalDays == Math.Floor(lifetime.TotalDays)
            ? $"{lifetime.TotalDays:0} d"
            : lifetime.TotalHours >= 1 && lifetime.TotalHours == Math.Floor(lifetime.TotalHours)
                ? $"{lifetime.TotalHours:0} h"
                : $"{lifetime.TotalMinutes:0} min";

    private static int Fail(MintTokenIo io, int code, string message)
    {
        io.Stderr.WriteLine("Limiar.MintToken: " + message);
        return code;
    }
}
