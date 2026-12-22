using System.Net;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Matchmaking;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Tables;

/// <summary>P-03 b (D-136): teto do que vem do cliente na fila da mesa. Mensagem interna nunca é recusada nem perdida.</summary>
public sealed class TableActorInboxTests
{
    private static readonly PlayHand Any = new(new ChooseReveal(0, 0));
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task One_client_fills_only_its_own_slots_and_gets_them_back()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(2);
        var stall = await StalledTableScenarios.Stall.OfAsync(t.Actor);

        var mine = Enumerable.Range(0, 16).Select(_ => t.Actor.SubmitFromClientAsync("a", Any)).ToList();
        await Assert.ThrowsAsync<TableBusyException>(() => t.Actor.SubmitFromClientAsync("a", Any));
        await Assert.ThrowsAsync<TableBusyException>(() => t.Actor.InvokeFromClientAsync("a", _ => 0)); // snapshot: o mesmo teto
        var other = t.Actor.InvokeFromClientAsync("b", s => s.StateVersion);
        Assert.Equal(17, t.Actor.ClientPending);

        stall.Release();
        await Task.WhenAll(mine).WaitAsync(Soon);
        Assert.Equal(2, await other);
        Assert.Equal(0, t.Actor.ClientPending);
        await t.Actor.SubmitFromClientAsync("a", Any).WaitAsync(Soon);
    }

    /// <summary>
    /// Fila cheia de clientes (o teto da mesa) e, atrás dela, tudo o que é interno: entrada, saída, recompra, timers, troca de
    /// bot, drain, leitura. Tudo é aceito e aplicado, na ordem.
    /// </summary>
    [Fact]
    public async Task Internal_messages_are_never_refused_or_lost_with_the_inbox_full()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        Assert.Equal(TablePhase.InHand, t.State.Phase);
        var stall = await StalledTableScenarios.Stall.OfAsync(t.Actor);
        var clients = new List<Task>();
        for (var p = 0; p < 8; p++)
            for (var i = 0; i < 16; i++) clients.Add(t.Actor.InvokeFromClientAsync($"p{p}", _ => 0));
        Assert.Equal(128, t.Actor.ClientPending);
        await Assert.ThrowsAsync<TableBusyException>(() => t.Actor.InvokeFromClientAsync("outro", _ => 0));

        t.Clock.AdvanceTo(t.Clock.NextDueMs!.Value); // o prazo da escolha vence com a fila cheia
        var sit = t.Actor.SubmitAsync(new SitDown(5, "human-5", 1000));
        var leave = t.Actor.LeaveAsync(0, "human-0");
        var rebuy = t.Actor.CheckRebuyAsync(1, "human-1", 100);
        var read = t.Actor.ReadCashAsync();
        var swap = t.Actor.ReleaseBotAtCleanupAsync(2);
        var drain = t.Actor.DrainAsync();

        stall.Release();
        await Task.WhenAll(clients).WaitAsync(Soon);
        Assert.True((await sit.WaitAsync(Soon)).Ok);
        Assert.True((await leave.WaitAsync(Soon)).Ok);
        Assert.NotNull(await rebuy.WaitAsync(Soon)); // está na mão: recusa da regra, não do teto
        Assert.True((await read.WaitAsync(Soon)).Conserved);
        await drain.WaitAsync(Soon);
        Assert.False(await swap.WaitAsync(Soon));
        Assert.Contains(t.Events, e => e is TurnStarted); // o timer foi processado: a mão andou
        await t.AdvanceAsync(300_000);
        Assert.All(t.State.Seats, Assert.Null); // e o drain esvaziou a mesa no fim da mão
    }

    [Fact]
    public async Task Concurrent_clients_never_pass_the_cap_and_every_slot_comes_back()
    {
        await using var t = TableHarness.Create();
        var stall = await StalledTableScenarios.Stall.OfAsync(t.Actor);
        var accepted = 0;
        var replies = new System.Collections.Concurrent.ConcurrentBag<Task>();
        Parallel.For(0, 2_000, i =>
        {
            var reply = t.Actor.InvokeFromClientAsync($"p{i % 3}", _ => 0);
            if (reply.IsFaulted) { _ = reply.Exception; return; }
            Interlocked.Increment(ref accepted);
            replies.Add(reply);
        });
        Assert.InRange(accepted, 3 * 16 - 3, 3 * 16);
        Assert.Equal(accepted, t.Actor.ClientPending);
        stall.Release();
        await Task.WhenAll(replies).WaitAsync(Soon);
        Assert.Equal(0, t.Actor.ClientPending);
    }

    [Fact]
    public async Task Only_table_intents_come_from_a_client()
    {
        await using var t = TableHarness.Create();
        foreach (var c in new TableCommand[] { new SitDown(0, "x", 500), new LeaveTable(0), new Rebuy(0, 100), new PlayHand(new TurnTimeout(1)) })
            await Assert.ThrowsAsync<ArgumentException>(() => t.Actor.SubmitFromClientAsync("x", c));
    }

    // ---- pelo hub ----

    [Fact]
    public async Task Resync_with_the_inbox_full_is_RATE_LIMITED_not_NOT_SEATED()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        host.Gateway.SnapshotGate = new TaskCompletionSource();
        host.Gateway.SnapshotGate.SetException(new TableBusyException());
        var c = await host.ConnectAsync("u1");
        var ack = await c.InvokeAsync<CommandAck<object?>>("Resync", new ResyncCommand("tbl_A"));
        Assert.Equal(ErrorCodes.RateLimited, ack.Error?.Code);
    }

    /// <summary>
    /// Program real: com as vagas do jogador tomadas numa mesa presa, a conexão nova dele é fechada (aberta e sem inscrição, não
    /// receberia evento nenhum). A mesa volta, ele reconecta e recebe o snapshot.
    /// </summary>
    [Fact]
    public async Task Connecting_with_the_inbox_full_closes_the_connection_and_the_next_one_gets_the_snapshot()
    {
        await using var host = new AppHost(5);
        var u = await host.ConnectAsync("u1", autoPlay: false);
        Assert.True((await u.JoinAsync()).Ok);
        await host.SettleAsync();
        Assert.True(host.Tables.TryGetSeat("u1", out var seat));
        var actor = host.Tables.GetActor(seat.TableId)!;
        var stall = await StalledTableScenarios.Stall.OfAsync(actor);
        var pending = Enumerable.Range(0, 16).Select(_ => actor.InvokeFromClientAsync(seat.PlayerId, _ => 0)).ToList();

        var refused = new GameClient(host, "u1", host.BuildConnection("u1"));
        await refused.Connection.StartAsync();
        await refused.Closed.WaitAsync(Soon);
        Assert.Equal(0, refused.CountApplied(EventTypes.TableSnapshot));

        stall.Release();
        await Task.WhenAll(pending).WaitAsync(Soon);
        var back = await host.ConnectAsync("u1", autoPlay: false);
        await host.WaitForAsync(() => back.CountApplied(EventTypes.TableSnapshot) == 1, "snapshot da reconexão");
    }

    /// <summary>
    /// Jogo normal com os limites de produção: 6 assentos, mãos completas, uma reconexão no meio de cada mão. O relógio dos limites
    /// é o virtual da mesa (os clientes automáticos agem na hora; o tempo de jogo é o do relógio dela). Nenhuma recusa.
    /// </summary>
    [Fact]
    public async Task Six_players_and_reconnects_never_hit_a_limit()
    {
        var defaults = new LimiarHubOptions();
        AppHost? running = null;
        await using var host = running = new AppHost(3, new Dictionary<string, string?>
        {
            ["Hub:UserCommandsPerSecond"] = $"{defaults.UserCommandsPerSecond}",
            ["Hub:UserCommandBurst"] = $"{defaults.UserCommandBurst}",
            ["Hub:RebuysPerSecond"] = $"{defaults.RebuysPerSecond}",
            ["Hub:RebuysPerMinute"] = $"{defaults.RebuysPerMinute}",
            ["Hub:IdempotencyMaxPerUser"] = $"{defaults.IdempotencyMaxPerUser}",
            ["Hub:IdempotencyMaxTotal"] = $"{defaults.IdempotencyMaxTotal}",
        }, services =>
        {
            services.AddSingleton(sp => new HubLimits(new ClockTime(() => running!.Clock.NowMs), sp.GetRequiredService<IOptions<LimiarHubOptions>>()));
            services.AddSingleton(sp => new CommandIdempotencyCache(new ClockTime(() => running!.Clock.NowMs), sp.GetRequiredService<IOptions<LimiarHubOptions>>()));
        }, IPAddress.Parse("203.0.113.9")); // os 6 no mesmo IP
        var clients = new List<GameClient>();
        for (var i = 0; i < 6; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.Hold = true;
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        await host.SettleAsync();
        foreach (var c in clients) c.StartPlaying();
        for (var hand = 1; hand <= 5; hand++)
        {
            var n = hand;
            await host.RunUntilAsync(() => host.Clients.Where(c => c.IsCurrent).Max(c => c.CountApplied(EventTypes.HandEnded)) >= n);
            await host.ConnectAsync($"u{hand}");
            await host.SettleAsync();
        }
        Assert.All(host.Clients, c => Assert.Empty(c.Errors));
        Assert.Equal(6, host.Table.Humans);
        Assert.Equal(0, host.Matchmaker.TableTimeouts);
    }

    private sealed class ClockTime(Func<long> nowMs) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(nowMs());
    }
}
