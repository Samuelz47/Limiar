using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Server.Tests.Integration;

namespace Limiar.Server.Tests.Api;

/// <summary>M4-T11 (03 §3.7): lobby só leitura, com JWT; a contagem online confere com o TableRegistry.</summary>
public sealed class LobbyEndpointsTests
{
    private static HttpClient Client(AppHost host, string user)
    {
        var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", host.Token(user));
        return http;
    }

    [Fact]
    public async Task Requires_authentication()
    {
        await using var host = new AppHost();
        var http = host.CreateClient();
        foreach (var path in new[] { "/api/rooms", "/api/me", "/api/wallet" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Rooms_lists_the_economy_tiers_and_online_count_matches_the_registry()
    {
        await using var host = new AppHost();
        var http = Client(host, "a");

        var before = await http.GetFromJsonAsync<JsonElement>("/api/rooms");
        Assert.Equal(3, before.GetArrayLength());
        Assert.All(before.EnumerateArray(), r => Assert.Equal(0, r.GetProperty("playersOnline").GetInt32()));
        Assert.Equal(["rookie", "mid", "high"], before.EnumerateArray().Select(r => r.GetProperty("tier").GetString()));
        Assert.Equal(200, before[0].GetProperty("minBuyIn").GetInt32());

        var a = await host.ConnectAsync("a", autoPlay: false);
        Assert.True((await a.JoinAsync()).Ok);
        await host.SettleAsync();

        var after = await http.GetFromJsonAsync<JsonElement>("/api/rooms");
        foreach (var r in after.EnumerateArray())
            Assert.Equal(host.Tables.CountSeated(r.GetProperty("tier").GetString()!), r.GetProperty("playersOnline").GetInt32());
        Assert.Equal(1, after.EnumerateArray().Sum(r => r.GetProperty("playersOnline").GetInt32()));
    }

    [Fact]
    public async Task Me_and_wallet_describe_only_the_caller()
    {
        await using var host = new AppHost();
        var a = await host.ConnectAsync("a", autoPlay: false);
        Assert.True((await a.JoinAsync()).Ok);
        await host.SettleAsync();

        var me = await Client(host, "a").GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal("a", me.GetProperty("userId").GetString());
        Assert.Equal("e2e-a", me.GetProperty("displayName").GetString());
        Assert.Equal(host.Table.TableId, me.GetProperty("seatedTableId").GetString());

        var other = await Client(host, "b").GetFromJsonAsync<JsonElement>("/api/me");
        Assert.Equal(JsonValueKind.Null, other.GetProperty("seatedTableId").ValueKind);

        var wallet = await Client(host, "a").GetFromJsonAsync<JsonElement>("/api/wallet");
        Assert.True(wallet.GetProperty("inPlay").GetInt64() > 0);
        var idle = await Client(host, "b").GetFromJsonAsync<JsonElement>("/api/wallet");
        Assert.Equal(0, idle.GetProperty("inPlay").GetInt64());
    }

    /// <summary>SEC-M4L2-08, SEC-R141-03: as três rotas dividem um balde por usuário; o de um não afeta o do outro.</summary>
    [Fact]
    public async Task Lobby_routes_share_one_limit_per_user_and_answer_429_rate_limited()
    {
        await using var host = new AppHost();
        var a = Client(host, "a");
        var paths = new[] { "/api/rooms", "/api/me", "/api/wallet" };
        for (var i = 0; i < 120; i++)
            Assert.Equal(HttpStatusCode.OK, (await a.GetAsync(paths[i % 3])).StatusCode);

        foreach (var path in paths)
        {
            var res = await a.GetAsync(path);
            Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("RATE_LIMITED", body.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(HttpStatusCode.OK, (await Client(host, "b").GetAsync(path)).StatusCode);
            // Sem JWT é 401 e não consome balde (04 A4).
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.CreateClient().GetAsync(path)).StatusCode);
        }
    }
}
