using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.HeadlessClient;
using Microsoft.AspNetCore.SignalR.Client;

namespace Limiar.LoadTest;

/// <summary>
/// Cenário de abuso (P-363): poucas contas insistindo enquanto as outras jogam. Os abusadores não entram nas medidas de
/// latência nem nos problemas do headless; cada grupo conta as próprias chamadas e recusas (<see cref="AbuseGroup"/>).
/// <list type="bullet">
/// <item><b>No limite</b>: uma conexão, sentado, ~9,5 chamadas/s sem parar (abaixo de 10/s por conexão e por usuário,
/// 03 §3.3): <c>Resync</c> (o mais caro: snapshot na fila da mesa), <c>PlaceBet</c> fora de hora e <c>JoinMatchmaking</c>
/// com <c>commandId</c> novo (enchem a idempotência), <c>SyncClock</c> e um <c>Rebuy</c> a cada 6 s (o teto de 10/min).
/// Não joga: estoura o turno, é removido por AFK e volta.</item>
/// <item><b>Acima do limite</b>: <c>Resync</c> sem espera; quando a conexão é fechada, reabre na hora, até o limite de
/// conexões por usuário (<c>429</c>), e segue tentando.</item>
/// </list>
/// </summary>
public sealed class AbuseDriver(
    AbuseGroup atLimit, IReadOnlyList<string> atLimitUsers, AbuseGroup flood, IReadOnlyList<string> floodUsers, HeadlessOptions player)
{
    private const int SpacingMs = 105;

    public async Task RunAsync(CancellationToken ct) =>
        await Task.WhenAll(atLimitUsers.Select(u => AtLimitAsync(u, ct)).Concat(floodUsers.Select(u => FloodAsync(u, ct))));

    public object Summary(double seconds) => new
    {
        seconds = Math.Round(seconds, 1),
        atLimit = atLimit.Summary(atLimitUsers.Count, seconds),
        overLimit = flood.Summary(floodUsers.Count, seconds),
    };

    private sealed class Seat
    {
        public volatile string? TableId;
    }

    private static async Task<HubConnection> OpenAsync(AbuseGroup group, string userId, Seat seat, CancellationToken ct)
    {
        var connection = await group.Connector.ConnectAsync(userId);
        connection.On<JsonElement>(HubNames.ClientEventMethod, e =>
        {
            if (e.TryGetProperty("tableId", out var t) && t.GetString() is { Length: > 0 } id) seat.TableId = id;
        });
        await connection.StartAsync(ct);
        return connection;
    }

    private static async Task<bool> CallAsync(AbuseGroup group, HubConnection c, string method, object arg, CancellationToken ct)
    {
        var ack = await c.InvokeAsync<CommandAck>(method, arg, ct);
        group.Count(ack.Ok, ack.Error);
        return ack.Ok;
    }

    private static async Task ResyncAsync(AbuseGroup group, HubConnection c, string tableId, CancellationToken ct)
    {
        var ack = await c.InvokeAsync<CommandAck<JsonElement>>("Resync", new ResyncCommand(tableId), ct);
        group.Count(ack.Ok, ack.Error);
        if (ack.Ok) group.ResyncOk();
    }

    private async Task AtLimitAsync(string userId, CancellationToken ct)
    {
        var seat = new Seat();
        HubConnection? connection = null;
        var clock = Stopwatch.StartNew();
        long nextRebuyMs = 0;
        try
        {
            for (long i = 0; !ct.IsCancellationRequested; i++)
            {
                try
                {
                    if (connection is null || connection.State != HubConnectionState.Connected)
                    {
                        if (connection is not null) { atLimit.Closed(); await connection.DisposeAsync(); connection = null; await Task.Delay(1_000, ct); }
                        connection = await OpenAsync(atLimit, userId, seat, ct);
                        await CallAsync(atLimit, connection, "JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), player.Tier, player.BuyIn), ct);
                    }
                    var table = seat.TableId;
                    if (table is null)
                        await CallAsync(atLimit, connection, "JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), player.Tier, player.BuyIn), ct);
                    else if (clock.ElapsedMilliseconds >= nextRebuyMs)
                    {
                        nextRebuyMs = clock.ElapsedMilliseconds + 6_000;
                        if (await CallAsync(atLimit, connection, "Rebuy", new RebuyCommand(Guid.NewGuid(), table, 10), ct))
                            atLimit.RebuyOk();
                    }
                    else
                        switch (i % 10)
                        {
                            case 1 or 6:
                                await CallAsync(atLimit, connection, "PlaceBet",
                                    new PlaceBetCommand(Guid.NewGuid(), table, Guid.NewGuid(), 1, BetAction.Check, null), ct);
                                break;
                            case 3:
                                await CallAsync(atLimit, connection, "JoinMatchmaking",
                                    new JoinMatchmakingCommand(Guid.NewGuid(), player.Tier, player.BuyIn), ct);
                                break;
                            case 8:
                                var sync = await connection.InvokeAsync<CommandAck<SyncClockResult>>(
                                    "SyncClock", new SyncClockCommand(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ct);
                                atLimit.Count(sync.Ok, sync.Error);
                                break;
                            default:
                                await ResyncAsync(atLimit, connection, table, ct);
                                break;
                        }
                    await Task.Delay(SpacingMs, ct);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    await Task.Delay(1_000, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            await LeaveAsync(connection, seat);
        }
    }

    private async Task FloodAsync(string userId, CancellationToken ct)
    {
        var seat = new Seat();
        HubConnection? connection = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    connection = await OpenAsync(flood, userId, seat, ct);
                    await CallAsync(flood, connection, "JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), player.Tier, player.BuyIn), ct);
                    while (connection.State == HubConnectionState.Connected)
                        await ResyncAsync(flood, connection, seat.TableId ?? "sem-mesa", ct);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // fechada pelo servidor, ou 429 na abertura
                }
                if (connection is not null)
                {
                    flood.Closed();
                    await connection.DisposeAsync();
                    connection = null;
                }
                await Task.Delay(100, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (connection is not null) await connection.DisposeAsync();
        }
    }

    private static async Task LeaveAsync(HubConnection? connection, Seat seat)
    {
        if (connection is null) return;
        try
        {
            await Task.Delay(1_100); // sai da janela de 1 s das chamadas anteriores, senão o LeaveTable é o excesso
            if (seat.TableId is { } table && connection.State == HubConnectionState.Connected)
                await connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), table));
        }
        catch (Exception)
        {
            // melhor esforço: o servidor tira o assento por AFK
        }
        await connection.DisposeAsync();
    }
}

/// <summary>Um grupo de abusadores: a conexão própria e o que ele chamou, teve recusado e teve fechado.</summary>
public sealed class AbuseGroup
{
    private long _calls, _resyncsOk, _rebuysOk, _closed;
    private readonly ConcurrentDictionary<string, int> _codes = new(StringComparer.Ordinal);

    public AbuseGroup(Uri baseAddress, TokenSource tokens, Func<double> nowSec)
    {
        Stats = new RefusalStats(nowSec);
        Connector = new CountingConnector(baseAddress, tokens, Stats);
    }

    public RefusalStats Stats { get; }
    public CountingConnector Connector { get; }

    public void Count(bool ok, ErrorDto? error)
    {
        Interlocked.Increment(ref _calls);
        if (!ok) _codes.AddOrUpdate(error?.Code ?? "?", 1, (_, n) => n + 1);
    }

    public void ResyncOk() => Interlocked.Increment(ref _resyncsOk);
    public void RebuyOk() => Interlocked.Increment(ref _rebuysOk);
    public void Closed() => Interlocked.Increment(ref _closed);

    public object Summary(int accounts, double seconds) => new
    {
        accounts,
        calls = Interlocked.Read(ref _calls),
        callsPerSecond = seconds <= 0 ? 0 : Math.Round(Interlocked.Read(ref _calls) / seconds, 1),
        resyncsOk = Interlocked.Read(ref _resyncsOk),
        rebuysOk = Interlocked.Read(ref _rebuysOk),
        connectionsClosed = Interlocked.Read(ref _closed),
        connectAccepted = Stats.Attempts.Count(a => a.Outcome == ConnectOutcome.Ok),
        connect429 = Stats.Connect429,
        rateLimitedAcks = Stats.RateLimitedAcks,
        rejectedByCode = _codes.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value),
    };
}
