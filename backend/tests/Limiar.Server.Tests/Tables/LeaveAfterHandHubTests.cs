using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Table;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Tables;

/// <summary>CASH-05 e PROJ-11 (D-305) pelo hub real: cash-out único na carteira e marca invisível para os outros.</summary>
public sealed class LeaveAfterHandHubTests
{
    private const long BuyIn = 600;

    [Fact]
    public async Task CASH_05_scheduled_and_immediate_leaves_cash_out_exactly_once()
    {
        await using var host = new AppHost(seed: 305);
        var users = await SeatFourAsync(host);
        var (marked, leaver, cancelled, stayer) = (users[0], users[1], users[2], users[3]);
        var hand = State(host).Hand!.HandId;

        Assert.True((await SetAsync(marked, hand, true)).Ok);
        Assert.True((await SetAsync(cancelled, hand, true)).Ok);
        Assert.Equal(ErrorCodes.WrongPhase, (await SettledAsync(leaver, hand)).Error!.Code);
        Assert.False(State(host).Hand!.Players[leaver.Seat!.Value].Folded);
        Assert.Equal(ErrorCodes.StaleTurn, (await SetAsync(leaver, Guid.NewGuid(), true)).Error!.Code);

        foreach (var u in users) u.StartPlaying();
        await host.RunUntilAsync(() => State(host).Phase == TablePhase.HandComplete);
        // Cancelamento no intervalo ainda vale: cancelled continua na mesa.
        Assert.True((await SetAsync(cancelled, hand, false)).Ok);
        var stacks = State(host).Seats.Select(s => s?.Stack ?? 0).ToArray();
        var seats = new[] { marked.Seat!.Value, leaver.Seat!.Value };
        var acks = await Task.WhenAll(SettledAsync(leaver, hand), SettledAsync(leaver, hand));
        Assert.Single(acks, a => a.Ok);
        Assert.Equal(ErrorCodes.NotSeated, acks.Single(a => !a.Ok).Error!.Code);
        await host.RunUntilAsync(() => State(host).Phase != TablePhase.HandComplete);
        await host.SettleAsync();

        // Pedido tardio depois da limpeza nunca dá fold nem mexe em fichas.
        Assert.Equal(ErrorCodes.StaleTurn, (await SettledAsync(stayer, hand)).Error!.Code);
        Assert.Equal(ErrorCodes.StaleTurn, (await SetAsync(stayer, hand, true)).Error!.Code);

        var wallet = host.Services.GetRequiredService<InMemoryWalletService>();
        var removed = host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRemoved>()).ToList();
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(stacks[seats[i]], Assert.Single(removed, r => r.Seat == seats[i]).CashOut);
            Assert.Equal([-BuyIn, stacks[seats[i]]], wallet.Ledger.Where(l => l.Account == "user:" + users[i].UserId).Select(l => l.Delta));
        }
        Assert.DoesNotContain(removed, r => r.Seat == cancelled.Seat!.Value || r.Seat == stayer.Seat!.Value);
        await CashChecks.AssertConservedAsync(host, users.Select(u => u.UserId).ToList());
    }

    [Fact]
    public async Task PROJ_11_mark_is_private_silent_survives_reconnection_and_clears_for_newcomer()
    {
        await using var host = new AppHost(seed: 306);
        var users = await SeatFourAsync(host);
        foreach (var u in users) u.Hold = true;
        await host.SettleAsync();
        var hand = State(host).Hand!.HandId;
        var version = host.Table.Actor.Current.StateVersion;
        var frames = users.Select(u => u.Received.Count).ToArray();
        var others = new List<string>();
        foreach (var u in users.Skip(1)) others.Add(await PayloadAsync(u));

        // Repetição idempotente de estado (não inverte) e cancelamento silencioso.
        foreach (var enabled in new[] { true, true, false, false, true })
        {
            var ack = await SetAsync(users[0], hand, enabled);
            Assert.True(ack.Ok);
            Assert.Equal(version, ack.StateVersion);
            using var own = JsonDocument.Parse(await PayloadAsync(users[0]));
            Assert.Equal(enabled, own.RootElement.GetProperty("leaveAfterHand").GetBoolean());
            Assert.DoesNotContain("leaveAfterHand", own.RootElement.GetProperty("seats").GetRawText());
            for (var i = 0; i < others.Count; i++)
                Assert.Equal(others[i], await PayloadAsync(users[i + 1]));
        }
        await host.SettleAsync();
        Assert.Equal(version, host.Table.Actor.Current.StateVersion);
        Assert.Equal(frames, users.Select(u => u.Received.Count));

        // Sobrevive à reconexão.
        var again = await host.ConnectAsync(users[0].UserId, autoPlay: true);
        again.Hold = true;
        await host.SettleAsync();
        Assert.True(again.Received[^1].GetProperty("payload").GetProperty("leaveAfterHand").GetBoolean());

        // Um 5º humano entra em waiting: não participa da mão atual (NOT_SEATED) e garante 4 humanos na mão 2 (sem bot ocupar a vaga).
        var fifth = await host.ConnectAsync("e", autoPlay: true);
        fifth.Hold = true;
        Assert.True((await fifth.JoinAsync()).Ok);
        await host.SettleAsync();
        Assert.Equal(ErrorCodes.NotSeated, (await SetAsync(fifth, hand, true)).Error!.Code);

        // Ao limpar a mão, users[0] sai e o novo ocupante do mesmo assento não herda a marca.
        var freedSeat = users[0].Seat!.Value;
        again.StartPlaying();
        fifth.StartPlaying();
        foreach (var u in users.Skip(1)) u.StartPlaying();
        await host.RunUntilAsync(() => State(host).HandNumber >= 2);
        await host.SettleAsync();

        Assert.Null(State(host).Seats[freedSeat]);
        using var survivorSnap = JsonDocument.Parse(await PayloadAsync(users[1]));
        Assert.False(survivorSnap.RootElement.GetProperty("leaveAfterHand").GetBoolean());

        var newcomer = await host.ConnectAsync("newcomer", autoPlay: false);
        Assert.True((await newcomer.JoinAsync()).Ok);
        await host.SettleAsync();
        Assert.Equal(freedSeat, newcomer.Seat);
        using var newcomerSnap = JsonDocument.Parse(await PayloadAsync(newcomer));
        Assert.False(newcomerSnap.RootElement.GetProperty("leaveAfterHand").GetBoolean());
    }

    [Fact]
    public async Task CASH_05_client_inbox_limit_returns_rate_limited_for_both_commands()
    {
        await using var host = new AppHost(seed: 307);
        var users = await SeatFourAsync(host);
        foreach (var u in users) u.StartPlaying();
        await host.RunUntilAsync(() => State(host).Phase == TablePhase.HandComplete);
        var hand = State(host).Hand!.HandId;

        using var gate = new ManualResetEventSlim();
        var held = host.Table.Actor.InvokeAsync(_ => { gate.Wait(TimeSpan.FromSeconds(20)); return 0; });
        try
        {
            // Satura o teto de pedidos pendentes do assento de users[0] direto no actor.
            var playerId = State(host).Seats[users[0].Seat!.Value]!.PlayerId;
            var filler = new List<Task>();
            for (var i = 0; i < 64; i++)
                filler.Add(host.Table.Actor.InvokeFromClientAsync(playerId, _ => 0));

            var markAck = await SetAsync(users[0], hand, true);
            var leaveAck = await SettledAsync(users[0], hand);
            Assert.Equal(ErrorCodes.RateLimited, markAck.Error?.Code);
            Assert.Equal(ErrorCodes.RateLimited, leaveAck.Error?.Code);
        }
        finally
        {
            gate.Set();
            await held;
        }
        await host.SettleAsync();
        Assert.Empty(host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRemoved>()));
    }

    [Fact]
    public async Task Hub_translates_with_the_server_seat_and_refuses_malformed_payloads()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1", "tbl_A", seat: 4);
        var c = await host.ConnectAsync("u1");
        var hand = Guid.NewGuid();

        var markCmdId = Guid.NewGuid();
        var settleCmdId = Guid.NewGuid();
        Assert.True((await c.InvokeAsync<CommandAck>("SetLeaveAfterHand", new SetLeaveAfterHandCommand(markCmdId, "tbl_A", hand, true))).Ok);
        // Repetição com o mesmo commandId sai do cache de idempotência sem tocar o gateway de novo.
        Assert.True((await c.InvokeAsync<CommandAck>("SetLeaveAfterHand", new SetLeaveAfterHandCommand(markCmdId, "tbl_A", hand, true))).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("LeaveSettledHand", new LeaveSettledHandCommand(settleCmdId, "tbl_A", hand))).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("LeaveSettledHand", new LeaveSettledHandCommand(settleCmdId, "tbl_A", hand))).Ok);
        Assert.Equal(ErrorCodes.NotSeated,
            (await c.InvokeAsync<CommandAck>("LeaveSettledHand", new LeaveSettledHandCommand(Guid.NewGuid(), "tbl_B", hand))).Error!.Code);
        Assert.Equal(ErrorCodes.NotSeated,
            (await c.InvokeAsync<CommandAck>("SetLeaveAfterHand", new SetLeaveAfterHandCommand(Guid.NewGuid(), "tbl_B", hand, true))).Error!.Code);
        Assert.Equal([new SetLeaveAfterHand(4, hand, true), new LeaveSettledHand(4, hand)], host.Gateway.Submitted.Select(s => s.Command));

        foreach (var method in new[] { "SetLeaveAfterHand", "LeaveSettledHand" })
        {
            await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>(method, (object?)null));
            await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>(method, new { commandId = Guid.NewGuid(), tableId = "tbl_A" }));
        }
        await Assert.ThrowsAsync<HubException>(() =>
            c.InvokeAsync<CommandAck>("SetLeaveAfterHand", new { commandId = Guid.NewGuid(), tableId = "tbl_A", handId = hand }));
        Assert.Equal(2, host.Gateway.EffectCalls);

        // Mesmo balde dos outros comandos: o excesso cai no rate limit do hub (nos dois comandos).
        var limited = false;
        for (var i = 0; i < 12 && !limited; i++)
            limited = (await c.InvokeAsync<CommandAck>("SetLeaveAfterHand", new SetLeaveAfterHandCommand(Guid.NewGuid(), "tbl_A", hand, false)))
                .Error?.Code == ErrorCodes.RateLimited;
        Assert.True(limited);
    }

    private static TableState State(AppHost host) => host.Table.Actor.Current.State;

    private static Task<CommandAck> SetAsync(GameClient c, Guid hand, bool enabled) =>
        c.Connection.InvokeAsync<CommandAck>("SetLeaveAfterHand", new SetLeaveAfterHandCommand(Guid.NewGuid(), c.TableId!, hand, enabled));

    private static Task<CommandAck> SettledAsync(GameClient c, Guid hand) =>
        c.Connection.InvokeAsync<CommandAck>("LeaveSettledHand", new LeaveSettledHandCommand(Guid.NewGuid(), c.TableId!, hand));

    private static async Task<string> PayloadAsync(GameClient c) =>
        (await c.ResyncAsync()).Payload.GetProperty("payload").GetRawText();

    /// <summary>Quatro humanos; o último a sentar começa a mão, e todos já esperam para agir.</summary>
    private static async Task<List<GameClient>> SeatFourAsync(AppHost host)
    {
        var users = new List<GameClient>();
        foreach (var u in new[] { "a", "b", "c", "d" })
        {
            var c = await host.ConnectAsync(u);
            c.Hold = true;
            Assert.True((await c.JoinAsync()).Ok);
            users.Add(c);
        }
        await host.SettleAsync();
        Assert.Equal(TablePhase.InHand, State(host).Phase);
        return users;
    }
}
