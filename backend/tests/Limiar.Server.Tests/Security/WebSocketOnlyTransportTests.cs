using System.Net;
using System.Text.Json;
using Limiar.Server.Hubs;
using Limiar.Server.Tests.Hubs;
using Microsoft.Extensions.DependencyInjection;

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

    // ---- SEC-T8-05: o resto das rotas do transporte ----

    private static async Task<string> NegotiateAsync(HubTestHost host, string user, string version = "negotiateVersion=1")
    {
        var res = await host.Server.CreateClient().PostAsync($"{TableHub.Path}/negotiate?{version}&pv=1&access_token={host.Token(user)}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(["WebSockets"], doc.RootElement.GetProperty("availableTransports").EnumerateArray()
            .Select(t => t.GetProperty("transport").GetString()!).ToArray());
        return doc.RootElement.GetProperty(version.EndsWith('1') ? "connectionToken" : "connectionId").GetString()!;
    }

    [Fact]
    public async Task SEC_T8_05_ServerSentEvents_request_is_404()
    {
        await using var host = await HubTestHost.StartAsync();
        var id = await NegotiateAsync(host, "u1");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{TableHub.Path}?id={id}&access_token={host.Token("u1")}");
        req.Headers.Accept.ParseAdd("text/event-stream");
        Assert.Equal(HttpStatusCode.NotFound, (await host.Server.CreateClient().SendAsync(req)).StatusCode);
    }

    /// <summary>O negotiate antigo (sem <c>connectionToken</c>) também só oferece WebSocket, e o GET com o id dele não abre nada.</summary>
    [Fact]
    public async Task SEC_T8_05_negotiateVersion_0_offers_only_WebSockets_and_its_id_opens_no_fallback()
    {
        await using var host = await HubTestHost.StartAsync();
        var id = await NegotiateAsync(host, "u1", "negotiateVersion=0");
        var res = await host.Server.CreateClient().GetAsync($"{TableHub.Path}?id={id}&access_token={host.Token("u1")}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    /// <summary>
    /// <c>POST ?id=</c> (envio do long polling). Antes de o WebSocket abrir, o SignalR aceita os bytes (<c>200</c>): é o caso
    /// aceito do SEC-T8-05, porque não há canal de volta, exige o mesmo usuário e nada chega ao hub. Sem token, <c>401</c>; com
    /// o token de outro usuário, <c>403</c>; id desconhecido, <c>404</c>.
    /// </summary>
    [Fact]
    public async Task SEC_T8_05_POST_send_needs_the_same_user_and_reaches_no_hub_method()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var id = await NegotiateAsync(host, "u1");
        var client = host.Server.CreateClient();
        Task<HttpResponseMessage> Send(string query) => client.PostAsync($"{TableHub.Path}?{query}", new StringContent(
            "{\"protocol\":\"json\",\"version\":1}\u001e{\"type\":1,\"target\":\"SyncClock\",\"arguments\":[{\"clientTime\":0}]}\u001e"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Send($"id={id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send($"id={id}&access_token={host.Token("u2")}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send($"id=nao-existe&access_token={host.Token("u1")}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send($"id={id}&access_token={host.Token("u1")}")).StatusCode); // aceito e documentado
        Assert.Equal(0, host.Services.GetRequiredService<ConnectionRegistry>().Count); // o OnConnectedAsync nunca rodou
        Assert.Equal(0, host.Gateway.EffectCalls);
    }
}
