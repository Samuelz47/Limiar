using System.Collections.Concurrent;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Projections;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Tests.Hubs;

/// <summary>
/// <see cref="ClientConnection"/> e <see cref="SignalRFrameDispatcher"/> sem SignalR: ordem por conexão, fila
/// limitada, <c>SessionReplaced</c> como último envelope e a semântica de <see cref="FrameRecipient"/> sobre frames
/// reais de uma mesa de 6 (<see cref="ProjectionTable"/>).
/// </summary>
public sealed class ConnectionLayerTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Connection_sends_in_enqueue_order_one_at_a_time()
    {
        var sink = new Sink { DelayMs = 1 };
        var c = sink.Connection("u1");
        for (var v = 1; v <= 200; v++) Assert.True(c.TryEnqueue(Envelope(v)));

        await sink.WaitForAsync(200);
        Assert.Equal(Enumerable.Range(1, 200).Select(v => (long)v), sink.Versions);
        Assert.Equal(1, sink.MaxConcurrent);
    }

    [Fact]
    public async Task Full_queue_closes_the_slow_connection_instead_of_growing()
    {
        var sink = new Sink { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var c = sink.Connection("u1", capacity: 8);
        var accepted = 0;
        for (var v = 1; v <= 50; v++) if (c.TryEnqueue(Envelope(v))) accepted++;

        Assert.InRange(accepted, 8, 9); // a fila + o que o leitor já tirou e está enviando
        Assert.False(c.IsOpen);
        Assert.Equal(1, sink.Aborts);
        sink.Gate.SetResult();
        await c.Completion.WaitAsync(Wait);
        Assert.True(sink.Versions.Count <= 1); // pendentes descartados
    }

    [Fact]
    public async Task Replace_sends_SessionReplaced_last_then_aborts_and_rejects_everything_after()
    {
        var sink = new Sink();
        var c = sink.Connection("u1");
        Assert.True(c.TryEnqueue(Envelope(1)));
        Assert.True(c.TryEnqueue(Envelope(2)));

        c.Replace(Envelope(0, EventTypes.SessionReplaced));
        Assert.False(c.TryEnqueue(Envelope(3)));
        await c.Completion.WaitAsync(Wait);

        Assert.Equal([1L, 2L, 0L], sink.Versions);
        Assert.Equal(EventTypes.SessionReplaced, sink.Types[^1]);
        Assert.Equal(1, sink.Aborts);
    }

    [Fact]
    public async Task Concurrent_enqueues_never_land_after_SessionReplaced()
    {
        for (var round = 0; round < 50; round++)
        {
            var sink = new Sink();
            var c = sink.Connection("u1");
            using var start = new ManualResetEventSlim();
            var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
            {
                start.Wait();
                for (var v = 1; v <= 100; v++) c.TryEnqueue(Envelope(v));
            })).ToArray();
            start.Set();
            c.Replace(Envelope(0, EventTypes.SessionReplaced));
            await Task.WhenAll(writers);
            await c.Completion.WaitAsync(Wait);
            Assert.Equal(EventTypes.SessionReplaced, sink.Types[^1]);
        }
    }

    [Fact]
    public async Task Registry_replaces_the_previous_connection_of_the_same_user()
    {
        var sink = new Sink();
        var registry = new ConnectionRegistry(new NullHubContext(), TimeProvider.System, NullLogger<ConnectionRegistry>.Instance);
        var first = registry.Register(sink.Connection("u1", id: "c1"));
        var second = registry.Register(sink.Connection("u1", id: "c2"));
        var other = registry.Register(sink.Connection("u2", id: "c3"));

        await first.Completion.WaitAsync(Wait);
        Assert.False(first.IsOpen);
        Assert.True(second.IsOpen && other.IsOpen);
        Assert.Equal([("c1", EventTypes.SessionReplaced)], sink.Sent.Select(s => (s.ConnectionId, s.Type)));
        Assert.True(registry.TryGet("u1", out var current) && ReferenceEquals(current, second));

        registry.Unregister("u1", "c1"); // a antiga caindo depois não derruba a nova
        Assert.True(registry.TryGet("u1", out _));
        registry.Unregister("u1", "c2");
        Assert.False(registry.TryGet("u1", out _));
        Assert.Equal(1, registry.Count);
    }

    /// <summary>
    /// Semântica de <see cref="FrameRecipient"/> (a mesma de <see cref="TestConnection.Receives"/>) sobre todos os frames
    /// de mãos reais com 6 humanos: cada conexão recebe exatamente os seus, em ordem e com versões contíguas.
    /// </summary>
    [Fact]
    public async Task Dispatcher_delivers_each_connection_exactly_its_frames_in_order()
    {
        await using var t = new ProjectionTable(11);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 3));
        var frames = t.HandFrames;

        var sink = new Sink();
        var dispatcher = new SignalRFrameDispatcher(NullLogger<SignalRFrameDispatcher>.Instance);
        var connections = new List<(TestConnection Test, ClientConnection Real)>();
        for (var seat = 0; seat < 6; seat++)
        {
            var id = $"human-{seat}";
            var real = sink.Connection($"user-{seat}", id: $"c{seat}");
            Assert.True(dispatcher.Attach(ProjectionTable.TableId, id, real, () => SnapshotFrame(seat, id)));
            connections.Add((new TestConnection(id, id, seat, 0), real));
        }

        foreach (var batch in frames.Chunk(7)) dispatcher.Dispatch(ProjectionTable.TableId, batch);
        var expected = connections.Sum(c => frames.Count(c.Test.Receives)) + 6;
        await sink.WaitForAsync(expected);

        foreach (var (test, real) in connections)
        {
            var got = sink.Sent.Where(s => s.ConnectionId == real.ConnectionId).Select(s => s.Json).ToList();
            Assert.Equal(EventTypes.TableSnapshot, JsonDocument.Parse(got[0]).RootElement.GetProperty("type").GetString());
            Assert.Equal(frames.Where(test.Receives).Select(f => f.Json), got.Skip(1));
            FrameChecks.AssertContiguous([.. frames.Where(test.Receives)], test.Name);
        }
    }

    [Fact]
    public async Task Dispatcher_attach_is_idempotent_and_replaces_older_entries_of_the_same_user()
    {
        var sink = new Sink();
        var dispatcher = new SignalRFrameDispatcher(NullLogger<SignalRFrameDispatcher>.Instance);
        var c1 = sink.Connection("u1", id: "c1");
        var c2 = sink.Connection("u1", id: "c2");

        Assert.True(dispatcher.Attach("t", "p1", c1, () => SnapshotFrame(0, "p1")));
        Assert.False(dispatcher.Attach("t", "p1", c1, () => SnapshotFrame(0, "p1"))); // mesma conexão: sem 2º snapshot
        Assert.True(dispatcher.Attach("t", "p1", c2, () => SnapshotFrame(0, "p1")));
        Assert.Equal([("p1", "c2")], dispatcher.MembersOf("t"));
        Assert.False(dispatcher.Attach("t", "p9", sink.Connection("u9"), () => null)); // assento não é mais dele
        Assert.Equal([("p1", "c2")], dispatcher.MembersOf("t"));

        dispatcher.Detach("t", "p1");
        Assert.Empty(dispatcher.MembersOf("t"));
        await sink.WaitForAsync(2);
        Assert.Equal(["c1", "c2"], sink.Sent.Select(s => s.ConnectionId).Order()); // um snapshot por conexão
    }

    [Fact]
    public async Task PlayerRemoved_to_the_subject_takes_it_out_of_the_group()
    {
        var sink = new Sink();
        var dispatcher = new SignalRFrameDispatcher(NullLogger<SignalRFrameDispatcher>.Instance);
        var leaving = sink.Connection("u1", id: "c1");
        var staying = sink.Connection("u2", id: "c2");
        dispatcher.Attach("t", "p1", leaving, () => SnapshotFrame(0, "p1"));
        dispatcher.Attach("t", "p2", staying, () => SnapshotFrame(1, "p2"));

        var removed = Envelope(5, EventTypes.PlayerRemoved);
        dispatcher.Dispatch("t",
        [
            new OutboundFrame(new FrameRecipient.GroupExcept(["p1"]), EventTypes.PlayerRemoved, 5, removed),
            new OutboundFrame(new FrameRecipient.Player(0, "p1"), EventTypes.PlayerRemoved, 5, removed),
            new OutboundFrame(FrameRecipient.Group.Instance, EventTypes.SeatChanged, 6, Envelope(6, EventTypes.SeatChanged)),
        ]);
        await sink.WaitForAsync(5);

        Assert.Equal([0L, 5L], sink.Sent.Where(s => s.ConnectionId == "c1").Select(s => s.Version));
        Assert.Equal([0L, 5L, 6L], sink.Sent.Where(s => s.ConnectionId == "c2").Select(s => s.Version));
        Assert.Equal([("p2", "c2")], dispatcher.MembersOf("t"));
    }

    [Fact]
    public void Dispatcher_never_throws_on_the_table_thread()
    {
        var dispatcher = new SignalRFrameDispatcher(NullLogger<SignalRFrameDispatcher>.Instance);
        var c = new ClientConnection("c1", "u1", _ => Task.CompletedTask, () => throw new InvalidOperationException("abort"), NullLogger.Instance, capacity: 1);
        dispatcher.Attach("t", "p1", c, () => SnapshotFrame(0, "p1"));
        // fila cheia → abort lança: o dispatcher engole e loga.
        dispatcher.Dispatch("t", [.. Enumerable.Range(1, 5).Select(v => new OutboundFrame(FrameRecipient.Group.Instance, "X", v, Envelope(v)))]);
    }

    // ---- SEC-T12-07 ----

    [Fact]
    public async Task SEC_T12_07_replaced_connection_is_aborted_by_the_hard_timeout_even_if_send_hangs()
    {
        var time = new TimerTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        var sink = new Sink { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var c = sink.Connection("u1", time: time, replacedAbortTimeout: TimeSpan.FromSeconds(5));
        Assert.True(c.TryEnqueue(Envelope(1))); // envio travado (TCP sem ACK)

        c.Replace(Envelope(0, EventTypes.SessionReplaced));
        Assert.True(c.IsReplaced);
        Assert.False(c.IsOpen);

        time.Advance(TimeSpan.FromMilliseconds(4999));
        Assert.Equal(0, sink.Aborts);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, sink.Aborts);

        sink.Gate.SetResult(); // o envio destrava depois: não aborta de novo nem manda o SessionReplaced pendente
        await c.Completion.WaitAsync(Wait);
        Assert.Equal(1, sink.Aborts);
        Assert.DoesNotContain(EventTypes.SessionReplaced, sink.Types);
    }

    [Fact]
    public async Task SEC_T12_07_normal_replace_aborts_once_and_cancels_the_timer()
    {
        var time = new TimerTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        var sink = new Sink();
        var c = sink.Connection("u1", time: time);

        c.Replace(Envelope(0, EventTypes.SessionReplaced));
        await c.Completion.WaitAsync(Wait);
        Assert.Equal(1, sink.Aborts);
        Assert.Equal(0, time.ActiveTimers);
        time.Advance(ClientConnection.DefaultReplacedAbortTimeout);
        Assert.Equal(1, sink.Aborts);
    }

    [Fact]
    public void SEC_T12_07_registry_does_not_treat_the_replaced_connection_as_current()
    {
        var registry = new ConnectionRegistry(new NullHubContext(), TimeProvider.System, NullLogger<ConnectionRegistry>.Instance);
        var sink = new Sink { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var old = registry.Register(sink.Connection("u1", "c1"));
        Assert.True(registry.IsCurrent("u1", "c1"));

        registry.Register(sink.Connection("u1", "c2"));

        Assert.True(old.IsReplaced);
        Assert.False(registry.IsCurrent("u1", "c1"));
        Assert.True(registry.IsCurrent("u1", "c2"));
        Assert.False(registry.IsCurrent("u2", "c2"));
        sink.Gate.SetResult();
    }

    // ------------------------------------------------------------ apoio

    private static JsonElement Envelope(long version, string type = EventTypes.BetPlaced) =>
        JsonSerializer.SerializeToElement(new { type, tableId = "t", handId = (Guid?)null, stateVersion = version, serverTime = 1L, payload = new { } });

    private static OutboundFrame SnapshotFrame(int seat, string playerId) =>
        new(new FrameRecipient.Player(seat, playerId), EventTypes.TableSnapshot, 0, Envelope(0, EventTypes.TableSnapshot));

    private sealed record SentFrame(string ConnectionId, string Type, long Version, string Json);

    /// <summary>Grava o que cada conexão enviaria pelo SignalR.</summary>
    private sealed class Sink
    {
        private readonly ConcurrentQueue<SentFrame> _sent = new();
        private int _inFlight;
        private int _maxConcurrent;
        private int _aborts;

        public int DelayMs { get; init; }
        public TaskCompletionSource? Gate { get; init; }
        public IReadOnlyList<SentFrame> Sent => [.. _sent];
        public IReadOnlyList<long> Versions => [.. _sent.Select(s => s.Version)];
        public IReadOnlyList<string> Types => [.. _sent.Select(s => s.Type)];
        public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);
        public int Aborts => Volatile.Read(ref _aborts);

        public ClientConnection Connection(
            string userId, string? id = null, int capacity = ClientConnection.DefaultCapacity,
            TimeProvider? time = null, TimeSpan? replacedAbortTimeout = null)
        {
            var connectionId = id ?? Guid.NewGuid().ToString("N");
            return new ClientConnection(connectionId, userId, async e =>
            {
                var now = Interlocked.Increment(ref _inFlight);
                InterlockedMax(ref _maxConcurrent, now);
                if (Gate is not null) await Gate.Task;
                if (DelayMs > 0) await Task.Delay(DelayMs);
                _sent.Enqueue(new SentFrame(connectionId, e.GetProperty("type").GetString()!, e.GetProperty("stateVersion").GetInt64(), e.GetRawText()));
                Interlocked.Decrement(ref _inFlight);
            }, () => Interlocked.Increment(ref _aborts), NullLogger.Instance, capacity, time, replacedAbortTimeout);
        }

        public async Task WaitForAsync(int count)
        {
            var deadline = DateTime.UtcNow + Wait;
            while (_sent.Count < count)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"{_sent.Count}/{count} frames");
                await Task.Delay(5);
            }
            await Task.Delay(20); // nada além do esperado
            Assert.Equal(count, _sent.Count);
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current) { }
        }
    }
}

/// <summary><c>IHubContext</c> que não deve ser usado (as conexões dos testes enviam pelo próprio delegate).</summary>
internal sealed class NullHubContext : Microsoft.AspNetCore.SignalR.IHubContext<TableHub>
{
    public Microsoft.AspNetCore.SignalR.IHubClients Clients => throw new NotSupportedException();
    public Microsoft.AspNetCore.SignalR.IGroupManager Groups => throw new NotSupportedException();
}
