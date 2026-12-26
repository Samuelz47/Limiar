using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Server.Tests.Hubs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Api;

/// <summary>App com o banco real e o relógio do servidor controlado pelo teste.</summary>
internal sealed class RewardsApp(string connectionString, TimeProvider time) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Staging");
        builder.UseSetting("Jwt:Key", AuthApp.JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
        builder.UseSetting("ConnectionStrings:Limiar", connectionString);
        builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
        builder.ConfigureServices(s =>
        {
            s.Remove(s.Single(d => d.ServiceType == typeof(TimeProvider)));
            s.AddSingleton(time);
        });
    }
}

/// <summary>M4-T5 pela API (03 §3.7, 02 §3.2): status, resgate, 409 e virada do dia com relógio fake.</summary>
public sealed class RewardsEndpointsTests(AuthDatabase db) : IClassFixture<AuthDatabase>
{
    private static async Task<(HttpClient Http, string Refresh)> LoginAsync(RewardsApp app)
    {
        var http = app.CreateClient();
        var res = await http.PostAsJsonAsync("/api/auth/guest",
            new { deviceId = "dev-" + Guid.NewGuid().ToString("N"), platform = "android", appVersion = "1.0.0" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return (http, body.GetProperty("refreshToken").GetString()!);
    }

    [Fact]
    public async Task Requires_authentication()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        await using var app = new RewardsApp(db.ConnectionString, clock);
        var http = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/rewards/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/api/rewards/daily-login/claim", null)).StatusCode);
    }

    /// <summary>SEC-M4L-06: o crédito vai à conta pelo uuid, não pelo texto do <c>sub</c>; outro formato não perde ficha.</summary>
    [Fact]
    public async Task SEC_M4L_06_the_daily_credit_reaches_the_account_whatever_the_format_of_the_sub()
    {
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, _) = await LoginAsync(app);
        var id = (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("userId").GetString()!;
        var jwt = Microsoft.Extensions.Options.Options.Create(new Limiar.Server.Auth.JwtOptions { Key = AuthApp.JwtKey });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            new Limiar.Server.Auth.DevTokenIssuer(jwt, TimeProvider.System).Issue(Guid.Parse(id).ToString("B").ToUpperInvariant(), "x").AccessToken);

        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/api/rewards/daily-login/claim", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsync("/api/rewards/daily-login/claim", null)).StatusCode);
        Assert.Equal(2_200, await db.LongAsync($"SELECT balance FROM wallets WHERE user_id = '{id}'"));
        Assert.Equal(2_200, await db.LongAsync($"SELECT sum(delta) FROM chip_ledger WHERE user_id = '{id}'"));
    }

    [Fact]
    public async Task Claim_streak_409_and_midnight_rollover_follow_the_server_clock()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 10, 23, 59, 59, TimeSpan.Zero));
        await using var app = new RewardsApp(db.ConnectionString, clock);
        var (http, refresh) = await LoginAsync(app);

        var s0 = await http.GetFromJsonAsync<JsonElement>("/api/rewards/status");
        Assert.False(s0.GetProperty("dailyLogin").GetProperty("claimedToday").GetBoolean());
        Assert.Equal(1, s0.GetProperty("dailyLogin").GetProperty("streakDay").GetInt32());
        Assert.Equal(200, s0.GetProperty("dailyLogin").GetProperty("nextAmount").GetInt32());
        Assert.Equal("2026-12-11T00:00:00Z", s0.GetProperty("nextResetUtc").GetString());
        Assert.Equal(2_000, s0.GetProperty("balance").GetInt64());
        Assert.Equal(3, s0.GetProperty("ads").GetProperty("max").GetInt32());

        var c1 = await http.PostAsync("/api/rewards/daily-login/claim", null);
        Assert.Equal(HttpStatusCode.OK, c1.StatusCode);
        var b1 = await c1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((200, 1, 2_200), (b1.GetProperty("amount").GetInt32(), b1.GetProperty("streakDay").GetInt32(), b1.GetProperty("balance").GetInt32()));

        var dup = await http.PostAsync("/api/rewards/daily-login/claim", null);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("ALREADY_CLAIMED", (await dup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetProperty("code").GetString());

        var s1 = await http.GetFromJsonAsync<JsonElement>("/api/rewards/status");
        Assert.True(s1.GetProperty("dailyLogin").GetProperty("claimedToday").GetBoolean());
        Assert.Equal(250, s1.GetProperty("dailyLogin").GetProperty("nextAmount").GetInt32());

        clock.Advance(TimeSpan.FromSeconds(2)); // 00:00:01Z do dia seguinte
        var c2 = await http.PostAsync("/api/rewards/daily-login/claim", null);
        var b2 = await c2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((250, 2, 2_450), (b2.GetProperty("amount").GetInt32(), b2.GetProperty("streakDay").GetInt32(), b2.GetProperty("balance").GetInt32()));

        clock.Advance(TimeSpan.FromDays(2)); // pulou um dia: volta ao dia 1 (o JWT de 15 min venceu: renova pelo refresh)
        var renewed = await (await http.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = refresh })).Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.GetProperty("accessToken").GetString());
        var b3 = await (await http.PostAsync("/api/rewards/daily-login/claim", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((200, 1), (b3.GetProperty("amount").GetInt32(), b3.GetProperty("streakDay").GetInt32()));
    }
}
