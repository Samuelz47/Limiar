using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Tables;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Projections;

/// <summary><see cref="ProjectingEventSink"/>: entrega em ordem e nunca derruba a mesa (D-023).</summary>
public sealed class ProjectingEventSinkTests
{
    private sealed class ThrowingDispatcher : IFrameDispatcher
    {
        public int Calls;
        public void Dispatch(string tableId, IReadOnlyList<OutboundFrame> frames)
        {
            Calls++;
            throw new InvalidOperationException("conexão caiu");
        }
    }

    private sealed class ThrowingDirectory : IPlayerDirectory
    {
        public PlayerPublicProfile Describe(string tableId, string playerId) => throw new InvalidOperationException("sem perfil");
    }

    private static TableState SixSeated()
    {
        var state = TableState.Create(TableHarness.Rookie);
        for (var seat = 0; seat < 6; seat++)
            state = state with { Seats = state.Seats.SetItem(seat, new SeatState(seat, $"p{seat}", false, 1000, SeatStatus.Active, 0, null)) };
        return state;
    }

    [Fact]
    public void Frames_are_dispatched_once_per_batch_in_version_order()
    {
        var dispatcher = new CapturingDispatcher();
        var sink = new ProjectingEventSink(
            new Projector(new OpaquePlayerDirectory(ProjectionTable.DirectorySecret), new FixedWallet(0)), dispatcher);

        sink.Publish(new TableUpdate("tbl_x", 41, 5, SixSeated(), [new LimitRolled(7), new PlayerReady(1), new AfkStrikeChanged(2, 1)]));
        sink.Publish(new TableUpdate("tbl_x", 44, 6, SixSeated(), []));

        Assert.Equal([41L, 42L, 43L], dispatcher.Frames.Select(f => f.StateVersion));
        Assert.All(dispatcher.Frames, f => Assert.Equal(FrameRecipient.Group.Instance, f.Recipient));
    }

    [Fact]
    public void Projector_failure_is_logged_and_never_thrown()
    {
        var log = new ListLogger<ProjectingEventSink>();
        var dispatcher = new CapturingDispatcher();
        var sink = new ProjectingEventSink(new Projector(new ThrowingDirectory(), new FixedWallet(0)), dispatcher, log);

        sink.Publish(new TableUpdate("tbl_x", 1, 5, SixSeated(), [new SeatFreed(2)])); // SeatChanged precisa do diretório

        Assert.Equal(0, dispatcher.Count);
        var entry = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("tbl_x", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispatcher_failure_is_logged_and_never_thrown()
    {
        var log = new ListLogger<ProjectingEventSink>();
        var dispatcher = new ThrowingDispatcher();
        var sink = new ProjectingEventSink(
            new Projector(new OpaquePlayerDirectory(ProjectionTable.DirectorySecret), new FixedWallet(0)), dispatcher, log);

        sink.Publish(new TableUpdate("tbl_x", 1, 5, SixSeated(), [new LimitRolled(7)]));

        Assert.Equal(1, dispatcher.Calls);
        Assert.Equal(LogLevel.Error, Assert.Single(log.Entries).Level);
    }

    /// <summary>Com o dispatcher sempre lançando, a mesa real continua jogando mãos (o sink roda na thread dela).</summary>
    [Fact]
    public async Task Table_keeps_playing_when_the_dispatcher_throws()
    {
        var log = new ListLogger<ProjectingEventSink>();
        var dispatcher = new ThrowingDispatcher();
        var clock = new FakeClock(TableHarness.StartMs);
        var sink = new ProjectingEventSink(
            new Projector(new OpaquePlayerDirectory(ProjectionTable.DirectorySecret), new FixedWallet(0)), dispatcher, log);
        await using var actor = new TableActor("tbl_x", TableHarness.Rookie, new TableActorServices(
            clock, new Engine.Testing.SeededRandomSource(3), new Engine.Testing.SeededRandomSource(4),
            new Bots.BotPolicy(Bots.BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"))),
            [.. Enumerable.Range(0, 32).Select(i => (byte)i)], sink));

        for (var seat = 0; seat < 6; seat++)
            Assert.True((await actor.SeatBotAsync(seat, $"b{seat}", 1000, Bots.BotProfile.Conservative)).Ok);
        for (var i = 0; i < 5_000 && actor.Current.State.HandNumber < 2; i++)
        {
            await actor.InvokeAsync(_ => 0);
            if (clock.NextDueMs is { } due) clock.AdvanceTo(due);
        }
        // HandNumber muda antes de a mesa publicar o lote: esvazia a fila (relógio parado) antes de contar, senão um
        // Dispatch ainda em curso entra entre a leitura de Calls e a do log (P-82).
        await actor.InvokeAsync(_ => 0);

        Assert.True(actor.Current.State.HandNumber >= 2, $"mão {actor.Current.State.HandNumber}, fase {actor.Current.State.Phase}");
        Assert.True(dispatcher.Calls > 10);
        Assert.Equal(dispatcher.Calls, log.Entries.Count);
        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("value", StringComparison.OrdinalIgnoreCase));
    }
}
