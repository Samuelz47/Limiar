using System.Text.Json;
using Limiar.Server.Hubs;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Api;

public sealed partial class SocialTests
{
    [Fact(DisplayName = "SOC-23 presença pelo hub e janela de reconexão, inclusive com suspensão só do social")]
    public async Task SOC_23_ReconnectGrace()
    {
        var clock = new RoutePresenceClock();
        await using var app = _app.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        var a = await PresencePlayer(app, "Corvo");
        var b = await PresencePlayer(app, "Bravo");
        await Friends(a, b);
        Assert.False((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());

        await using var hub = await ConnectForPresence(app, b);
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());

        await _db.ExecAsync($"UPDATE users SET social_suspended_until = now() + interval '1 day' WHERE id = '{b.UserId}'");
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());

        await DisconnectForPresence(app, hub);

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());
    }

    [Theory(DisplayName = "SOC-23 só amizade vigente divulga presença nos dois sentidos")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SOC_23_Visibility(bool block, bool secondActs)
    {
        var a = await Player();
        var b = await Player("Bravo");
        await using var aHub = await ConnectForPresence(_app, a);
        await using var bHub = await ConnectForPresence(_app, b);

        foreach (var phone in new[] { a, b })
            Assert.Empty(await Items(phone, "friends"));

        var request = await Send(a, b);
        Assert.False(Assert.Single(await Items(a, "outgoing")).TryGetProperty("online", out _));
        Assert.False(Assert.Single(await Items(b, "incoming")).TryGetProperty("online", out _));
        Assert.Empty(await Items(a, "friends"));
        Assert.Empty(await Items(b, "friends"));

        await Post(b, "requests/accept", new { requestId = request }, "200");
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());
        Assert.True((await PresenceOfFriend(b, a)).GetProperty("online").GetBoolean());

        var actor = secondActs ? b : a;
        var friendId = await Id(actor, "friends");
        await Post(actor, block ? "blocks" : "remove", new { friendId });
        Assert.Empty(await Items(a, "friends"));
        Assert.Empty(await Items(b, "friends"));
        if (block)
            Assert.False(Assert.Single(await Items(actor, "blocked")).TryGetProperty("online", out _));
    }

    [Theory(DisplayName = "SOC-23 conta banida, saindo ou excluída desaparece mesmo após estar online")]
    [InlineData("banned")]
    [InlineData("deleting")]
    [InlineData("deleted")]
    public async Task SOC_23_Inactive(string status)
    {
        var a = await Player();
        var b = await Player("Bravo");
        await Friends(a, b);
        await using var hub = await ConnectForPresence(_app, b);
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());

        if (status == "deleted")
            Assert.Equal("200", (await b.DeleteAsync()).Code());
        else if (status == "deleting")
            await _db.ExecAsync($"UPDATE users SET status = 'deleting', deletion_requested_at = now(), deletion_source = 'app' WHERE id = '{b.UserId}'");
        else
            await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.UserId}'");

        Assert.Empty(await Items(a, "friends"));
    }

    [Fact(DisplayName = "SOC-23 omite o campo quando o servidor não informa presença")]
    public async Task SOC_23_Unavailable()
    {
        await using var app = _app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(sp => new ConnectionRegistry(sp.GetRequiredService<IHubContext<TableHub>>(),
                sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<ConnectionRegistry>>()))));
        var a = await PresencePlayer(app, "Corvo");
        var b = await PresencePlayer(app, "Bravo");
        await Friends(a, b);
        await using var hub = await ConnectForPresence(app, b);
        Assert.False((await PresenceOfFriend(a, b)).TryGetProperty("online", out _));
    }

    [Fact(DisplayName = "SOC-23 presença não aparece na sala, na prévia do link nem no convite")]
    public async Task SOC_23_RoomAndInviteResponses()
    {
        const string room = "/api/rooms/private";
        await using var app = App(("Rooms:Enabled", "true"));
        var host = await PresencePlayer(app, "Corvo");
        var friend = await PresencePlayer(app, "Bravo");
        var visitor = await PresencePlayer(app, "Serena");
        var friendId = await Friends(host, friend);
        await using var hub = await ConnectForPresence(app, host);
        Assert.True((await PresenceOfFriend(friend, host)).GetProperty("online").GetBoolean());

        var created = await host.Http.PostAsync(room, new { fillWithBots = false }, host.Access);
        var link = await host.Http.PostAsync(room + "/link", null, host.Access);
        Assert.Equal("200", link.Code());
        var code = link.Body.GetProperty("code").GetString();
        var preview = await visitor.Http.PostAsync(room + "/preview", new { code }, visitor.Access);
        var joined = await visitor.Http.PostAsync(room + "/join", new { code }, visitor.Access);
        var sent = await host.Http.PostAsync(room + "/invites", new { friendId }, host.Access);
        var invites = await friend.Http.GetAsync("/api/invites", friend.Access);
        Assert.Equal("200", invites.Code());
        var inviteId = Assert.Single(invites.Body.EnumerateArray()).GetProperty("inviteId").GetGuid();
        var accepted = await friend.Http.PostAsync("/api/invites/accept", new { inviteId }, friend.Access);
        var current = await host.Http.GetAsync(room + "/current", host.Access);

        foreach (var (expected, response) in new[]
        {
            ("201", created), ("200", link), ("200", preview), ("200", joined),
            ("202", sent), ("200", invites), ("200", accepted), ("200", current),
        })
        {
            Assert.Equal(expected, response.Code());
            Assert.DoesNotContain("\"online\"", response.Body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(3, current.Body.GetProperty("members").GetArrayLength());
    }

    [Fact(DisplayName = "SOC-23 conectar, cair e listar amigos não grava presença nem ids de conta")]
    public async Task SOC_23_NoPresenceLogs()
    {
        var a = await Player();
        var b = await Player("Bravo");
        await Friends(a, b);
        var before = _app.Logs.Count;
        await using var hub = await ConnectForPresence(_app, b);
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());
        await DisconnectForPresence(_app, hub);
        Assert.True((await PresenceOfFriend(a, b)).GetProperty("online").GetBoolean());

        // Confirma que a captura está ativa mesmo quando a operação não emite logs.
        const string captureMarker = "Controle de captura SOC-23";
        _app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Limiar.Server.Tests")
            .LogInformation(captureMarker);
        var logs = string.Join('\n', _app.Logs.Skip(before));
        Assert.Contains(captureMarker, logs, StringComparison.Ordinal);
        foreach (var forbidden in new[] { a.UserId, b.UserId, "online", "presence", "presença" })
            Assert.DoesNotContain(forbidden, logs, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DisconnectForPresence(WebApplicationFactory<Program> app, HubConnection hub)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await hub.StopAsync(deadline.Token);
        var registry = app.Services.GetRequiredService<ConnectionRegistry>();
        while (registry.Count != 0)
            await Task.Delay(10, deadline.Token);
    }

    private static async Task<Phone> PresencePlayer(WebApplicationFactory<Program> app, string nickname)
    {
        var phone = await app.GuestAsync();
        await Nick(phone, new { nickname, rulesAccepted = true });
        return phone;
    }

    private static async Task<JsonElement> PresenceOfFriend(Phone viewer, Phone friend)
    {
        var entry = Assert.Single(await Items(viewer, "friends"));
        Assert.False(entry.TryGetProperty("userId", out _));
        Assert.DoesNotContain(friend.UserId, entry.GetRawText(), StringComparison.OrdinalIgnoreCase);
        return entry;
    }

    private static async Task<HubConnection> ConnectForPresence(WebApplicationFactory<Program> app, Phone phone)
    {
        var server = app.Server;
        var url = new Uri(server.BaseAddress, $"{TableHub.Path}?access_token={phone.Access}&pv=1");
        var hub = new HubConnectionBuilder().WithUrl(url, options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = true;
            options.WebSocketFactory = async (context, ct) =>
                await server.CreateWebSocketClient().ConnectAsync(context.Uri, ct);
        }).Build();

        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await hub.StartAsync(deadline.Token);
            var ack = await hub.InvokeAsync<JsonElement>("SyncClock", new { clientTime = 0 }, deadline.Token);
            Assert.True(ack.GetProperty("ok").GetBoolean());
            return hub;
        }
        catch
        {
            await hub.DisposeAsync();
            throw;
        }
    }

    private sealed class RoutePresenceClock : TimeProvider
    {
        private long _ticks;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }
}
