using System.Reflection;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>M2-T3: superfície do <see cref="TableActor"/> e ausência de locks no estado da mesa (03 §1).</summary>
public sealed class TableActorApiTests
{
    public static TheoryData<TableCommand> SchedulerOwned => new()
    {
        new PlayHand(new TurnTimeout(1)),
        new PlayHand(new Forfeit(0)),
        new HandCleanup(),
        new StartHand(Guid.NewGuid()),
        new RebuyTimeout(0),
        new SitDown(0, "bot-0", 1000, IsBot: true),
        new SetLeaveAfterHand(0, Guid.NewGuid(), true),
        new LeaveSettledHand(0, Guid.NewGuid()),
    };

    [Theory]
    [MemberData(nameof(SchedulerOwned))]
    public async Task Commands_owned_by_the_table_cannot_be_submitted_from_outside(TableCommand command)
    {
        await using var t = TableHarness.Create();
        Assert.Throws<ArgumentException>(() => { _ = t.Actor.SubmitAsync(command); });
    }

    [Fact]
    public async Task Rejected_command_returns_the_error_code_and_publishes_nothing()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        await t.AdvanceAsync(10_000);
        var h = t.State.Hand!;
        var notToAct = h.ActionOrder.First(s => s != h.ToActSeat);
        var before = t.Actor.Current;
        var count = t.Updates.Count;

        var r = await t.Actor.SubmitAsync(new PlayHand(new PlaceBet(notToAct, h.TurnId, BetAction.Check)));

        Assert.False(r.Ok);
        Assert.Equal("NOT_YOUR_TURN", r.Code);
        Assert.Same(before, t.Actor.Current);
        Assert.Equal(count, t.Updates.Count);
    }

    [Fact]
    public async Task Fewer_than_four_ready_players_do_not_start_a_hand()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(3);
        await t.AdvanceAsync(60_000);
        Assert.Equal(TablePhase.WaitingForPlayers, t.State.Phase);
        Assert.Null(t.Clock.NextDueMs);
    }

    [Fact]
    public async Task Disposed_table_refuses_new_messages_and_cancels_its_timers()
    {
        var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        Assert.NotNull(t.Clock.NextDueMs);

        await t.DisposeAsync();

        Assert.True(t.Actor.Completion.IsCompletedSuccessfully);
        Assert.Null(t.Clock.NextDueMs);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => t.Actor.SubmitAsync(new LeaveTable(0)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => t.Actor.InvokeAsync(s => s));
    }

    [Fact]
    public async Task Concurrent_submitters_are_serialized_by_the_single_reader()
    {
        await using var t = TableHarness.Create();
        // 6 assentos disputados por 60 chamadas paralelas: cada assento aceita exatamente 1.
        var tasks = Enumerable.Range(0, 60)
            .Select(i => Task.Run(() => t.Actor.SitAsync(i % 6, $"p{i}", 1000)))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(6, results.Count(r => r.Ok));
        Assert.Equal(6, t.State.Occupied.Count());
    }

    [Fact]
    public async Task Table_actor_uses_a_single_reader_channel()
    {
        var inbox = typeof(TableActor).GetField("_inbox", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var services = new TableActorServices(new FakeClock(0), new SeededRandomSource(1), new SeededRandomSource(2),
            new Limiar.Bots.BotPolicy(Limiar.Bots.BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"))),
            new byte[32], NullTableEventSink.Instance);
        await using var actor = new TableActor("tbl", TableHarness.Rookie, services);
        var channel = inbox.GetValue(actor)!;
        Assert.Contains("SingleConsumer", channel.GetType().Name, StringComparison.Ordinal);
    }

    /// <summary>DoD M2-T3: 0 locks no estado da mesa. Lido do IL de todo tipo em <c>Limiar.Server.Tables</c>.</summary>
    [Fact]
    public void Tables_namespace_has_zero_locks()
    {
        var refs = MetadataScanner.References(typeof(TableActor).Assembly, "Limiar.Server.Tables");
        Assert.Contains(refs, r => r.StartsWith("System.Threading.Channels.Channel", StringComparison.Ordinal)); // o scanner vê o namespace

        string[] forbidden =
        [
            "System.Threading.Monitor", "System.Threading.Lock", "System.Threading.SemaphoreSlim",
            "System.Threading.Semaphore", "System.Threading.Mutex", "System.Threading.ReaderWriterLock",
            "System.Threading.ReaderWriterLockSlim", "System.Threading.SpinLock",
        ];
        var hits = refs.Where(r => forbidden.Any(f => r == f || r.StartsWith(f + "::", StringComparison.Ordinal)
                                                       || r.StartsWith(f + "+", StringComparison.Ordinal))).ToList();
        Assert.Empty(hits);
    }
}
