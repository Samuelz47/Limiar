using System.Net;
using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Integration;

/// <summary>M2-T9: modo drain (03 §9, <c>POST /admin/drain</c>; 04 A6: só do próprio container).</summary>
public sealed class DrainTests
{
    private static async Task<HttpResponseMessage> DrainAsync(AppHost host) =>
        await host.CreateClient().PostAsync("/admin/drain", null);

    private static long Chips(AppHost host) =>
        host.Services.GetRequiredService<InMemoryWalletService>().TotalUserBalance
        + host.Services.GetRequiredService<InMemoryEscrowStore>().TotalStack
        + host.Services.GetRequiredService<InMemoryWalletService>().TotalHouseBalance;

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("2001:db8::1")]
    [InlineData("172.32.0.1")]
    [InlineData("172.18.0.5")] // rede do Docker (P-690)
    [InlineData("10.0.0.7")]
    [InlineData("192.168.0.9")]
    [InlineData("::ffff:10.89.10.11")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    public async Task Admin_drain_refuses_external_origin_and_changes_nothing(string ip)
    {
        await using var host = new AppHost(remoteIp: IPAddress.Parse(ip));
        var res = await DrainAsync(host);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.False(host.Matchmaker.IsDraining);
    }

    [Fact]
    public async Task Admin_drain_refuses_unknown_origin()
    {
        await using var host = new AppHost(); // TestServer sem IP remoto
        Assert.Equal(HttpStatusCode.NotFound, (await DrainAsync(host)).StatusCode);
        Assert.False(host.Matchmaker.IsDraining);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")] // como o Kestrel vê o IPv4 num socket de duas pilhas
    public async Task Admin_drain_accepts_loopback(string ip)
    {
        await using var host = new AppHost(remoteIp: IPAddress.Parse(ip));
        Assert.Equal(HttpStatusCode.OK, (await DrainAsync(host)).StatusCode);
        Assert.True(host.Matchmaker.IsDraining);
    }

    [Fact]
    public async Task After_drain_no_new_seat_and_everyone_gets_ServerNotice_DRAINING()
    {
        await using var host = new AppHost(remoteIp: IPAddress.Loopback);
        var a = await host.ConnectAsync("a");
        Assert.True((await a.JoinAsync()).Ok);
        var b = await host.ConnectAsync("b", autoPlay: false); // conectado, sem assento

        Assert.Equal(HttpStatusCode.OK, (await DrainAsync(host)).StatusCode);
        // O aviso não tem mesa nem versão: o SettleAsync pode voltar com ele ainda no fio (P-259).
        await host.WaitForAsync(() => new[] { a, b }.All(c => c.Received.Any(e => GameClient.Type(e) == EventTypes.ServerNotice)),
            "ServerNotice nos dois clientes");
        await host.SettleAsync();

        foreach (var c in new[] { a, b })
        {
            var notices = c.Received.Where(e => GameClient.Type(e) == EventTypes.ServerNotice).ToList();
            var notice = Assert.Single(notices);
            Assert.Equal("DRAINING", notice.GetProperty("payload").GetProperty("code").GetString());
        }

        var join = await b.JoinAsync();
        Assert.False(join.Ok);
        Assert.Equal(ErrorCodes.ServerDraining, join.Error?.Code);
        Assert.Null(b.Seat);
    }

    [Fact]
    public async Task Draining_closes_idle_table_immediately_with_cash_out()
    {
        await using var host = new AppHost(remoteIp: IPAddress.Loopback);
        var a = await host.ConnectAsync("a");
        Assert.True((await a.JoinAsync()).Ok);
        await host.SettleAsync();
        var before = Chips(host); // depois do join: a carteira nasce com o bônus no 1º acesso

        await DrainAsync(host);
        await host.SettleAsync();

        Assert.Empty(host.Tables.Tables);
        Assert.Equal(before, Chips(host));
        Assert.Equal(0, host.Services.GetRequiredService<InMemoryEscrowStore>().TotalStack);
    }

    [Fact]
    public async Task Draining_mid_hand_closes_table_at_next_HandCleanup_and_conserves_chips()
    {
        await using var host = new AppHost(seed: 5, remoteIp: IPAddress.Loopback);
        var wallet = host.Services.GetRequiredService<InMemoryWalletService>();
        var escrow = host.Services.GetRequiredService<InMemoryEscrowStore>();
        var clients = new List<GameClient>();
        for (var i = 0; i < 4; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.Hold = true; // a mesa para na 1ª vez de aposta (mão em curso)
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        var total = wallet.TotalUserBalance + wallet.TotalHouseBalance + escrow.TotalStack;

        await host.RunUntilAsync(() => host.Table.Actor.Current.State.Hand?.Phase == Engine.Hand.HandPhase.Betting);
        var inHand = host.Table.Actor.Current.State.HandNumber;
        Assert.Equal(HttpStatusCode.OK, (await DrainAsync(host)).StatusCode);

        await host.SettleAsync();
        Assert.Equal(TablePhase.InHand, host.Table.Actor.Current.State.Phase); // drain não interrompe a mão
        Assert.Equal(inHand, host.Table.Actor.Current.State.HandNumber);
        foreach (var c in clients) c.StartPlaying();
        // A mão em curso termina; no cleanup todos saem e a mesa some.
        await host.RunUntilAsync(() => host.Tables.Tables.Count == 0);

        Assert.Equal(0, escrow.TotalStack);
        Assert.Equal(total, wallet.TotalUserBalance + wallet.TotalHouseBalance + escrow.TotalStack);
        foreach (var c in clients)
        {
            Assert.Equal(1, c.CountApplied(EventTypes.HandEnded));
            Assert.True(c.CountApplied(EventTypes.PlayerRemoved) >= 1); // o próprio (os já removidos de outros também chegam)
            Assert.Single(c.Received, e => GameClient.Type(e) == EventTypes.ServerNotice);
        }
    }
}
