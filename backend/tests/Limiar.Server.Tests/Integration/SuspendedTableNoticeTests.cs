using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Integration;

/// <summary>HUB-05 (P-151) e P-142 no fio: aviso <c>TABLE_SUSPENDED</c> só para a mesa suspensa e <c>error.reason</c> na recompra.</summary>
public sealed class SuspendedTableNoticeTests
{
    private static List<JsonElement> Notices(GameClient c) =>
        [.. c.Received.Where(e => GameClient.Type(e) == EventTypes.ServerNotice)];

    [Fact]
    public async Task Suspended_table_warns_its_players_and_whoever_reconnects_but_nobody_else()
    {
        await using var host = new AppHost(seed: 3);
        var a = await host.ConnectAsync("a");
        Assert.True((await a.JoinAsync()).Ok);
        var outsider = await host.ConnectAsync("b", autoPlay: false);
        await host.SettleAsync();
        var tableId = a.TableId!;

        var listener = host.Services.GetRequiredService<IMatchmakingListener>();
        listener.OnTableSuspended("tbl_outra");
        listener.OnTableSuspended(tableId);
        await host.WaitForAsync(() => Notices(a).Count > 0, "aviso na mesa suspensa");

        var notice = Assert.Single(Notices(a));
        Assert.Equal(tableId, notice.GetProperty("tableId").GetString());
        Assert.Equal(0, notice.GetProperty("stateVersion").GetInt64()); // fora da sequência da mesa: não abre buraco
        Assert.Equal(NoticeCodes.TableSuspended, notice.GetProperty("payload").GetProperty("code").GetString());

        var again = await host.ConnectAsync("a");
        await host.WaitForAsync(() => Notices(again).Count > 0, "aviso na reconexão");
        Assert.Equal(EventTypes.TableSnapshot, GameClient.Type(again.Received[0])); // o snapshot vem antes
        Assert.Empty(Notices(outsider));
    }

    [Fact]
    public async Task Rebuy_refusal_carries_the_reason_and_other_refusals_do_not()
    {
        await using var host = new AppHost(seed: 3, services: s => s.AddSingleton<IWalletService>(sp =>
        {
            var wallet = new FlakyRebuyWallet(sp.GetRequiredService<InMemoryWalletService>());
            wallet.SabotageFirst(_ => true, commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);
            return wallet;
        }));
        var a = await host.ConnectAsync("a");
        Assert.True((await a.JoinAsync()).Ok);
        await host.SettleAsync();

        Task<JsonElement> Rebuy(long amount) =>
            a.Connection.InvokeAsync<JsonElement>("Rebuy", new RebuyCommand(Guid.NewGuid(), a.TableId!, amount));

        var invalid = (await Rebuy(1_000_000)).GetProperty("error");
        Assert.Equal(["code", "message"], invalid.EnumerateObject().Select(p => p.Name)); // sem motivo, o campo não vai

        var lost = (await Rebuy(100)).GetProperty("error");
        Assert.Equal(ErrorCodes.ServerDraining, lost.GetProperty("code").GetString()); // o app antigo segue entendendo
        Assert.Equal(ErrorReasons.RebuyPending, lost.GetProperty("reason").GetString());
    }
}
