using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Tests.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Server.Tests.Api;

/// <summary>Um PostgreSQL 17 descartável por classe, com as migrações do <c>Limiar.Persistence</c> aplicadas.</summary>
public sealed class AuthDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").WithDatabase(Database).Build();
    private const string Database = "auth";

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>O mesmo banco com o papel da api: para subir o <c>Program</c> em <c>Production</c> (P-97).</summary>
    public string AppConnectionString => AppRole.ConnectionString(ConnectionString);

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = LimiarDbContext.CreateDataSource(ConnectionString);
        await using var db = new LimiarDbContext(LimiarDbContext.BuildOptions(DataSource));
        await db.Database.MigrateAsync();
        await AppRole.CreateAsync(_container, Database);
    }

    public async Task DisposeAsync()
    {
        if (DataSource is not null) await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }

    public async Task<long> LongAsync(string sql)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }
}

/// <summary>
/// App de teste com o banco real e o IP remoto escolhido por pedido (cabeçalho <see cref="IpHeader"/>, lido por um
/// middleware que roda antes do pipeline do <c>Program</c>; o TestServer não tem IP de conexão).
/// </summary>
internal sealed class AuthApp(string connectionString, string environment = "Staging", int? requestsPerMinute = null)
    : WebApplicationFactory<Program>
{
    public const string IpHeader = "X-Test-Remote-Ip";
    public const string JwtKey = "auth-test-key-auth-test-key-auth-test-key-01";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
        builder.UseSetting("ConnectionStrings:Limiar", connectionString);
        builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
        if (requestsPerMinute is { } rpm) builder.UseSetting("Auth:RequestsPerMinutePerIp", rpm.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureTestServices(s => s.AddSingleton<IStartupFilter>(new RemoteIpFromHeader()));
    }

    private sealed class RemoteIpFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, nextMiddleware) =>
            {
                if (ctx.Request.Headers.TryGetValue(IpHeader, out var ip)) ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                return nextMiddleware(ctx);
            });
            next(app);
        };
    }
}

/// <summary>
/// M4-T3 pela API (03 §3.7, 04 A4, 02 §7): <c>/api/auth/guest</c>, <c>/refresh</c> com rotação e detecção de reuso,
/// <c>link</c> = 501, limites por IP e corpo estrito. Os IPs são únicos por teste (TEST-NET e documentação).
/// </summary>
public sealed class AuthEndpointsTests(AuthDatabase db) : IClassFixture<AuthDatabase>
{
    private static int _ipCounter;

    private static string NewIp()
    {
        var n = Interlocked.Increment(ref _ipCounter);
        return $"198.51.{n / 250}.{(n % 250) + 1}";
    }

    private static string NewDevice() => "dev-" + Guid.NewGuid().ToString("N");

    private static async Task<HttpResponseMessage> Post(HttpClient http, string path, object body, string ip, string? bearer = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        req.Headers.Add(AuthApp.IpHeader, ip);
        if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await http.SendAsync(req);
    }

    private static Task<HttpResponseMessage> Guest(HttpClient http, string device, string ip) =>
        Post(http, "/api/auth/guest", new { deviceId = device, platform = "android", appVersion = "1.0.0" }, ip);

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string> ErrorCode(HttpResponseMessage res) =>
        (await Json(res)).GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task Guest_returns_the_contract_fields_and_a_working_access_token()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var res = await Guest(http, NewDevice(), NewIp());
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl?.NoStore, "resposta com tokens precisa de Cache-Control: no-store");

        var body = await Json(res);
        Assert.Equal(["userId", "accessToken", "accessExpiresAt", "refreshToken"], body.EnumerateObject().Select(p => p.Name));
        var userId = body.GetProperty("userId").GetString()!;
        Assert.True(Guid.TryParse(userId, out _));
        Assert.Equal(43, body.GetProperty("refreshToken").GetString()!.Length); // 32 bytes em base64url

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(body.GetProperty("accessToken").GetString());
        Assert.Equal(userId, jwt.Subject);
        Assert.Matches("^[A-Z][a-z]+_[A-Z][a-z]+_[0-9]{3}$", jwt.Claims.First(c => c.Type == "name").Value);
        Assert.Matches("^[0-9a-f]{64}$", jwt.Claims.First(c => c.Type == "device_hash").Value);
        Assert.InRange((jwt.ValidTo - jwt.ValidFrom).TotalMinutes, 14.9, 15.1);
        Assert.Equal(new DateTimeOffset(jwt.ValidTo).ToUnixTimeMilliseconds() / 1000, body.GetProperty("accessExpiresAt").GetInt64() / 1000);

        // O JwtBearer do hub aceita o token (negotiate só responde 200 autenticado).
        using var negotiate = new HttpRequestMessage(HttpMethod.Post, "/hubs/table/negotiate?negotiateVersion=1&pv=1");
        negotiate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(negotiate)).StatusCode);
    }

    [Fact]
    public async Task DoD_signup_bonus_once_per_device_hash()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var device = NewDevice();

        var first = (await Json(await Guest(http, device, NewIp()))).GetProperty("userId").GetString();
        var second = (await Json(await Guest(http, device, NewIp()))).GetProperty("userId").GetString();
        var other = (await Json(await Guest(http, NewDevice(), NewIp()))).GetProperty("userId").GetString();

        Assert.NotEqual(first, second);
        Assert.Equal(2_000, await db.LongAsync($"SELECT balance FROM wallets WHERE user_id = '{first}'"));
        Assert.Equal(0, await db.LongAsync($"SELECT balance FROM wallets WHERE user_id = '{second}'"));
        Assert.Equal(2_000, await db.LongAsync($"SELECT balance FROM wallets WHERE user_id = '{other}'"));
        Assert.Equal(1, await db.LongAsync($"SELECT count(*) FROM chip_ledger WHERE user_id IN ('{first}', '{second}') AND reason = 'signup_grant'"));
        // O deviceId nunca vai ao banco em claro.
        Assert.Equal(0, await db.LongAsync($"SELECT count(*) FROM users WHERE position(convert_to('{device}', 'UTF8') in device_hash) > 0"));
    }

    [Fact]
    public async Task DoD_at_most_three_guests_per_ip_in_24h()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await Guest(http, NewDevice(), ip)).StatusCode);

        var fourth = await Guest(http, NewDevice(), ip);
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.Equal("GUEST_LIMIT", await ErrorCode(fourth));
        Assert.Equal(HttpStatusCode.OK, (await Guest(http, NewDevice(), NewIp())).StatusCode);
    }

    [Fact]
    public async Task Ipv6_guests_count_per_64_prefix()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var prefix = $"2001:db8:{Interlocked.Increment(ref _ipCounter):x}:1";
        for (var i = 1; i <= 3; i++) Assert.Equal(HttpStatusCode.OK, (await Guest(http, NewDevice(), $"{prefix}::{i}")).StatusCode);
        // Trocar de endereço dentro do mesmo /64 não fura o limite.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Guest(http, NewDevice(), $"{prefix}::99")).StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_and_the_new_access_token_keeps_the_identity()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        var guest = await Json(await Guest(http, NewDevice(), ip));
        var r0 = guest.GetProperty("refreshToken").GetString()!;

        var res = await Post(http, "/api/auth/refresh", new { refreshToken = r0 }, ip);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var rotated = await Json(res);
        Assert.Equal(guest.GetProperty("userId").GetString(), rotated.GetProperty("userId").GetString());
        Assert.NotEqual(r0, rotated.GetProperty("refreshToken").GetString());
        var a0 = new JwtSecurityTokenHandler().ReadJwtToken(guest.GetProperty("accessToken").GetString());
        var a1 = new JwtSecurityTokenHandler().ReadJwtToken(rotated.GetProperty("accessToken").GetString());
        Assert.Equal(a0.Subject, a1.Subject);
        Assert.Equal(a0.Claims.First(c => c.Type == "name").Value, a1.Claims.First(c => c.Type == "name").Value);
        Assert.Equal(a0.Claims.First(c => c.Type == "device_hash").Value, a1.Claims.First(c => c.Type == "device_hash").Value);
    }

    [Fact]
    public async Task DoD_reusing_a_revoked_refresh_revokes_all_tokens()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        var guest = await Json(await Guest(http, NewDevice(), ip));
        var userId = guest.GetProperty("userId").GetString();
        var r0 = guest.GetProperty("refreshToken").GetString()!;
        var r1 = (await Json(await Post(http, "/api/auth/refresh", new { refreshToken = r0 }, ip))).GetProperty("refreshToken").GetString()!;
        // O dono usa o sucessor: a repetição do r0 sai da janela da D-053 (sucessor já usado).
        var r2 = (await Json(await Post(http, "/api/auth/refresh", new { refreshToken = r1 }, ip))).GetProperty("refreshToken").GetString()!;

        // Reuso do r0 (já revogado pela rotação): 401 e a família inteira cai.
        var reuse = await Post(http, "/api/auth/refresh", new { refreshToken = r0 }, ip);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal("INVALID_REFRESH", await ErrorCode(reuse));
        Assert.Equal(0, await db.LongAsync($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{userId}' AND revoked_at IS NULL"));

        // O r2, que era o vigente, também não serve mais.
        var after = await Post(http, "/api/auth/refresh", new { refreshToken = r2 }, ip);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    /// <summary>
    /// D-053 (04 A4), M4-T25: a resposta da rotação se perdeu e o app repete com o mesmo refresh em ≤ 60 s, com o sucessor
    /// intocado → 200 com um par novo; o sucessor perdido deixa de valer e a família fica com um refresh só. Passados os
    /// 60 s, a mesma repetição revoga todos.
    /// </summary>
    [Fact]
    public async Task DoD_repeating_the_rotation_within_60_s_returns_a_new_pair_and_after_that_revokes_all()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        var guest = await Json(await Guest(http, NewDevice(), ip));
        var userId = guest.GetProperty("userId").GetString();
        var r0 = guest.GetProperty("refreshToken").GetString()!;
        var lost = (await Json(await Post(http, "/api/auth/refresh", new { refreshToken = r0 }, ip))).GetProperty("refreshToken").GetString()!;

        var again = await Post(http, "/api/auth/refresh", new { refreshToken = r0 }, ip);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var pair = await Json(again);
        Assert.Equal(userId, pair.GetProperty("userId").GetString());
        Assert.False(string.IsNullOrEmpty(pair.GetProperty("accessToken").GetString()));
        var r1 = pair.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(lost, r1);
        Assert.Equal(1, await db.LongAsync($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{userId}' AND revoked_at IS NULL"));

        // Fora da janela (rotação original há mais de 60 s): a repetição é reuso e derruba a família.
        await db.LongAsync($"WITH u AS (UPDATE refresh_tokens SET revoked_at = now() - interval '61 seconds' WHERE user_id = '{userId}' AND revoked_reason = 'rotated' RETURNING 1) SELECT count(*) FROM u");
        var late = await Post(http, "/api/auth/refresh", new { refreshToken = r0 }, ip);
        Assert.Equal(HttpStatusCode.Unauthorized, late.StatusCode);
        Assert.Equal(0, await db.LongAsync($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{userId}' AND revoked_at IS NULL"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(http, "/api/auth/refresh", new { refreshToken = r1 }, ip)).StatusCode);
    }

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")] // 32 bytes zerados: formato certo, desconhecido
    [InlineData("curto")]
    [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!")]
    public async Task Unknown_or_malformed_refresh_is_401(string token)
    {
        await using var app = new AuthApp(db.ConnectionString);
        var res = await Post(app.CreateClient(), "/api/auth/refresh", new { refreshToken = token }, NewIp());
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("INVALID_REFRESH", await ErrorCode(res));
    }

    [Fact]
    public async Task Banned_account_refresh_is_403()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        var guest = await Json(await Guest(http, NewDevice(), ip));
        await using (var cmd = db.DataSource.CreateCommand($"UPDATE users SET status = 'banned' WHERE id = '{guest.GetProperty("userId").GetString()}'"))
            await cmd.ExecuteNonQueryAsync();

        var res = await Post(http, "/api/auth/refresh", new { refreshToken = guest.GetProperty("refreshToken").GetString() }, ip);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("ACCOUNT_BANNED", await ErrorCode(res));
    }

    [Theory]
    [InlineData("google")]
    [InlineData("apple")]
    public async Task Link_is_501_for_a_signed_in_user_and_401_without_token(string provider)
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        var token = (await Json(await Guest(http, NewDevice(), ip))).GetProperty("accessToken").GetString();

        var res = await Post(http, $"/api/auth/link/{provider}", new { }, ip, token);
        Assert.Equal(HttpStatusCode.NotImplemented, res.StatusCode);
        Assert.Equal("NOT_IMPLEMENTED", await ErrorCode(res));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(http, $"/api/auth/link/{provider}", new { }, ip)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(http, "/api/auth/link/outro", new { }, ip, token)).StatusCode);
    }

    public static TheoryData<string> BadGuestBodies => new()
    {
        """{"deviceId":"dev-12345678","platform":"android","appVersion":"1.0.0","balance":999999}""", // campo extra
        """{"deviceId":"dev-12345678","platform":"web","appVersion":"1.0.0"}""",
        """{"deviceId":"curto","platform":"android","appVersion":"1.0.0"}""",
        """{"deviceId":"dev 12345678","platform":"android","appVersion":"1.0.0"}""", // espaço
        """{"deviceId":"dev-12345678","platform":"ios"}""", // faltando
        """{"deviceId":null,"platform":"ios","appVersion":"1.0.0"}""",
        """{"deviceId":12345678,"platform":"ios","appVersion":"1.0.0"}""",
        """{"deviceId":"dev-12345678","platform":"ios","appVersion":"1.0.0\n"}""",
        "não é json",
    };

    [Theory]
    [MemberData(nameof(BadGuestBodies))]
    public async Task Malformed_guest_body_is_400_and_creates_nothing(string body)
    {
        await using var app = new AuthApp(db.ConnectionString);
        var before = await db.LongAsync("SELECT count(*) FROM users");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/guest") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add(AuthApp.IpHeader, NewIp());
        var res = await app.CreateClient().SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("INVALID_REQUEST", await ErrorCode(res));
        Assert.Equal(before, await db.LongAsync("SELECT count(*) FROM users"));
    }

    [Fact]
    public async Task Oversized_body_is_400()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var res = await Post(app.CreateClient(), "/api/auth/guest",
            new { deviceId = NewDevice(), platform = "android", appVersion = "1.0.0", pad = new string('x', 2_000) }, NewIp());
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Auth_routes_are_rate_limited_per_ip()
    {
        await using var app = new AuthApp(db.ConnectionString);
        var http = app.CreateClient();
        var ip = NewIp();
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Post(http, "/api/auth/refresh", new { refreshToken = "x" }, ip)).StatusCode);

        var limited = await Post(http, "/api/auth/refresh", new { refreshToken = "x" }, ip);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("RATE_LIMITED", await ErrorCode(limited));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Guest(http, NewDevice(), ip)).StatusCode); // vale para o grupo todo
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(http, "/api/auth/refresh", new { refreshToken = "x" }, NewIp())).StatusCode);
    }

    [Fact]
    public async Task Production_with_database_and_pepper_serves_guest_auth()
    {
        await using var app = new AuthApp(db.AppConnectionString, environment: "Production");
        Assert.Equal(HttpStatusCode.OK, (await Guest(app.CreateClient(), NewDevice(), NewIp())).StatusCode);
    }
}

/// <summary>Configuração do auth guest e a validação endurecida do JWT (SEC-T16-01, P-25). Nenhum precisa de banco.</summary>
public sealed class AuthConfigurationTests
{
    private const string Key = "test-key-test-key-test-key-test-key-1234"; // a do ServerFactory

    private static string Sign(string sub, DateTime? notBefore, DateTime? expires, string key = Key)
    {
        var token = new JwtSecurityToken("limiar", "limiar-app", [new Claim("sub", sub), new Claim("name", "x")],
            notBefore: notBefore, expires: expires,
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<HttpStatusCode> Negotiate(ServerFactory server, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/hubs/table/negotiate?negotiateVersion=1&pv=1");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await server.CreateClient().SendAsync(req)).StatusCode;
    }

    [Fact]
    public async Task Token_living_more_than_30_days_is_refused_even_with_the_right_key()
    {
        await using var server = new ServerFactory("Production");
        var now = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.Unauthorized, await Negotiate(server, Sign("u1", now.AddMinutes(-1), now.AddDays(31))));
        Assert.Equal(HttpStatusCode.Unauthorized, await Negotiate(server, Sign("u1", now.AddDays(-400), now.AddDays(1))));
        Assert.Equal(HttpStatusCode.OK, await Negotiate(server, Sign("u1", now.AddMinutes(-1), now.AddDays(29))));
    }

    [Fact]
    public async Task Token_without_nbf_or_exp_is_refused()
    {
        await using var server = new ServerFactory("Production");
        var now = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.Unauthorized, await Negotiate(server, Sign("u1", null, now.AddMinutes(15))));
        Assert.Equal(HttpStatusCode.Unauthorized, await Negotiate(server, Sign("u1", now.AddMinutes(-1), null)));
    }

    [Fact]
    public async Task Not_yet_valid_and_expired_tokens_are_still_refused()
    {
        await using var server = new ServerFactory("Production");
        var now = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.Unauthorized, await Negotiate(server, Sign("u1", now.AddMinutes(5), now.AddMinutes(20))));
        Assert.Equal(HttpStatusCode.Unauthorized, await Negotiate(server, Sign("u1", now.AddMinutes(-20), now.AddMinutes(-5))));
    }

    [Theory]
    [InlineData("Production", null, HttpStatusCode.Unauthorized)]
    [InlineData("Staging", false, HttpStatusCode.Unauthorized)]
    [InlineData("Staging", true, HttpStatusCode.OK)]
    [InlineData("Development", true, HttpStatusCode.OK)]
    public async Task Tester_subject_only_passes_with_the_flag(string environment, bool? flag, HttpStatusCode expected)
    {
        await using var server = new ServerFactory(environment, testerTokens: flag);
        var now = DateTime.UtcNow;
        Assert.Equal(expected, await Negotiate(server, Sign("tester_ana", now.AddMinutes(-1), now.AddHours(24))));
        // Sub comum não é afetado pela flag.
        Assert.Equal(HttpStatusCode.OK, await Negotiate(server, Sign("u-comum", now.AddMinutes(-1), now.AddMinutes(15))));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Testing")]
    public void Startup_fails_when_tester_flag_is_on_outside_staging_and_development(string environment)
    {
        using var f = new ServerFactory(environment, testerTokens: true);
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("Auth:TesterTokens:Enabled", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Production_requires_the_connection_string()
    {
        using var f = new ServerFactory("Production", connectionString: ServerFactory.NoConnectionString);
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("ConnectionStrings:Limiar", ex.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curto-demais")]
    public void Database_without_a_long_pepper_fails_startup(string? pepper)
    {
        using var f = new ServerFactory("Staging", connectionString: "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x", devicePepper: pepper);
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("Auth:DevicePepper", ex.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Development")]
    public async Task Without_database_auth_routes_do_not_exist_outside_production(string environment)
    {
        await using var server = new ServerFactory(environment);
        var http = server.CreateClient();
        var res = await http.PostAsJsonAsync("/api/auth/guest", new { deviceId = "dev-12345678", platform = "ios", appVersion = "1.0.0" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public void Generated_display_names_fit_the_column()
    {
        foreach (var adj in Limiar.Server.Auth.DisplayNames.AllAdjectives)
        foreach (var animal in Limiar.Server.Auth.DisplayNames.AllAnimals)
            Assert.True($"{adj}_{animal}_999".Length <= Limiar.Server.Auth.DisplayNames.MaxLength, $"{adj}_{animal}");
        for (var i = 0; i < 200; i++)
            Assert.Matches("^[A-Z][a-z]+_[A-Z][a-z]+_[1-9][0-9]{2}$", Limiar.Server.Auth.DisplayNames.Generate());
    }

    [Theory]
    [InlineData("203.0.113.7", "v4:203.0.113.7", "v4:203.0.113")]
    [InlineData("::ffff:203.0.113.7", "v4:203.0.113.7", "v4:203.0.113")]
    [InlineData("2001:db8:1:2::5", "v6:20010db800010002", "v6:20010db800010002")]
    public void Ip_keys_use_the_address_for_ipv4_and_the_64_for_ipv6(string ip, string key, string network)
    {
        var (k, n) = Limiar.Server.Auth.GuestAuthService.IpKeys(IPAddress.Parse(ip));
        Assert.Equal(key, k);
        Assert.Equal(network, n);
        Assert.Equal(("unknown", (string?)null), Limiar.Server.Auth.GuestAuthService.IpKeys(null));
    }
}
