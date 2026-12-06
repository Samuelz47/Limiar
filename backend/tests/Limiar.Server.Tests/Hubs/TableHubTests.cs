using System.Net;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Contracts.Private;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using ContractBetAction = Limiar.Contracts.BetAction;
using ContractHitDecision = Limiar.Contracts.HitDecision;
using EngineBetAction = Limiar.Engine.Betting.BetAction;
using EngineHitDecision = Limiar.Engine.Hand.HitDecision;

namespace Limiar.Server.Tests.Hubs;

/// <summary>TableHub ponta a ponta com cliente SignalR real (WebSocket em memória). docs/03 §3, docs/04 A1 e HUB-01..03.</summary>
public sealed class TableHubTests
{
    private static readonly Guid HandId = Guid.Parse("6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f");
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static PlaceBetCommand Bet(string tableId = "tbl_A", Guid? commandId = null) =>
        new(commandId ?? Guid.NewGuid(), tableId, HandId, 57, ContractBetAction.Raise, 120);

    // ---- Auth ----

    [Fact]
    public async Task Without_token_negotiate_is_401()
    {
        await using var host = await HubTestHost.StartAsync();
        var res = await host.Server.CreateClient().PostAsync($"{TableHub.Path}/negotiate?negotiateVersion=1&pv=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task With_invalid_token_negotiate_is_401()
    {
        await using var host = await HubTestHost.StartAsync();
        var res = await host.Server.CreateClient().PostAsync(
            $"{TableHub.Path}/negotiate?negotiateVersion=1&pv=1&access_token=nao.e.jwt", null);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Token_in_query_string_authenticates_negotiate()
    {
        await using var host = await HubTestHost.StartAsync();
        var res = await host.Server.CreateClient().PostAsync(
            $"{TableHub.Path}/negotiate?negotiateVersion=1&pv=1&access_token={host.Token("u1")}", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    // ---- HUB-01 ----

    [Fact]
    public async Task HUB01_command_for_another_table_is_NOT_SEATED_and_logged_as_security()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1", "tbl_A");
        var c = await host.ConnectAsync("u1");

        var ack = await c.InvokeAsync<CommandAck>("PlaceBet", Bet("tbl_B"));

        Assert.False(ack.Ok);
        Assert.Equal(ErrorCodes.NotSeated, ack.Error!.Code);
        Assert.Empty(host.Gateway.Submitted);
        var log = Assert.Single(host.Logs.Entries, e => e.EventId.Id == HubLog.TableMismatchId.Id);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal(typeof(TableHub).FullName, log.Category);
        Assert.Contains("u1", log.Message);
        Assert.Contains("tbl_B", log.Message);
        Assert.Contains("tbl_A", log.Message);
    }

    [Fact]
    public async Task HUB01_unseated_user_gets_NOT_SEATED_on_every_table_command()
    {
        await using var host = await HubTestHost.StartAsync();
        var c = await host.ConnectAsync("u1");

        var acks = new[]
        {
            await c.InvokeAsync<CommandAck>("PlaceBet", Bet()),
            await c.InvokeAsync<CommandAck>("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), "tbl_A", HandId, 1, ContractHitDecision.Hit)),
            await c.InvokeAsync<CommandAck>("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), "tbl_A", HandId, 1)),
            await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), "tbl_A")),
            await c.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), "tbl_A", 400)),
        };

        Assert.All(acks, a => Assert.Equal(ErrorCodes.NotSeated, a.Error?.Code));
        Assert.Equal(0, host.Gateway.EffectCalls);
        Assert.Equal(5, host.Logs.Entries.Count(e => e.EventId.Id == HubLog.TableMismatchId.Id));
    }

    // ---- HUB-02 ----

    [Fact]
    public async Task HUB02_same_commandId_twice_returns_same_ack_and_applies_once()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");
        var cmd = Bet();

        var first = await c.InvokeAsync<CommandAck>("PlaceBet", cmd);
        var second = await c.InvokeAsync<CommandAck>("PlaceBet", cmd);

        Assert.True(first.Ok);
        Assert.Equal(first, second);
        Assert.Single(host.Gateway.Submitted);

        var other = await c.InvokeAsync<CommandAck>("PlaceBet", cmd with { CommandId = Guid.NewGuid() });
        Assert.True(other.Ok);
        Assert.NotEqual(first.StateVersion, other.StateVersion);
        Assert.Equal(2, host.Gateway.Submitted.Count);
    }

    [Fact]
    public async Task HUB02_same_failed_ack_is_also_repeated_without_reapplying()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        host.Gateway.NextResult = () => GatewayResult.Fail(ErrorCodes.StaleTurn);
        var c = await host.ConnectAsync("u1");
        var cmd = Bet();

        var first = await c.InvokeAsync<CommandAck>("PlaceBet", cmd);
        host.Gateway.NextResult = null; // se reaplicasse, viraria sucesso
        var second = await c.InvokeAsync<CommandAck>("PlaceBet", cmd);

        Assert.Equal(ErrorCodes.StaleTurn, first.Error!.Code);
        Assert.Equal(first, second);
        Assert.Equal(1, host.Gateway.EffectCalls);
    }

    /// <summary>
    /// Reconexão com comando em voo (M2-T6: a 2ª conexão do mesmo usuário substitui a 1ª, 03 §3.1): o app repete o
    /// mesmo <c>commandId</c> pela conexão nova e o efeito acontece uma vez só, com o ack do original.
    /// </summary>
    [Fact]
    public async Task HUB02_duplicate_resent_after_reconnect_applies_once()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        host.Gateway.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = await host.ConnectAsync("u1");
        var cmd = Bet();

        var ta = a.InvokeAsync<CommandAck>("PlaceBet", cmd);
        await WaitUntil(() => host.Gateway.EffectCalls >= 1);
        var b = await host.ConnectAsync("u1"); // substitui a (SessionReplaced + fechamento)
        var tb = b.InvokeAsync<CommandAck>("PlaceBet", cmd);
        await Task.Delay(100); // dá tempo de a segunda chegar ao hub
        host.Gateway.Gate.SetResult();
        var ack = await tb.WaitAsync(Wait);

        Assert.True(ack.Ok);
        Assert.Equal(cmd.CommandId, ack.CommandId);
        Assert.Equal(1, host.Gateway.EffectCalls);
        Assert.Single(host.Gateway.Submitted);
        await Assert.ThrowsAnyAsync<Exception>(() => ta.WaitAsync(Wait)); // a conexão antiga foi fechada
    }

    [Fact]
    public async Task HUB02_commandId_is_scoped_by_user()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        host.Gateway.Seat("u2", seat: 1);
        var c1 = await host.ConnectAsync("u1");
        var c2 = await host.ConnectAsync("u2");
        var cmd = Bet();

        Assert.True((await c1.InvokeAsync<CommandAck>("PlaceBet", cmd)).Ok);
        Assert.True((await c2.InvokeAsync<CommandAck>("PlaceBet", cmd)).Ok);

        Assert.Equal(2, host.Gateway.Submitted.Count);
    }

    [Fact]
    public async Task HUB02_after_60s_the_commandId_is_executed_again()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");
        var cmd = Bet();

        var first = await c.InvokeAsync<CommandAck>("PlaceBet", cmd);
        host.Time.Advance(TimeSpan.FromSeconds(59.9));
        Assert.Equal(first, await c.InvokeAsync<CommandAck>("PlaceBet", cmd));
        host.Time.Advance(TimeSpan.FromSeconds(0.2));
        var later = await c.InvokeAsync<CommandAck>("PlaceBet", cmd);

        Assert.NotEqual(first, later);
        Assert.Equal(2, host.Gateway.Submitted.Count);
    }

    // ---- HUB-03 ----

    [Fact]
    public async Task HUB03_50_commands_in_1s_are_RATE_LIMITED_and_the_3rd_excess_disconnects()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", handlers: h => h.Closed += ex => { closed.TrySetResult(ex); return Task.CompletedTask; });
        await c.StartAsync();

        // O relógio do host está parado: os 50 comandos caem no mesmo segundo.
        var acks = new List<CommandAck>();
        var failed = 0;
        for (var i = 0; i < 50; i++)
        {
            try { acks.Add(await c.InvokeAsync<CommandAck>("PlaceBet", Bet())); }
            catch (Exception) { failed++; }
        }

        Assert.True(acks.Take(10).All(a => a.Ok));
        Assert.InRange(acks.Count, 12, 13); // a 13ª pode não chegar: a conexão é abortada junto
        Assert.All(acks.Skip(10), a => Assert.Equal(ErrorCodes.RateLimited, a.Error?.Code));
        Assert.Equal(50 - acks.Count, failed);
        Assert.Equal(10, host.Gateway.Submitted.Count);
        await closed.Task.WaitAsync(Wait);
        Assert.Equal(HubConnectionState.Disconnected, c.State);
        Assert.Contains(host.Logs.Entries, e => e.EventId.Id == HubLog.RateLimitDisconnectId.Id && e.Message.Contains("u1"));
    }

    [Fact]
    public async Task HUB03_excesses_spread_over_more_than_60s_do_not_disconnect()
    {
        await using var host = await HubTestHost.StartAsync();
        var c = await host.ConnectAsync("u1");

        for (var round = 0; round < 4; round++)
        {
            for (var i = 0; i < 10; i++) Assert.True((await c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(0))).Ok);
            var limited = await c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(0));
            Assert.Equal(ErrorCodes.RateLimited, limited.Error?.Code);
            host.Time.Advance(TimeSpan.FromSeconds(31)); // 2 excessos, no máximo, em qualquer janela de 60 s
        }

        Assert.Equal(HubConnectionState.Connected, c.State);
    }

    // ---- CLIENT_OUTDATED ----

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CLIENT_OUTDATED_old_pv_receives_ClientOutdated_and_is_closed(int pv)
    {
        await using var host = await HubTestHost.StartAsync();
        var evt = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", pv, h =>
        {
            h.On<JsonElement>(TableHub.ClientEventMethod, e => evt.TrySetResult(e));
            h.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        });

        await c.StartAsync();
        var e = await evt.Task.WaitAsync(Wait);
        await closed.Task.WaitAsync(Wait);

        Assert.Equal(EventTypes.ClientOutdated, e.GetProperty("type").GetString());
        Assert.Equal(1_796_320_800_000, e.GetProperty("serverTime").GetInt64());
        Assert.Equal(HubConnectionState.Disconnected, c.State);
        Assert.Contains(host.Logs.Entries, l => l.EventId.Name == "ClientOutdated");
    }

    [Fact]
    public async Task CLIENT_OUTDATED_min_version_comes_from_options()
    {
        await using var host = await HubTestHost.StartAsync(o => o.MinProtocolVersion = 2);
        var evt = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", pv: 1, h => h.On<JsonElement>(TableHub.ClientEventMethod, e => evt.TrySetResult(e)));

        await c.StartAsync();

        Assert.Equal(EventTypes.ClientOutdated, (await evt.Task.WaitAsync(Wait)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Current_pv_stays_connected()
    {
        await using var host = await HubTestHost.StartAsync();
        var c = await host.ConnectAsync("u1", pv: ProtocolInfo.ProtocolVersion);
        var ack = await c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(1));
        Assert.True(ack.Ok);
        Assert.Equal(HubConnectionState.Connected, c.State);
    }

    // ---- Validação estrita de JSON (04 A1, regra 4) ----

    public static TheoryData<string, object> InvalidPayloads()
    {
        var id = Guid.NewGuid();
        return new TheoryData<string, object>
        {
            // propriedade extra (assento vindo do cliente, 04 A1 regra 5)
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", handId = HandId, turnId = 57, action = "raise", amount = 120, seat = 3 } },
            // tipo errado
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", handId = HandId, turnId = "57", action = "raise", amount = 120 } },
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", handId = HandId, turnId = 57, action = "raise", amount = 120.5 } },
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", handId = HandId, turnId = 57, action = "raise", amount = "120" } },
            // enum fora do contrato / por número
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", handId = HandId, turnId = 57, action = "shove" } },
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", handId = HandId, turnId = 57, action = 3 } },
            // obrigatório ausente / null
            { "PlaceBet", new { commandId = id, tableId = "tbl_A", turnId = 57, action = "call" } },
            { "HitOrStay", new { commandId = id, tableId = (string?)null, handId = HandId, turnId = 1, decision = "hit" } },
            { "ChooseReveal", new { commandId = id, tableId = "tbl_A", handId = HandId, slot = 1, value = 7 } },
            { "LeaveTable", new { commandId = "nao-e-guid", tableId = "tbl_A" } },
            { "Rebuy", new { commandId = id, tableId = "tbl_A", amount = 400, total = 1000 } },
            { "JoinMatchmaking", new { commandId = id, tier = "rookie", buyIn = 600, userId = "outro" } },
            { "CancelMatchmaking", new { commandId = Guid.Empty } },
            { "Resync", new { tableId = "tbl_A", stateVersion = 1 } },
            { "SyncClock", new { clientTime = "agora" } },
        };
    }

    [Theory]
    [MemberData(nameof(InvalidPayloads))]
    public async Task Invalid_json_is_refused_without_touching_the_table(string method, object payload)
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<JsonElement>(method, payload));

        Assert.Equal(0, host.Gateway.EffectCalls);
        Assert.Equal(HubConnectionState.Connected, c.State);
        Assert.True((await c.InvokeAsync<CommandAck>("PlaceBet", Bet())).Ok); // a conexão segue útil
    }

    [Fact]
    public async Task Valid_raw_json_with_omitted_amount_is_accepted()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        var ack = await c.InvokeAsync<CommandAck>("PlaceBet",
            new { commandId = Guid.NewGuid(), tableId = "tbl_A", handId = HandId, turnId = 57, action = "allIn" });

        Assert.True(ack.Ok);
        var (_, cmd, _) = Assert.Single(host.Gateway.Submitted);
        Assert.Equal(new PlayHand(new PlaceBet(0, 57, EngineBetAction.AllIn, null)), cmd);
    }

    // ---- Tradução comando ↔ mesa ----

    [Fact]
    public async Task Commands_are_translated_with_seat_from_server_never_from_payload()
    {
        await using var host = await HubTestHost.StartAsync();
        var seat = host.Gateway.Seat("u1", "tbl_A", seat: 4);
        var c = await host.ConnectAsync("u1");

        Assert.True((await c.InvokeAsync<CommandAck>("PlaceBet", Bet())).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), "tbl_A", HandId, 63, ContractHitDecision.Stay))).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), "tbl_A", HandId, 2))).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), "tbl_A", 400))).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), "tbl_A"))).Ok);

        var submitted = host.Gateway.Submitted.ToArray();
        Assert.All(submitted, s => Assert.Equal(seat, s.Seat));
        Assert.Equal(
            new (TableCommand, Guid?)[]
            {
                (new PlayHand(new PlaceBet(4, 57, EngineBetAction.Raise, 120)), HandId),
                (new PlayHand(new HitOrStay(4, 63, EngineHitDecision.Stay)), HandId),
                (new PlayHand(new ChooseReveal(4, 2)), HandId),
                (new Rebuy(4, 400), null),
                (new LeaveTable(4), null),
            },
            submitted.Select(s => (s.Command, s.HandId)).ToArray());
    }

    [Theory]
    [InlineData(ContractBetAction.Check, EngineBetAction.Check)]
    [InlineData(ContractBetAction.Call, EngineBetAction.Call)]
    [InlineData(ContractBetAction.Bet, EngineBetAction.Bet)]
    [InlineData(ContractBetAction.Raise, EngineBetAction.Raise)]
    [InlineData(ContractBetAction.AllIn, EngineBetAction.AllIn)]
    [InlineData(ContractBetAction.Fold, EngineBetAction.Fold)]
    public async Task Every_bet_action_maps_to_the_engine(ContractBetAction action, EngineBetAction expected)
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        await c.InvokeAsync<CommandAck>("PlaceBet", Bet() with { Action = action, Amount = null });

        var cmd = Assert.IsType<PlayHand>(Assert.Single(host.Gateway.Submitted).Command);
        Assert.Equal(expected, Assert.IsType<PlaceBet>(cmd.Command).Action);
    }

    [Fact]
    public async Task Gateway_errors_become_ack_codes_and_unknown_codes_become_WRONG_PHASE()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        foreach (var code in ErrorCodes.All)
        {
            host.Gateway.NextResult = () => GatewayResult.Fail(code);
            var ack = await c.InvokeAsync<CommandAck>("PlaceBet", Bet());
            Assert.False(ack.Ok);
            Assert.Equal(code, ack.Error!.Code);
            Assert.False(string.IsNullOrWhiteSpace(ack.Error.Message));
            host.Time.Advance(TimeSpan.FromSeconds(1)); // fora do rate limit
        }

        host.Gateway.NextResult = () => GatewayResult.Fail("SOMETHING_ELSE");
        var unknown = await c.InvokeAsync<CommandAck>("PlaceBet", Bet());
        Assert.Equal(ErrorCodes.WrongPhase, unknown.Error!.Code);
        Assert.Contains(host.Logs.Entries, e => e.EventId.Name == "UnknownErrorCode");
    }

    [Fact]
    public void GatewayResult_FromTable_uses_the_engine_error_mapping()
    {
        var state = TableState.Create(new TableConfig(10, 200, 1000));

        Assert.Equal(GatewayResult.Success(7), GatewayResult.FromTable(new TableResult(state, [], null), 7));
        Assert.Equal(ErrorCodes.NotSeated, GatewayResult.FromTable(new TableResult(state, [], TableError.NotSeated), 7).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidBuyIn, GatewayResult.FromTable(new TableResult(state, [], TableError.InvalidBuyIn), 7).ErrorCode);
        Assert.Equal(ErrorCodes.StaleTurn,
            GatewayResult.FromTable(new TableResult(state, [], TableError.Hand, EngineError.StaleTurn), 7).ErrorCode);
        Assert.Equal(ErrorCodes.IllegalAction,
            GatewayResult.FromTable(new TableResult(state, [], TableError.Hand, EngineError.IllegalAction), 7).ErrorCode);
    }

    // ---- Matchmaking ----

    [Fact]
    public async Task JoinMatchmaking_uses_identity_from_token()
    {
        await using var host = await HubTestHost.StartAsync();
        var c = await host.ConnectAsync("u1");
        var cmd = new JoinMatchmakingCommand(Guid.NewGuid(), "rookie", 600);

        Assert.True((await c.InvokeAsync<CommandAck>("JoinMatchmaking", cmd)).Ok);
        Assert.True((await c.InvokeAsync<CommandAck>("JoinMatchmaking", cmd)).Ok); // idempotente
        Assert.True((await c.InvokeAsync<CommandAck>("CancelMatchmaking", new CancelMatchmakingCommand(Guid.NewGuid()))).Ok);

        var (player, tier, buyIn) = Assert.Single(host.Gateway.Joined);
        Assert.Equal("u1", player.UserId);
        Assert.Equal("dev-u1", player.DisplayName);
        Assert.Equal(("rookie", 600L), (tier, buyIn));
        Assert.Equal("u1", Assert.Single(host.Gateway.Cancelled).UserId);
    }

    [Fact]
    public async Task JoinMatchmaking_refusal_is_returned_as_ack()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.NextResult = () => GatewayResult.Fail(ErrorCodes.InsufficientBalance);
        var c = await host.ConnectAsync("u1");

        var ack = await c.InvokeAsync<CommandAck>("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), "rookie", 600));

        Assert.Equal(ErrorCodes.InsufficientBalance, ack.Error!.Code);
    }

    // ---- Resync / SyncClock ----

    [Fact]
    public async Task Resync_returns_the_snapshot_as_payload()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        var ack = await c.InvokeAsync<CommandAck<EventEnvelope<TableSnapshotPayload>>>("Resync", new ResyncCommand("tbl_A"));

        Assert.True(ack.Ok);
        Assert.Equal(EventTypes.TableSnapshot, ack.Payload!.Type);
        Assert.Equal("tbl_A", ack.Payload.TableId);
        Assert.Equal(1842, ack.StateVersion);
    }

    [Fact]
    public async Task Resync_of_another_table_is_NOT_SEATED_and_logged()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1", "tbl_A");
        var c = await host.ConnectAsync("u1");

        var ack = await c.InvokeAsync<CommandAck<EventEnvelope<TableSnapshotPayload>>>("Resync", new ResyncCommand("tbl_B"));

        Assert.False(ack.Ok);
        Assert.Null(ack.Payload);
        Assert.Equal(ErrorCodes.NotSeated, ack.Error!.Code);
        Assert.Contains(host.Logs.Entries, e => e.EventId.Id == HubLog.TableMismatchId.Id);
    }

    [Fact]
    public async Task SyncClock_returns_server_time()
    {
        await using var host = await HubTestHost.StartAsync();
        var c = await host.ConnectAsync("u1");
        host.Time.Advance(TimeSpan.FromMilliseconds(123));

        var ack = await c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(42));

        Assert.True(ack.Ok);
        Assert.Equal(1_796_320_800_123, ack.Payload!.ServerTime);
    }

    // ---- Hardening do hub (revisão M2-T12) ----

    [Fact]
    public async Task SEC_T12_04_malformed_commands_count_in_the_rate_limit_and_are_not_logged_per_call()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", handlers: h => h.Closed += ex => { closed.TrySetResult(ex); return Task.CompletedTask; });
        await c.StartAsync();

        // Relógio parado: tudo no mesmo segundo. Alterna commandId vazio e payload nulo.
        var invalid = 0;
        var acks = new List<CommandAck>();
        var dropped = 0;
        for (var i = 0; i < 200; i++)
        {
            try
            {
                acks.Add(i % 2 == 0
                    ? await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.Empty, "tbl_A"))
                    : await c.InvokeAsync<CommandAck>("LeaveTable", (object?)null));
            }
            catch (HubException) { invalid++; }
            catch (Exception) { dropped++; } // conexão já fechada pelo rate limit
        }

        Assert.Equal(10, invalid); // só os 10 tokens do segundo chegam à validação
        Assert.InRange(acks.Count, 2, 3); // 3º excesso fecha a conexão (o ack dele pode não chegar)
        Assert.All(acks, a => Assert.Equal(ErrorCodes.RateLimited, a.Error?.Code));
        await closed.Task.WaitAsync(Wait);
        Assert.Equal(HubConnectionState.Disconnected, c.State);
        Assert.Equal(200 - invalid - acks.Count, dropped);
        Assert.Equal(0, host.Gateway.EffectCalls);

        var hubLogs = host.Logs.Entries.Where(e => e.Category == typeof(TableHub).FullName).ToList();
        Assert.All(hubLogs.Where(e => e.EventId.Id == 4105), e => Assert.Equal(LogLevel.Debug, e.Level));
        // Information/Warning: só o fechamento por rate limit, não uma linha por comando.
        var loud = Assert.Single(hubLogs, e => e.Level >= LogLevel.Information);
        Assert.Equal(HubLog.RateLimitDisconnectId.Id, loud.EventId.Id);
    }

    [Fact]
    public async Task SEC_T12_04_huge_client_tableId_is_hashed_in_the_security_log()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1", "tbl_A");
        var c = await host.ConnectAsync("u1");
        var huge = new string('x', 3000) + "\nSegurança: forjado";

        var ack = await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), huge));
        Assert.Equal(ErrorCodes.NotSeated, ack.Error!.Code);

        var log = Assert.Single(host.Logs.Entries, e => e.EventId.Id == HubLog.TableMismatchId.Id);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.DoesNotContain("xxxxxxxx", log.Message);
        Assert.DoesNotContain("\n", log.Message);
        Assert.Contains($"sha256:", log.Message);
        Assert.Contains($"(len={huge.Length})", log.Message);
        Assert.True(log.Message.Length < 300, log.Message);
        Assert.Equal(HubLog.ClientValue(huge), HubLog.ClientValue(huge)); // determinístico: correlaciona linhas
        Assert.Equal("tbl_B-1", HubLog.ClientValue("tbl_B-1")); // id normal sai como está
    }

    [Fact]
    public async Task SEC_T12_07_Resync_in_flight_on_a_replaced_connection_is_refused()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var replaced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = host.Build("u1", handlers: h => h.On<JsonElement>(TableHub.ClientEventMethod, e =>
        {
            if (e.GetProperty("type").GetString() == EventTypes.SessionReplaced) replaced.TrySetResult();
        }));
        await old.StartAsync();
        host.Gateway.SnapshotGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = old.InvokeAsync<CommandAck<EventEnvelope<TableSnapshotPayload>>>("Resync", new ResyncCommand("tbl_A"));
        await WaitUntil(() => host.Gateway.SnapshotCalls == 1);
        await host.ConnectAsync("u1"); // substitui a conexão antiga
        await replaced.Task.WaitAsync(Wait); // o OnConnectedAsync da nova já rodou
        host.Gateway.SnapshotGate.SetResult();

        try
        {
            var ack = await pending.WaitAsync(Wait);
            Assert.Fail($"Resync da conexão substituída respondeu: ok={ack.Ok}");
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.FailException) { } // recusado ou conexão já fechada
        await WaitUntil(() => host.Logs.Entries.Any(e => e.EventId.Id == 4106));
        await WaitUntil(() => old.State == HubConnectionState.Disconnected);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(10);
        }
    }
}
