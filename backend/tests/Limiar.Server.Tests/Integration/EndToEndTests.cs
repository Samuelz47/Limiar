using System.Net;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Projections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Integration;

/// <summary>
/// Ponta a ponta com o <c>Program</c> real e clientes SignalR reais (M2-T6, D-023): matchmaking → mesa → projeção →
/// dispatcher → fio. PROJ-01, PROJ-02, PROJ-06 e HUB-04 (04 B2), <c>SessionReplaced</c> (03 §3.1), bots em 10 s
/// (03 §4) e <c>ForwardedHeaders</c> restrito ao proxy conhecido.
/// </summary>
public sealed class EndToEndTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly string[] SettlementKeys = ["\"total\"", "\"busted\"", "\"rank\"" ];

    /// <summary>PROJ-01 e PROJ-02 com 6 clientes SignalR reais jogando mãos completas até o showdown.</summary>
    [Theory]
    [InlineData(3UL)]
    [InlineData(29UL)]
    public async Task PROJ_01_02_six_signalr_clients_play_to_showdown_without_leaks(ulong seed)
    {
        await using var host = new AppHost(seed);
        var clients = new List<GameClient>();
        for (var i = 0; i < 6; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.BetWhenOpen = i == 0; // movimenta fichas na 1ª rodada
            // Segura o turno até os 6 sentarem: jogando sozinhos, os 4 primeiros fecham a mão 1 sem o relógio andar e,
            // sob carga, antes de u4/u5 entrarem, que então só veem 1 HandEnded e pedem uma 3ª mão (P-82).
            c.Hold = true;
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }

        // A mão 1 começa com 4 (03 §2.2); os 2 últimos entram como waiting e jogam a mão 2, com os 6.
        await host.SettleAsync();
        foreach (var c in clients) c.StartPlaying();
        await host.RunUntilAsync(() => clients.All(c => c.CountApplied(EventTypes.HandEnded) >= 2));

        var table = host.Table;
        Assert.Equal(6, table.Humans);
        Assert.Equal(0, table.Bots);
        var showdowns = clients[0].Applied.Where(e => GameClient.Type(e) == EventTypes.ShowdownRevealed).ToList();
        Assert.Equal(2, showdowns.Count);
        Assert.Equal(4, showdowns[0].GetProperty("payload").GetProperty("hands").GetArrayLength());
        Assert.Equal(6, showdowns[1].GetProperty("payload").GetProperty("hands").GetArrayLength());

        foreach (var c in clients)
        {
            Assert.Empty(c.Errors);
            AssertNoLeaks(host, c);
            AssertContiguous(c);
        }
    }

    /// <summary>PROJ-06: reconexão no meio da mão. A conexão nova recebe o snapshot correto; a antiga, nada mais.</summary>
    [Fact]
    public async Task PROJ_06_reconnect_mid_hand_gets_snapshot_and_old_connection_gets_nothing_more()
    {
        await using var host = new AppHost(seed: 5);
        var clients = new List<GameClient>();
        for (var i = 0; i < 4; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.BetWhenOpen = i == 0;
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        // Até a vez de u2 na 1ª rodada de apostas da mão 1 (cartas fechadas na mão, carta revelada escolhida).
        var old = clients[2];
        old.Hold = true;
        await host.RunUntilAsync(() => host.Table.Actor.Current.State.Hand is { Phase: Engine.Hand.HandPhase.Betting } h
            && h.ToActSeat == old.Seat);

        old.AutoPlay = false;
        var seat = old.Seat!.Value;
        var oldCount = old.ReceivedCount;

        var fresh = await host.ConnectAsync("u2", autoPlay: false);
        await host.SettleAsync();

        // Conexão antiga: SessionReplaced como último envelope e fechada.
        await old.Closed.WaitAsync(Wait);
        // O cliente do SignalR dispara o Closed sem esperar os handlers em fila: o frame pode não estar gravado (P-327).
        await host.WaitForAsync(() => old.ReceivedCount > oldCount, "SessionReplaced na conexão antiga");
        Assert.Equal(oldCount + 1, old.ReceivedCount);
        Assert.Equal(EventTypes.SessionReplaced, GameClient.Type(old.Received[^1]));

        // Conexão nova: TableSnapshot idêntico ao lido agora na thread da mesa (mesma versão e relógio parado).
        var snapshot = Assert.Single(fresh.Received);
        Assert.Equal(EventTypes.TableSnapshot, GameClient.Type(snapshot));
        var registered = host.Table;
        var playerId = registered.Seats[seat]!.PlayerId;
        var expected = await registered.Actor.InvokeAsync(s => host.Snapshots.Build(s, registered.Tier, seat, playerId));
        Assert.NotNull(expected);
        Assert.Equal(expected.Json, snapshot.GetRawText());
        Assert.Equal(registered.Actor.Current.StateVersion, GameClient.Version(snapshot));
        var p = snapshot.GetProperty("payload");
        Assert.Equal(seat, p.GetProperty("yourSeat").GetInt32());
        Assert.Equal("Betting", p.GetProperty("phase").GetString());
        Assert.Equal(seat, p.GetProperty("turn").GetProperty("seat").GetInt32());
        Assert.Equal(JsonValueKind.Object, p.GetProperty("turn").GetProperty("legal").ValueKind); // a vez é dele
        var own = p.GetProperty("seats")[seat].GetProperty("cards");
        Assert.Equal(3, own.GetArrayLength());
        Assert.All(own.EnumerateArray(), card => Assert.True(card.TryGetProperty("value", out _) && card.TryGetProperty("slot", out _)));
        Assert.True(host.Connections.TryGet("u2", out var current));
        var member = Assert.Single(host.Dispatcher.MembersOf(registered.TableId), m => m.PlayerId == playerId);
        Assert.Equal(current.ConnectionId, member.ConnectionId); // o grupo aponta para a conexão nova

        // A mão segue com a conexão nova jogando; a antiga não recebe mais nada.
        fresh.StartPlaying();
        await host.RunUntilAsync(() => fresh.CountApplied(EventTypes.HandEnded) >= 1);
        Assert.Equal(oldCount + 1, old.ReceivedCount);
        Assert.Empty(fresh.Errors);
        AssertContiguous(fresh);
        AssertNoLeaks(host, fresh);
        Assert.True(host.Connections.TryGet("u2", out var still) && still.ConnectionId == current.ConnectionId);
    }

    /// <summary>HUB-04: o cliente perde um frame, detecta o buraco de versão, chama <c>Resync</c> e converge com os outros.</summary>
    [Fact]
    public async Task HUB_04_gap_triggers_resync_and_client_converges()
    {
        await using var host = new AppHost(seed: 13);
        var clients = new List<GameClient>();
        for (var i = 0; i < 4; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.BetWhenOpen = i == 0;
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        await host.RunUntilAsync(() => clients.All(c => c.CountApplied(EventTypes.HandEnded) >= 1));

        // Entre mãos: a próxima mão abre com um lote (HandStarted, AntesPosted, …). O cliente 1 "perde" o 2º frame.
        var gapped = clients[1];
        var version = host.Table.Actor.Current.StateVersion;
        gapped.DropVersion(version + 2);
        await host.RunUntilAsync(() => clients.All(c => c.CountApplied(EventTypes.HandEnded) >= 2));

        Assert.True(gapped.Resyncs >= 1);
        Assert.DoesNotContain(gapped.Applied, e => GameClient.Version(e) == version + 2 && GameClient.Type(e) != EventTypes.TableSnapshot);
        var final = host.Table.Actor.Current.StateVersion;
        var truth = (await gapped.ResyncAsync()).Payload;
        var serverStacks = truth.GetProperty("payload").GetProperty("seats").EnumerateArray()
            .Where(s => s.GetProperty("status").GetString() != "empty")
            .ToDictionary(s => s.GetProperty("seat").GetInt32(), s => s.GetProperty("stack").GetInt64());
        foreach (var c in clients)
        {
            Assert.Equal(final, c.LastVersion);
            Assert.Equal(serverStacks, c.StacksCopy);
            Assert.Empty(c.Errors);
        }
    }

    /// <summary>03 §3.1: a 2ª conexão do mesmo usuário substitui a 1ª (que recebe <c>SessionReplaced</c> e é fechada).</summary>
    [Fact]
    public async Task Second_connection_replaces_the_first_with_SessionReplaced()
    {
        await using var host = new AppHost();
        var first = await host.ConnectAsync("u1");
        // O StartAsync do cliente termina no handshake, antes do OnConnectedAsync: espera a 1ª entrar no registro,
        // senão a 2ª pode se registrar antes e ser a substituída.
        await WaitUntil(() => host.Connections.Count == 1);
        var second = await host.ConnectAsync("u1");

        await first.Closed.WaitAsync(Wait);
        // O cliente do SignalR dispara o Closed sem esperar os handlers em fila: o frame pode não estar gravado (P-327).
        await host.WaitForAsync(() => first.ReceivedCount > 0, "SessionReplaced na 1ª conexão");
        var replaced = Assert.Single(first.Received);
        Assert.Equal(EventTypes.SessionReplaced, GameClient.Type(replaced));
        Assert.Equal(0, GameClient.Version(replaced));
        Assert.Equal("{}", replaced.GetProperty("payload").GetRawText());
        Assert.True(first.SessionReplaced);

        Assert.Equal(HubConnectionState.Connected, second.Connection.State);
        var clock = await second.Connection.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new Contracts.Commands.SyncClockCommand(1));
        Assert.True(clock.Ok);
        Assert.Empty(second.Received);
        Assert.Equal(1, host.Connections.Count);

        await second.Connection.StopAsync();
        await WaitUntil(() => host.Connections.Count == 0);
    }

    /// <summary>
    /// Fluxo básico (03 §4): 1 humano entra, recebe o snapshot da mesa vazia, 3 bots entram em 10 s e a mão roda até
    /// o fim. Depois ele sai: recebe o próprio <c>PlayerRemoved</c>, sai do grupo e a mesa sem humanos é encerrada.
    /// </summary>
    [Fact]
    public async Task One_human_gets_three_bots_in_ten_seconds_and_the_hand_runs()
    {
        await using var host = new AppHost(seed: 21);
        var human = await host.ConnectAsync("solo");
        var start = host.Clock.NowMs;
        var join = await human.JoinAsync();
        Assert.True(join.Ok);
        await host.SettleAsync();

        var snapshot = Assert.Single(human.Applied);
        Assert.Equal(EventTypes.TableSnapshot, GameClient.Type(snapshot));
        Assert.Equal("WaitingForPlayers", snapshot.GetProperty("payload").GetProperty("phase").GetString());
        Assert.Equal(join.StateVersion, GameClient.Version(snapshot));
        Assert.Equal(0, host.Table.Bots);

        await host.RunUntilAsync(() => human.CountApplied(EventTypes.HandEnded) >= 1);
        Assert.Equal(3, host.Table.Bots);
        var handStarted = human.Applied.First(e => GameClient.Type(e) == EventTypes.HandStarted);
        Assert.Equal(4, handStarted.GetProperty("payload").GetProperty("participants").GetArrayLength());
        Assert.Equal(start + Limiar.Server.Matchmaking.Matchmaker.BotFillDelayMs, handStarted.GetProperty("serverTime").GetInt64());
        Assert.Contains(human.Applied, e => GameClient.Type(e) == EventTypes.CardsDealt
            && e.GetProperty("payload").GetProperty("yourCards").ValueKind == JsonValueKind.Array);
        Assert.Contains(human.Applied, e => GameClient.Type(e) == EventTypes.PotsAwarded);
        Assert.Empty(human.Errors);
        AssertContiguous(human);
        AssertNoLeaks(host, human);

        // Saída entre mãos (via Matchmaker: cash-out para a carteira).
        human.AutoPlay = false;
        var tableId = human.TableId!;
        Assert.True((await human.LeaveAsync()).Ok);
        await host.SettleAsync();
        var removed = human.Received[^1];
        Assert.Equal(EventTypes.PlayerRemoved, GameClient.Type(removed));
        Assert.Equal("left", removed.GetProperty("payload").GetProperty("reason").GetString());
        Assert.False(host.Tables.TryGetSeat("solo", out _));
        Assert.Empty(host.Dispatcher.MembersOf(tableId));
        var count = human.ReceivedCount;

        // Cleanup da mão: sem humanos, os bots saem e a mesa é encerrada (03 §2.2); quem saiu não recebe mais nada.
        await host.RunUntilAsync(() => host.Tables.Tables.Count == 0);
        Assert.Equal(count, human.ReceivedCount);
    }

    /// <summary>Reconexão sem assento não manda snapshot; o snapshot do <c>Resync</c> é o mesmo do automático.</summary>
    [Fact]
    public async Task Resync_ack_carries_the_same_snapshot_json_as_the_automatic_one()
    {
        await using var host = new AppHost(seed: 8);
        var c = await host.ConnectAsync("u1", autoPlay: false);
        Assert.Empty(c.Received);
        Assert.True((await c.JoinAsync()).Ok);
        await host.SettleAsync();
        var automatic = Assert.Single(c.Received);

        var ack = await c.ResyncAsync();
        Assert.True(ack.Ok);
        Assert.Equal(automatic.GetRawText(), ack.Payload.GetRawText());
        Assert.Equal(GameClient.Version(automatic), ack.StateVersion);
    }

    /// <summary>
    /// Gateway real: <c>handId</c> de outra mão → <c>STALE_TURN</c> sem efeito (04 A1 regra 3); recompra passa pelo
    /// Matchmaker (débito na carteira) e, recusada pela mesa no meio da mão, é estornada.
    /// </summary>
    [Fact]
    public async Task Gateway_rejects_stale_handId_and_routes_rebuy_through_the_wallet()
    {
        await using var host = new AppHost(seed: 17);
        var clients = new List<GameClient>();
        for (var i = 0; i < 4; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.Hold = true; // a mesa para na 1ª vez de aposta
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        await host.RunUntilAsync(() => host.Table.Actor.Current.State.Hand?.Phase == Engine.Hand.HandPhase.Betting);

        var hand = host.Table.Actor.Current.State.Hand!;
        var toAct = clients.Single(c => c.Seat == hand.ToActSeat);
        toAct.AutoPlay = false; // o teste age por ele
        toAct.Hold = false;
        toAct.DiscardHeldTurn();
        var version = host.Table.Actor.Current.StateVersion;
        var stale = await toAct.Connection.InvokeAsync<CommandAck>("PlaceBet", new Contracts.Commands.PlaceBetCommand(
            Guid.NewGuid(), toAct.TableId!, Guid.NewGuid(), (int)hand.TurnId, Contracts.BetAction.Check));
        Assert.False(stale.Ok);
        Assert.Equal(ErrorCodes.StaleTurn, stale.Error!.Code);
        Assert.Equal(version, host.Table.Actor.Current.StateVersion);

        var wallet = host.Services.GetRequiredService<Limiar.Server.Wallet.IWalletService>();
        var before = await wallet.GetBalanceAsync(toAct.UserId);
        var rebuy = await toAct.Connection.InvokeAsync<CommandAck>("Rebuy",
            new Contracts.Commands.RebuyCommand(Guid.NewGuid(), toAct.TableId!, 100));
        Assert.False(rebuy.Ok);
        Assert.Equal(before, await wallet.GetBalanceAsync(toAct.UserId));

        var ok = await toAct.Connection.InvokeAsync<CommandAck>("PlaceBet", new Contracts.Commands.PlaceBetCommand(
            Guid.NewGuid(), toAct.TableId!, hand.HandId, (int)hand.TurnId, Contracts.BetAction.Check));
        Assert.True(ok.Ok, ok.Error?.Code);
        Assert.True(ok.StateVersion > version);
        foreach (var c in clients) c.StartPlaying();
        await host.RunUntilAsync(() => clients.All(c => c.CountApplied(EventTypes.HandEnded) >= 1));
        Assert.All(clients, c => Assert.True(c.Errors.Count == 0, $"{c.UserId}: {string.Join(",", c.Errors)}"));
    }

    // ------------------------------------------------------------ ForwardedHeaders

    [Theory]
    [InlineData("10.0.0.5", "203.0.113.7")]   // proxy conhecido: vale o X-Forwarded-For
    [InlineData("10.0.0.9", "10.0.0.9")]      // proxy desconhecido: cabeçalho ignorado
    public async Task Forwarded_for_is_only_trusted_from_the_known_proxy(string connectionIp, string expected)
    {
        var gateway = new FakeTableGateway();
        await using var host = new AppHost(
            settings: new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.5" },
            services: s => s.AddSingleton<ITableGateway>(gateway),
            remoteIp: IPAddress.Parse(connectionIp));

        var connection = host.BuildConnection("u1", new Dictionary<string, string> { ["X-Forwarded-For"] = "203.0.113.7" });
        await connection.StartAsync();
        try
        {
            Assert.True((await connection.InvokeAsync<CommandAck>("JoinMatchmaking",
                new Contracts.Commands.JoinMatchmakingCommand(Guid.NewGuid(), "rookie", 600))).Ok);
            Assert.Equal(expected, Assert.Single(gateway.Joined).Player.RemoteIp);
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task Without_configured_proxies_no_forwarded_header_is_trusted_not_even_loopback()
    {
        var gateway = new FakeTableGateway();
        await using var host = new AppHost(
            services: s => s.AddSingleton<ITableGateway>(gateway),
            remoteIp: IPAddress.Loopback);

        var connection = host.BuildConnection("u1", new Dictionary<string, string> { ["X-Forwarded-For"] = "203.0.113.7" });
        await connection.StartAsync();
        try
        {
            await connection.InvokeAsync<CommandAck>("JoinMatchmaking",
                new Contracts.Commands.JoinMatchmakingCommand(Guid.NewGuid(), "rookie", 600));
            Assert.Equal("127.0.0.1", Assert.Single(gateway.Joined).Player.RemoteIp);
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }

    // ------------------------------------------------------------ verificações

    /// <summary>
    /// PROJ-01 e PROJ-02 no JSON recebido pelo cliente S: carta fechada de outro assento só com <c>faceUp</c>;
    /// <c>slot</c> só de S; <c>yourCards</c> = as cartas reais de S naquela mão; <c>total</c>/<c>busted</c>/<c>rank</c>
    /// só no <c>ShowdownRevealed</c>; todo payload bate com o contrato.
    /// </summary>
    private static void AssertNoLeaks(AppHost host, GameClient c)
    {
        var me = c.Seat!.Value;
        // Lote que distribui as cartas termina em ChoosingReveal: o estado do lote tem o handId da mão.
        var dealt = host.Sink.Updates
            .SelectMany(u => u.Events.OfType<CardsDealt>().Select(d => (u.State.Hand!.HandId, d)))
            .ToDictionary(x => x.HandId, x => x.d.Hands.FirstOrDefault(h => h.Seat == me));

        foreach (var e in c.Received)
        {
            var type = GameClient.Type(e);
            if (type is EventTypes.SessionReplaced) continue;
            var payload = e.GetProperty("payload");

            FrameChecks.Walk(payload, null, (obj, owner) =>
            {
                var mine = owner is null || owner == me; // sem dono = yourCards (conferido abaixo)
                if (obj.TryGetProperty("faceUp", out var faceUp) && faceUp.ValueKind == JsonValueKind.False && !mine)
                    Assert.True(obj.EnumerateObject().Select(x => x.Name).SequenceEqual(["faceUp"]),
                        $"PROJ-01: {c.UserId} viu carta fechada do assento {owner} em {type}: {obj.GetRawText()}");
                if (obj.TryGetProperty("slot", out _))
                    Assert.True(mine, $"PROJ-01: {c.UserId} viu slot do assento {owner} em {type}");
            });

            if (type == EventTypes.CardsDealt && payload.GetProperty("yourCards") is { ValueKind: JsonValueKind.Array } yours)
            {
                var truth = dealt[e.GetProperty("handId").GetGuid()];
                Assert.False(truth.Cards.IsDefaultOrEmpty, $"{c.UserId} recebeu yourCards sem estar na mão");
                Assert.Equal(truth.Cards.Select(x => (int)x.Value), yours.EnumerateArray().Select(x => x.GetProperty("value").GetInt32()));
            }

            if (type != EventTypes.ShowdownRevealed)
                foreach (var key in SettlementKeys)
                    Assert.DoesNotContain(key, e.GetRawText(), StringComparison.Ordinal);

            FrameChecks.AssertMatchesContract(new OutboundFrame(FrameRecipient.Group.Instance, type, GameClient.Version(e), e));
        }
    }

    /// <summary>Depois do 1º snapshot, as versões aplicadas sobem de 1 em 1 (sem buraco nem repetição).</summary>
    private static void AssertContiguous(GameClient c)
    {
        var applied = c.Applied;
        Assert.Equal(EventTypes.TableSnapshot, GameClient.Type(applied[0]));
        for (var i = 1; i < applied.Count; i++)
            Assert.True(GameClient.Version(applied[i]) == GameClient.Version(applied[i - 1]) + 1,
                $"{c.UserId}: versão {GameClient.Version(applied[i - 1])} seguida de {GameClient.Version(applied[i])} ({GameClient.Type(applied[i])})");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}
