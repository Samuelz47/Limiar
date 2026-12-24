using Limiar.Bots;
using Limiar.Contracts;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.HeadlessClient;
using Limiar.Server.Tests.Integration;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;

namespace Limiar.Server.Tests.Headless;

/// <summary>
/// M2-T10 (modo rápido do CI): clientes headless (<see cref="HeadlessPlayer"/>) contra o <c>Program</c> real em
/// memória, com relógio virtual. Cada um joga só com o que recebe pelo SignalR (snapshot + eventos), decide com a
/// <see cref="BotPolicy"/> e confere, a cada decisão, que o modelo por eventos bate com o snapshot do <c>Resync</c>.
/// O modo completo (50 clientes × 500 mãos, relógio real) roda pela linha de comando do
/// <c>Limiar.HeadlessClient</c> contra um servidor de verdade.
/// </summary>
public sealed class HeadlessPlayerTests
{
    private static readonly BotParameters Parameters =
        BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    private static readonly BotProfile[] Profiles = [BotProfile.Conservative, BotProfile.Aggressive, BotProfile.Bluffer];

    private sealed class Rig : IAsyncDisposable
    {
        private readonly List<HeadlessPlayer> _players = [];

        public Rig(ulong seed, int verifyEvery = 1, Action<string, double>? onLatency = null)
        {
            Host = new AppHost(seed);
            Options = new HeadlessOptions { VerifyEvery = verifyEvery, ReconnectBackoffMs = [0, 50, 100], MinSpacingMs = 0, OnLatency = onLatency };
        }

        public AppHost Host { get; }
        public HeadlessOptions Options { get; }
        public HeadlessStats Stats { get; } = new();
        public IReadOnlyList<HeadlessPlayer> Players => _players;

        public async Task SeatAsync(int count)
        {
            var policy = new BotPolicy(Parameters);
            for (var i = 0; i < count; i++)
            {
                var userId = $"hc{i}";
                var player = new HeadlessPlayer(
                    userId, () => Task.FromResult(Host.BuildConnection(userId)), policy, Profiles[i % Profiles.Length],
                    SHA256.HashData(Encoding.UTF8.GetBytes($"test-{i}")), Options, Stats, i);
                _players.Add(player);
                await player.StartAsync();
                await player.JoinAsync();
            }
        }

        /// <summary>Espera o sistema parar com o relógio parado (comandos, Resync e reconexões terminados).</summary>
        public async Task SettleAsync()
        {
            var stable = 0;
            long last = -1;
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                await Host.Matchmaker.SyncAsync();
                foreach (var t in Host.Tables.Tables)
                {
                    try { await t.Actor.InvokeAsync(_ => 0); }
                    catch (ObjectDisposedException) { }
                }
                var count = _players.Sum(p => p.Received);
                var busy = _players.Any(p => p.Busy) || SomeoneMustAct() || FrameInFlight();
                stable = !busy && count == last ? stable + 1 : 0;
                if (stable >= 3) return;
                last = count;
                await Task.Delay(15);
            }
            throw new TimeoutException($"Sistema não parou: {Describe()}");
        }

        /// <summary>Avança o relógio virtual de prazo em prazo até <paramref name="done"/>.</summary>
        public async Task RunUntilAsync(Func<bool> done, int maxSteps = 2_000)
        {
            for (var step = 0; step < maxSteps; step++)
            {
                await SettleAsync();
                if (done()) return;
                var due = Host.Clock.NextDueMs ?? throw new InvalidOperationException($"Nada agendado: {Describe()}");
                Host.Clock.AdvanceTo(due);
            }
            throw new InvalidOperationException($"Condição não atingida em {maxSteps} passos: {Describe()}");
        }

        /// <summary>
        /// A mesa já publicou uma versão que um cliente sentado ainda não recebeu. Sem isto, com a máquina lenta, o relógio
        /// pulava para o prazo com o <c>TurnStarted</c> a caminho e o cliente agia atrasado (<c>NOT_YOUR_TURN</c>).
        /// </summary>
        private bool FrameInFlight() => Host.Tables.Tables.Any(t =>
        {
            var version = t.Actor.Current.StateVersion;
            return _players.Any(p => p.Seated && p.TableId == t.Actor.TableId && p.LastArrived < version);
        });

        private bool SomeoneMustAct()
        {
            foreach (var t in Host.Tables.Tables)
            {
                var state = t.Actor.Current.State;
                if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) continue;
                IEnumerable<int> owed = hand.Phase switch
                {
                    HandPhase.ChoosingReveal => hand.ActionOrder.Where(s => hand.Players[s].ChosenSlot is null),
                    HandPhase.Betting or HandPhase.HitOrStay when hand.ToActSeat is { } s => [s],
                    _ => [],
                };
                foreach (var seat in owed)
                    if (t.Seats[seat]?.UserId is { } user && _players.Any(p => p.UserId == user && p.OwesAction))
                        return true;
            }
            return false;
        }

        public string Describe() => string.Join(" | ", _players.Select(p =>
            $"{p.UserId}: seat={p.Seat} v{p.LastVersion} recv={p.Received} busy={p.Busy} owes={p.OwesAction} dec={p.Decisions} " +
            $"err=[{string.Join(",", p.Errors.Take(3))}]"));

        public void AssertClean(int minDecisionsEach = 1)
        {
            foreach (var p in _players)
            {
                Assert.True(p.Errors.Count == 0, $"{p.UserId}: erros: {string.Join(" | ", p.Errors.Take(5))}");
                Assert.True(p.Fallbacks.Count == 0, $"{p.UserId}: BOT_FALLBACK: {string.Join(" | ", p.Fallbacks.Take(3))}");
                Assert.True(p.Desyncs.Count == 0, $"{p.UserId}: dessincronizou: {string.Join("\n", p.Desyncs.Take(3))}");
                Assert.Equal(0, p.LateSkips);
                Assert.True(p.Decisions >= minDecisionsEach, $"{p.UserId}: só {p.Decisions} decisões");
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var p in _players) await p.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task Six_headless_clients_play_hands_with_no_errors_and_snapshots_that_match()
    {
        await using var rig = new Rig(seed: 11);
        await rig.SeatAsync(6);

        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= 30);

        rig.AssertClean(minDecisionsEach: 20);
        Assert.Equal(6, rig.Players.Count(p => p.Seated));
        Assert.Single(rig.Host.Tables.Tables);
        Assert.All(rig.Players, p => Assert.True(p.VerifyChecks >= 5, $"{p.UserId}: só {p.VerifyChecks} conferências de snapshot"));
        Assert.All(rig.Players, p => Assert.Equal(0, p.Resyncs)); // sem perda de frame, nenhum Resync espontâneo
        Assert.All(rig.Players, p => Assert.Equal(0, p.UnexpectedDisconnects));

        // Todos terminaram com a mesma versão (nenhum perdeu evento) e com os stacks que o servidor tem.
        await rig.SettleAsync();
        Assert.Single(rig.Players.Select(p => p.LastVersion).Distinct());
    }

    /// <summary>
    /// M4-T14 (04 B4): o gancho de latência mede cada ação duas vezes, envio → ack e envio → evento público do próprio
    /// assento, sem mudar o jogo. Toda ação aceita tem o seu evento, então as duas contagens batem com as decisões.
    /// </summary>
    [Fact]
    public async Task Latency_hook_measures_every_action_to_its_ack_and_to_its_own_event()
    {
        var samples = new System.Collections.Concurrent.ConcurrentQueue<(string Metric, double Ms)>();
        await using var rig = new Rig(seed: 41, verifyEvery: 0, onLatency: (m, ms) => samples.Enqueue((m, ms)));
        await rig.SeatAsync(6);
        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= 10);
        await rig.SettleAsync();

        rig.AssertClean();
        var decisions = rig.Players.Sum(p => p.Decisions);
        Assert.Equal(decisions, samples.Count(s => s.Metric == "ack"));
        Assert.Equal(decisions, samples.Count(s => s.Metric == "event"));
        Assert.All(samples, s => Assert.InRange(s.Ms, 0, 10_000));
        Assert.Equal(["ack", "event"], samples.Select(s => s.Metric).Distinct().Order());
    }

    [Fact]
    public async Task A_lost_frame_makes_the_client_resync_and_keep_playing()
    {
        await using var rig = new Rig(seed: 21);
        await rig.SeatAsync(6);
        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= 4);

        var victim = rig.Players[2];
        victim.DropVersion(victim.LastVersion + 1);
        var before = rig.Stats.HandsCompleted;
        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= before + 8);

        rig.AssertClean();
        Assert.True(victim.Resyncs >= 1, "o buraco de versão devia ter chamado Resync");
        Assert.Equal(0, rig.Players.Where(p => p != victim).Sum(p => p.Resyncs));
        await rig.SettleAsync();
        Assert.Single(rig.Players.Select(p => p.LastVersion).Distinct());
    }

    [Fact]
    public async Task A_dropped_connection_reconnects_gets_the_snapshot_and_keeps_playing()
    {
        await using var rig = new Rig(seed: 31);
        await rig.SeatAsync(6);
        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= 4);

        var victim = rig.Players[4];
        var decisionsBefore = victim.Decisions;
        await victim.DropConnectionAsync();
        var before = rig.Stats.HandsCompleted;
        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= before + 8);

        rig.AssertClean();
        Assert.Equal(1, victim.Reconnects);
        Assert.Equal(0, victim.UnexpectedDisconnects);
        Assert.True(victim.Decisions > decisionsBefore, "depois de reconectar, o cliente voltou a decidir");
        Assert.True(victim.Seated);
        await rig.SettleAsync();
        Assert.Single(rig.Players.Select(p => p.LastVersion).Distinct());
    }

    [Fact]
    public async Task Clients_reconnecting_in_the_middle_of_hands_never_desync()
    {
        await using var rig = new Rig(seed: 41);
        await rig.SeatAsync(6);
        var rng = new Random(5);

        for (var round = 0; round < 6; round++)
        {
            var target = rig.Stats.HandsCompleted + 3;
            await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= target);
            await rig.Players[rng.Next(rig.Players.Count)].DropConnectionAsync();
        }
        await rig.RunUntilAsync(() => rig.Stats.HandsCompleted >= 24);

        rig.AssertClean();
        Assert.Equal(6, rig.Players.Sum(p => p.Reconnects));
        Assert.Equal(0, rig.Players.Sum(p => p.UnexpectedDisconnects));
    }

    [Fact]
    public async Task Locally_signed_token_is_accepted_by_the_server()
    {
        await using var host = new AppHost(3);
        var token = await TokenSource.Signed(AppHost.JwtKey).GetAsync("signed-user");
        var server = host.Server;
        var url = new Uri(server.BaseAddress, $"{Limiar.Server.Hubs.TableHub.Path}?access_token={token}&pv=1");
        await using var connection = new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = (ctx, ct) => new ValueTask<System.Net.WebSockets.WebSocket>(server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct));
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options)
            .Build();
        await connection.StartAsync();

        var ack = await connection.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new Limiar.Contracts.Commands.SyncClockCommand(1));
        Assert.True(ack.Ok);

        var forged = await TokenSource.Signed("another-key-another-key-another-key-0001").GetAsync("intruder");
        await using var rejected = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, $"{Limiar.Server.Hubs.TableHub.Path}?access_token={forged}&pv=1"), o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = (ctx, ct) => new ValueTask<System.Net.WebSockets.WebSocket>(server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct));
            })
            .Build();
        await Assert.ThrowsAnyAsync<Exception>(() => rejected.StartAsync());
    }
}
