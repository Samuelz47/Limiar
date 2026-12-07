using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Limiar.Server.Tests;

public sealed class EndpointTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Health_returns_200(string env)
    {
        await using var f = new ServerFactory(env);
        var res = await f.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task DevToken_is_404_in_Production()
    {
        await using var f = new ServerFactory("Production");
        var res = await f.CreateClient().PostAsJsonAsync("/dev/token", new { userId = "u1" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task DevToken_is_404_in_Staging()
    {
        await using var f = new ServerFactory("Staging");
        var res = await f.CreateClient().PostAsJsonAsync("/dev/token", new { userId = "u1" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task DevToken_is_404_in_Development_with_flag_off()
    {
        await using var f = new ServerFactory("Development", devAuth: false);
        var res = await f.CreateClient().PostAsJsonAsync("/dev/token", new { userId = "u1" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Startup_fails_when_DevAuth_is_on_outside_Development(string env)
    {
        using var f = new ServerFactory(env, devAuth: true);
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("DevAuth:Enabled", ex.ToString());
    }

    [Fact]
    public async Task DevToken_works_in_Development_and_carries_claims()
    {
        await using var f = new ServerFactory("Development", jwtKey: null); // chave vem de appsettings.Development.json
        var res = await f.CreateClient().PostAsJsonAsync("/dev/token", new { userId = "u1", displayName = "Ana" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(body.GetProperty("accessToken").GetString());
        Assert.Equal("u1", jwt.Subject);
        Assert.Equal("Ana", jwt.Claims.First(c => c.Type == "name").Value);
        Assert.Equal("HS256", jwt.Header.Alg);
        var ttl = jwt.ValidTo - DateTime.UtcNow;
        Assert.InRange(ttl.TotalMinutes, 14, 15.1);
        Assert.True(body.GetProperty("accessExpiresAtMs").GetInt64() > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task DevToken_without_body_generates_a_user()
    {
        await using var f = new ServerFactory("Development");
        var res = await f.CreateClient().PostAsync("/dev/token", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public void Startup_fails_without_jwt_key_outside_Development()
    {
        using var f = new ServerFactory("Production", jwtKey: null);
        Assert.ThrowsAny<Exception>(() => f.CreateClient());
    }

    [Fact]
    public void Startup_fails_with_short_jwt_key()
    {
        using var f = new ServerFactory("Production", jwtKey: "curta");
        Assert.ThrowsAny<Exception>(() => f.CreateClient());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curto-demais")]
    public void Startup_fails_without_a_long_player_directory_secret_outside_Development(string? secret)
    {
        using var f = new ServerFactory("Production", playerDirectorySecret: secret);
        var ex = Assert.ThrowsAny<Exception>(() => f.CreateClient());
        Assert.Contains("PlayerDirectory:Secret", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Development_reads_the_player_directory_secret_from_its_own_appsettings()
    {
        await using var f = new ServerFactory("Development", jwtKey: null, playerDirectorySecret: null);
        var res = await f.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Hub_is_mapped_and_requires_auth()
    {
        await using var f = new ServerFactory("Production");
        var res = await f.CreateClient().PostAsync("/hubs/table/negotiate?negotiateVersion=1&pv=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}
