using System.Net;
using System.Text.Json;
using Limiar.Server.Hubs;
using Limiar.Server.Tests.Hubs;

namespace Limiar.Server.Tests.Security;

/// <summary>04 A6 item 7 (SEC-T12-02): o hub só aceita WebSocket, independente do Caddy.</summary>
public sealed class WebSocketOnlyTransportTests
{
    [Fact]
    public async Task Negotiate_offers_only_WebSockets()
    {
        await using var host = await HubTestHost.StartAsync();
        var res = await host.Server.CreateClient().PostAsync(
            $"{TableHub.Path}/negotiate?negotiateVersion=1&pv=1&access_token={host.Token("u1")}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var transports = doc.RootElement.GetProperty("availableTransports").EnumerateArray()
            .Select(t => t.GetProperty("transport").GetString()!).ToArray();
        Assert.Equal(["WebSockets"], transports);
    }

    [Fact]
    public async Task LongPolling_request_is_refused()
    {
        await using var host = await HubTestHost.StartAsync();
        var client = host.Server.CreateClient();
        var neg = await client.PostAsync(
            $"{TableHub.Path}/negotiate?negotiateVersion=1&pv=1&access_token={host.Token("u1")}", null);
        using var doc = JsonDocument.Parse(await neg.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("connectionToken").GetString();
        var res = await client.GetAsync($"{TableHub.Path}?id={id}&access_token={host.Token("u1")}");
        Assert.NotEqual(HttpStatusCode.OK, res.StatusCode);
    }
}
