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
            Assert.Equal(host.Tables.CountHumans(r.GetProperty("tier").GetString()!), r.GetProperty("playersOnline").GetInt32());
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
}
