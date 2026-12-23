using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Limiar.Contracts;
using Limiar.MintToken;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests;

/// <summary>
/// M3-T16 (P-20, D-038): <c>Limiar.MintToken</c>, token de tester para o staging. Os itens do DoD estão no nome de
/// cada teste. Toda chave é gerada aqui, em tempo de execução: nenhuma chave nem token fica no repositório.
/// </summary>
public sealed class MintTokenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------ (1) JwtBearer + hub no TestServer

    [Fact]
    public async Task DoD1_minted_token_passes_the_servers_JwtBearer_and_the_hub_accepts_it()
    {
        var key = RandomKey();
        await using var server = new ServerFactory("Staging", jwtKey: key);
        var token = MintOk(["--name", "ana"], envKey: key, time: TimeProvider.System);

        // JwtBearer (iss, aud, vida, assinatura) pelo header: o negotiate só responde 200 autenticado.
        var http = server.CreateClient();
        using (var negotiate = new HttpRequestMessage(HttpMethod.Post, "/hubs/table/negotiate?negotiateVersion=1&pv=1"))
        {
            negotiate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(negotiate)).StatusCode);
        }

        // Hub por WebSocket com ?access_token=, como o app (03 §3.1); a identidade é o sub do token.
        await using var connection = HubConnection(server, token);
        await connection.StartAsync();
        Assert.Equal(HubConnectionState.Connected, connection.State);
        var registry = server.Services.GetRequiredService<ConnectionRegistry>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!registry.TryGet("tester_ana", out _) && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(registry.TryGet("tester_ana", out _), "o hub não registrou a conexão de tester_ana");
    }

    [Fact]
    public async Task DoD1_token_minted_with_another_Jwt_Key_is_refused()
    {
        await using var server = new ServerFactory("Staging", jwtKey: RandomKey());
        var token = MintOk(["--name", "ana"], envKey: RandomKey(), time: TimeProvider.System);

        var http = server.CreateClient();
        using (var negotiate = new HttpRequestMessage(HttpMethod.Post, "/hubs/table/negotiate?negotiateVersion=1&pv=1"))
        {
            negotiate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(negotiate)).StatusCode);
        }

        await using var connection = HubConnection(server, token);
        await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync());
        Assert.NotEqual(HubConnectionState.Connected, connection.State);
    }

    [Fact]
    public async Task DoD1_expired_tester_token_is_refused_by_the_server()
    {
        var key = RandomKey();
        await using var server = new ServerFactory("Staging", jwtKey: key);
        // Emitido há 2 h com vida de 1 h: o JwtBearer (lifetime, skew de 30 s) recusa.
        var token = MintOk(["--name", "ana", "--ttl", "1h"], envKey: key, time: new FixedTime(DateTimeOffset.UtcNow.AddHours(-2)));
        using var negotiate = new HttpRequestMessage(HttpMethod.Post, "/hubs/table/negotiate?negotiateVersion=1&pv=1");
        negotiate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.CreateClient().SendAsync(negotiate)).StatusCode);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task Server_maps_no_token_issuing_route_outside_development(string environment)
    {
        // O MintToken roda fora do servidor: nenhuma rota de emissão nova (e o /dev/token segue só em Development + flag).
        await using var server = new ServerFactory(environment);
        _ = server.CreateClient();
        var routes = server.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, r => r.Contains("token", StringComparison.OrdinalIgnoreCase)
            || r.Contains("mint", StringComparison.OrdinalIgnoreCase) || r.Contains("/dev", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Self_check_the_route_scan_sees_dev_token_in_development_with_the_flag()
    {
        await using var server = new ServerFactory("Development", devAuth: true);
        _ = server.CreateClient();
        var routes = server.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.Contains(routes, r => r.Contains("/dev/token", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ (3) sub, exp explícito, 24 h padrão, máximo 30 dias

    [Fact]
    public void DoD3_default_token_is_tester_sub_with_explicit_exp_24h_and_the_servers_claims()
    {
        var key = RandomKey();
        var result = Run(["--name", "ana"], envKey: key);
        Assert.Equal(MintTokenCli.ExitOk, result.Exit);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        Assert.Equal("HS256", jwt.Header.Alg);
        Assert.Equal("tester_ana", jwt.Subject);
        Assert.Equal("ana", jwt.Claims.Single(c => c.Type == "name").Value);
        Assert.Matches("^[0-9a-f]{32}$", jwt.Claims.Single(c => c.Type == "jti").Value);
        Assert.Equal(new JwtOptions().Issuer, jwt.Issuer);
        Assert.Equal(new[] { new JwtOptions().Audience }, jwt.Audiences);
        Assert.Equal(Now.ToUnixTimeSeconds(), jwt.Payload.NotBefore);
        Assert.Equal(Now.AddHours(24).ToUnixTimeSeconds(), jwt.Payload.Expiration); // exp explícito
        Assert.Contains("sub=tester_ana", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("exp=2026-12-10T12:00:00Z", result.Stderr, StringComparison.Ordinal);

        // Mesmas claims do emissor do servidor (DevTokenIssuer), fora o jti.
        var server = new JwtSecurityTokenHandler().ReadJwtToken(
            new DevTokenIssuer(Microsoft.Extensions.Options.Options.Create(new JwtOptions { Key = key, AccessMinutes = 24 * 60 }), new FixedTime(Now))
                .Issue("tester_ana", "ana").AccessToken);
        Assert.Equal(server.Claims.Select(c => c.Type).Order(), jwt.Claims.Select(c => c.Type).Order());
        Assert.Equal(server.Header.Keys.Order(), jwt.Header.Keys.Order());
    }

    [Theory]
    [InlineData("1m", 1)]
    [InlineData("90m", 90)]
    [InlineData("12h", 12 * 60)]
    [InlineData("24h", 24 * 60)]
    [InlineData("7d", 7 * 24 * 60)]
    [InlineData("720h", 30 * 24 * 60)]
    [InlineData("30d", 30 * 24 * 60)]
    [InlineData("43200m", 30 * 24 * 60)]
    public void DoD3_lifetime_up_to_30_days_is_accepted(string ttl, int minutes)
    {
        var result = Run(["--name", "ana", "--ttl", ttl], envKey: RandomKey());
        Assert.Equal(MintTokenCli.ExitOk, result.Exit);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        Assert.Equal(Now.AddMinutes(minutes).ToUnixTimeSeconds(), jwt.Payload.Expiration);
    }

    [Theory]
    [InlineData("31d")]
    [InlineData("721h")]
    [InlineData("43201m")]
    [InlineData("999999d")]
    [InlineData("0m")]
    [InlineData("0h")]
    [InlineData("0d")]
    [InlineData("-1h")]
    [InlineData("1w")]
    [InlineData("24")]
    [InlineData("1.5h")]
    [InlineData("")]
    [InlineData(" 24h")]
    [InlineData("24h\n")]
    public void DoD3_lifetime_above_30_days_or_not_positive_is_refused(string ttl)
    {
        var key = RandomKey();
        var result = Run(["--name", "ana", $"--ttl={ttl}"], envKey: key);
        Assert.Equal(MintTokenCli.ExitUsage, result.Exit);
        Assert.Empty(result.Stdout);
        AssertKeyNotLeaked(result, key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("Ana")]
    [InlineData("1ana")]
    [InlineData("-ana")]
    [InlineData("ana_b")]
    [InlineData("ana b")]
    [InlineData("ana\n")]
    [InlineData("ana/../x")]
    [InlineData("tester_ana")]
    [InlineData("anaçé")]
    [InlineData("abcdefghijklmnopqrstuvwxy")] // 25
    public void DoD3_invalid_tester_name_is_refused(string name)
    {
        var result = Run(["--name", name], envKey: RandomKey());
        Assert.Equal(MintTokenCli.ExitUsage, result.Exit);
        Assert.Empty(result.Stdout);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("ana")]
    [InlineData("qa-01")]
    [InlineData("abcdefghijklmnopqrstuvwx")] // 24
    public void DoD3_valid_tester_names_become_tester_sub(string name)
    {
        var result = Run(["--name", name], envKey: RandomKey());
        Assert.Equal(MintTokenCli.ExitOk, result.Exit);
        Assert.Equal("tester_" + name, new JwtSecurityTokenHandler().ReadJwtToken(result.Token).Subject);
    }

    [Fact]
    public void Missing_name_is_refused()
    {
        var result = Run([], envKey: RandomKey());
        Assert.Equal(MintTokenCli.ExitUsage, result.Exit);
        Assert.Empty(result.Stdout);
    }

    [Fact]
    public void Issuer_and_audience_follow_the_server_variables()
    {
        var result = Run(["--name", "ana"], envKey: RandomKey(), env: new() { ["Jwt__Issuer"] = "outro-iss", ["Jwt__Audience"] = "outro-aud" });
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        Assert.Equal("outro-iss", jwt.Issuer);
        Assert.Equal(new[] { "outro-aud" }, jwt.Audiences);
    }

    // ------------------------------------------------------------ (2) chave só por ambiente ou stdin, nunca ecoada

    [Fact]
    public void DoD2_key_from_stdin_signs_the_same_token_as_the_environment()
    {
        var key = RandomKey();
        foreach (var stdin in new[] { key, key + "\n", key + "\r\n" })
        {
            var result = Run(["--key-stdin", "--name", "ana"], stdin: stdin);
            Assert.Equal(MintTokenCli.ExitOk, result.Exit);
            AssertSignedWith(result.Token, key);
            AssertKeyNotLeaked(result, key);
        }
    }

    [Fact]
    public void DoD2_success_prints_only_the_jwt_on_stdout_and_never_the_key()
    {
        var key = RandomKey();
        var result = Run(["--name", "ana"], envKey: key);
        Assert.Equal(MintTokenCli.ExitOk, result.Exit);
        Assert.Equal(result.Token + Environment.NewLine, result.Stdout);
        Assert.Matches("^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$", result.Token);
        AssertSignedWith(result.Token, key);
        AssertKeyNotLeaked(result, key);
    }

    public static TheoryData<string[]> KeyOnCommandLine => new()
    {
        new[] { "--key", "{K}", "--name", "ana" },
        new[] { "--key={K}", "--name", "ana" },
        new[] { "--jwt-key", "{K}", "--name", "ana" },
        new[] { "--Jwt__Key={K}", "--name", "ana" },
        new[] { "-k", "{K}", "--name", "ana" },
        new[] { "--secret", "{K}", "--name", "ana" },
        new[] { "--key-stdin={K}", "--name", "ana" },
        new[] { "{K}", "--name", "ana" },
        new[] { "--name", "ana", "{K}" },
        new[] { "--name", "{K}" },
        new[] { "--name", "ana", "--ttl", "{K}" },
        new[] { "--name={K}" },
    };

    [Theory]
    [MemberData(nameof(KeyOnCommandLine))]
    public void DoD2_key_on_the_command_line_is_refused_and_never_echoed(string[] template)
    {
        var key = RandomKey();
        var args = template.Select(a => a.Replace("{K}", key, StringComparison.Ordinal)).ToArray();

        // Sem outra fonte de chave, com a mesma chave no ambiente e com outra chave no ambiente: sempre recusa.
        foreach (var envKey in new[] { null, key, RandomKey() })
        {
            var result = Run(args, envKey: envKey);
            Assert.NotEqual(MintTokenCli.ExitOk, result.Exit);
            Assert.Empty(result.Stdout);
            AssertKeyNotLeaked(result, key);
        }
    }

    public static TheoryData<string[]> KeyTypedByMistake => new()
    {
        new[] { "{K}" },
        new[] { "{K}", "--name", "ana" },
        new[] { "--name", "ana", "{K}" },
        new[] { "/key", "{K}" },
        new[] { "{K}", "--help" },
        new[] { "--help", "{K}" },
        new[] { "-h", "--key={K}" },
        new[] { "--bogus={K}", "--help" },
        new[] { "--name={K}" },
        new[] { "--ttl", "{K}", "--name", "ana" },
    };

    [Theory] // SEC-T16-06: chave como argumento posicional ou junto do --help pede rotação
    [MemberData(nameof(KeyTypedByMistake))]
    public void Key_typed_on_the_command_line_asks_for_rotation_without_echoing_it(string[] template)
    {
        foreach (var key in new[] { RandomKey(), Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) }) // 64 e 32 bytes
        {
            var args = template.Select(a => a.Replace("{K}", key, StringComparison.Ordinal)).ToArray();
            var result = Run(args, envKey: RandomKey());
            Assert.Equal(MintTokenCli.ExitUsage, result.Exit);
            Assert.Empty(result.Stdout);
            Assert.Contains("rotacione", result.Stderr, StringComparison.Ordinal);
            AssertKeyNotLeaked(result, key);
        }
    }

    [Fact]
    public void Ordinary_bad_argument_does_not_ask_for_rotation()
    {
        var result = Run(["--name", "ana", "--bogus"], envKey: RandomKey());
        Assert.Equal(MintTokenCli.ExitUsage, result.Exit);
        Assert.DoesNotContain("rotacione", result.Stderr, StringComparison.Ordinal);
    }

    [Theory] // SEC-T16-07: espaço, aspas ou BOM na chave geram aviso; a assinatura segue com os bytes recebidos
    [InlineData("{K} ")]
    [InlineData(" {K}")]
    [InlineData("{K}\t")]
    [InlineData("\"{K}\"")]
    [InlineData("'{K}'")]
    [InlineData("\uFEFF{K}")]
    public void Padded_key_is_warned_about_without_echoing_it(string template)
    {
        var key = RandomKey();
        var padded = template.Replace("{K}", key, StringComparison.Ordinal);
        foreach (var result in new[]
        {
            Run(["--key-stdin", "--name", "ana"], stdin: padded + "\n"),
            Run(["--name", "ana"], envKey: padded),
        })
        {
            Assert.Equal(MintTokenCli.ExitOk, result.Exit);
            Assert.Contains("espaço, aspas ou BOM", result.Stderr, StringComparison.Ordinal);
            AssertKeyNotLeaked(result, key);
            AssertSignedWith(result.Token, padded);
        }
    }

    [Fact]
    public void Clean_key_gets_no_padding_warning()
    {
        var key = RandomKey();
        var result = Run(["--key-stdin", "--name", "ana"], stdin: key + "\r\n");
        Assert.DoesNotContain("BOM", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void DoD2_short_key_is_refused_with_the_servers_minimum_and_not_echoed()
    {
        var shortKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16))[..(JwtOptions.MinKeyBytes - 1)]; // 31 bytes
        var result = Run(["--name", "ana"], envKey: shortKey);
        Assert.Equal(MintTokenCli.ExitError, result.Exit);
        Assert.Empty(result.Stdout);
        AssertKeyNotLeaked(result, shortKey);

        var exact = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)); // 32 bytes: o mínimo do servidor
        Assert.Equal(MintTokenCli.ExitOk, Run(["--name", "ana"], envKey: exact).Exit);
    }

    [Fact]
    public void DoD2_key_source_errors_never_echo_the_key()
    {
        var key = RandomKey();
        var cases = new (string[] Args, string? Env, string? Stdin, bool Redirected)[]
        {
            (["--name", "ana"], null, null, false),                    // sem chave
            (["--key-stdin", "--name", "ana"], key, key, true),         // duas fontes
            (["--key-stdin", "--name", "ana"], null, key, false),       // stdin é terminal, não pipe
            (["--key-stdin", "--name", "ana"], null, key + "\n" + key, true), // mais de uma linha
            (["--key-stdin", "--name", "ana"], null, "", true),         // stdin vazio
            (["--name", "Ana"], key, null, false),                      // nome inválido com chave válida
            (["--name", "ana", "--ttl", "31d"], key, null, false),      // vida acima do máximo
            (["--name", "ana", "--bogus"], key, null, false),           // argumento desconhecido
        };
        foreach (var (args, env, stdin, redirected) in cases)
        {
            var result = Run(args, envKey: env, stdin: stdin, stdinRedirected: redirected);
            Assert.NotEqual(MintTokenCli.ExitOk, result.Exit);
            Assert.Empty(result.Stdout);
            AssertKeyNotLeaked(result, key);
        }
    }

    [Fact]
    public void Help_goes_to_stderr_and_stdout_stays_empty()
    {
        var result = Run(["--help"]);
        Assert.Equal(MintTokenCli.ExitOk, result.Exit);
        Assert.Empty(result.Stdout);
        Assert.Contains("--key-stdin", result.Stderr, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ (4) nada no repositório carrega token nem chave

    [Fact]
    public void DoD4_repository_carries_no_jwt_and_no_staging_key()
    {
        var root = RepoRoot();
        var jwtLike = new Regex(@"eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant);
        Assert.Matches(jwtLike, MintOk(["--name", "ana"], envKey: RandomKey(), time: TimeProvider.System)); // o detector pega um token real
        var skipDirs = new HashSet<string>(StringComparer.Ordinal)
        {
            ".git", ".claude", "bin", "obj", "node_modules", ".dart_tool", "build", "coverage", "TestResults", "sim", ".idea", ".vs",
        };
        var offenders = new List<string>();
        var scanned = 0;
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (!skipDirs.Contains(Path.GetFileName(sub))) pending.Push(sub);
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var info = new FileInfo(file);
                if (info.Length > 4 * 1024 * 1024 || Path.GetFileName(file) == ".env") continue;
                var bytes = File.ReadAllBytes(file);
                if (Array.IndexOf(bytes, (byte)0) >= 0) continue; // binário
                scanned++;
                if (jwtLike.IsMatch(Encoding.UTF8.GetString(bytes))) offenders.Add(Path.GetRelativePath(root, file));
            }
        }
        Assert.True(scanned > 100, $"varredura leu só {scanned} arquivos de {root}");
        Assert.True(offenders.Count == 0, "JWT no repositório: " + string.Join(", ", offenders));

        // O modelo de .env não traz a chave e o .env real nunca é versionado.
        var example = File.ReadAllLines(Path.Combine(root, "infra", ".env.example"));
        Assert.Contains("JWT_KEY=", example);
        Assert.Contains(".env", File.ReadAllLines(Path.Combine(root, "infra", ".gitignore")).Select(l => l.Trim()));
    }

    // ------------------------------------------------------------ apoio

    private sealed record Result(int Exit, string Stdout, string Stderr)
    {
        public string Token => Stdout.Trim();
    }

    private static Result Run(
        string[] args,
        string? envKey = null,
        string? stdin = null,
        bool? stdinRedirected = null,
        TimeProvider? time = null,
        Dictionary<string, string>? env = null)
    {
        var variables = new Dictionary<string, string>(env ?? [], StringComparer.Ordinal);
        if (envKey is not null) variables[MintTokenCli.KeyVariable] = envKey;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var io = new MintTokenIo(
            name => variables.TryGetValue(name, out var v) ? v : null,
            stdin is null ? null : new StringReader(stdin),
            stdinRedirected ?? stdin is not null,
            stdout,
            stderr,
            time ?? new FixedTime(Now));
        var exit = MintTokenCli.Run(args, io);
        return new Result(exit, stdout.ToString(), stderr.ToString());
    }

    private static string MintOk(string[] args, string envKey, TimeProvider time)
    {
        var result = Run(args, envKey: envKey, time: time);
        Assert.True(result.Exit == MintTokenCli.ExitOk, result.Stderr);
        return result.Token;
    }

    /// <summary>A chave não aparece em stdout, stderr nem no corpo decodificado do token.</summary>
    private static void AssertKeyNotLeaked(Result result, string key)
    {
        Assert.DoesNotContain(key, result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(key, result.Stderr, StringComparison.Ordinal);
        if (result.Exit != MintTokenCli.ExitOk) return;
        var parts = result.Token.Split('.');
        foreach (var part in parts.Take(2))
            Assert.DoesNotContain(key, Encoding.UTF8.GetString(Base64UrlDecode(part)), StringComparison.Ordinal);
    }

    private static void AssertSignedWith(string token, string key)
    {
        var parts = token.Split('.');
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"));
        Assert.True(CryptographicOperations.FixedTimeEquals(expected, Base64UrlDecode(parts[2])), "assinatura não confere com a chave");
    }

    private static byte[] Base64UrlDecode(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b.PadRight(b.Length + ((4 - (b.Length % 4)) % 4), '='));
    }

    /// <summary>Como o <c>openssl rand -base64 48</c> do <c>infra/README.md</c>: 64 caracteres.</summary>
    private static string RandomKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    private static HubConnection HubConnection(ServerFactory server, string token)
    {
        var testServer = server.Server;
        var url = new Uri(testServer.BaseAddress, $"{TableHub.Path}?access_token={token}&pv=1");
        return new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = async (ctx, ct) => await testServer.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct);
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options)
            .Build();
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(dir.FullName, "infra")))
                return dir.FullName;
        }
        throw new InvalidOperationException("raiz do repositório (AGENTS.md) não encontrada");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
