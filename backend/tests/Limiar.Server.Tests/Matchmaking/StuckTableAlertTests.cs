using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Tables;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// P-362 (D-147): a mesa trava <b>aplicando</b> um comando. O Matchmaker espera sem prazo (desistir criaria fichas), avisa uma
/// vez e avisa de novo quando ela volta. Relógio virtual.
/// </summary>
public sealed class StuckTableAlertTests
{
    private const long WaitMs = 2_000; // MatchmakingOptions.TableWaitMs
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static (LogLevel Level, string Message)[] Alerts(MatchmakerHarness h) =>
        [.. h.Log.Entries.Where(e => e.Message.Contains("ALERTA", StringComparison.Ordinal)).Select(e => (e.Level, e.Message))];

    /// <summary>Espera o Matchmaker marcar o prazo dele e o vence.</summary>
    private static async Task ExpireAsync(MatchmakerHarness h)
    {
        var due = h.Clock.NowMs + WaitMs;
        var limit = DateTime.UtcNow + Soon;
        while (h.Clock.NextDueMs != due)
        {
            if (h.Clock.NextDueMs is { } earlier && earlier < due)
            {
                await Task.Delay(20);
                h.Clock.AdvanceTo(earlier);
                continue;
            }
            Assert.True(DateTime.UtcNow < limit, "o Matchmaker não está esperando a mesa");
            await Task.Delay(1);
        }
        h.Clock.AdvanceTo(due);
    }

    private static async Task<(LogLevel Level, string Message)[]> WaitAlertsAsync(MatchmakerHarness h, int count)
    {
        var limit = DateTime.UtcNow + Soon;
        while (Alerts(h).Length < count && DateTime.UtcNow < limit) await Task.Delay(1);
        return Alerts(h);
    }

    [Fact]
    public async Task P_362_stuck_table_alerts_once_and_the_wait_never_gives_up()
    {
        StickySink sink = null!;
        await using var h = new MatchmakerHarness(historySink: (inner, _) => sink = new StickySink(inner)) { HumansPlay = false };
        var a = await h.SeatAsync("a", 400);
        for (var round = 1; round <= 2; round++) // um travamento novo avisa de novo
        {
            var inside = sink.Arm();
            var rebuy = h.Matchmaker.RebuyAsync("a", 100, Guid.NewGuid());
            await inside.WaitAsync(Soon);
            await ExpireAsync(h);
            await ExpireAsync(h); // só existe se o 1º prazo não desistiu nem avisou
            var alerts = await WaitAlertsAsync(h, 2 * round - 1);
            Assert.Equal(2 * round - 1, alerts.Length);
            Assert.Equal(LogLevel.Critical, alerts[^1].Level);
            Assert.Contains($"mesa {a.TableId}: aplicando \"recompra\" há 4000 ms", alerts[^1].Message, StringComparison.Ordinal);

            for (var i = 0; i < 6; i++) h.Clock.AdvanceTo(h.Clock.NowMs + 600_000); // 1 h travada
            await Task.Delay(100);
            Assert.False(rebuy.IsCompleted);
            Assert.Equal(2 * round - 1, Alerts(h).Length);

            sink.Release();
            Assert.True((await rebuy.WaitAsync(Soon)).Ok);
            alerts = Alerts(h);
            Assert.Equal(2 * round, alerts.Length);
            Assert.Equal(LogLevel.Warning, alerts[^1].Level);
            Assert.Contains($"mesa {a.TableId}: destravou depois de 3604000 ms", alerts[^1].Message, StringComparison.Ordinal);
            await h.Matchmaker.SyncAsync().WaitAsync(Soon);
            Assert.Equal(400 + 100 * round, (await h.Escrow.GetAsync(a.TableId, a.Seat))!.Stack); // aplicada, não estornada
            Assert.Equal((h.Granted, 0L), (h.ChipsInSystem, h.Matchmaker.TableTimeouts));
            if (round == 1) await h.SettleAsync();
            if (h.StateOf(a.TableId).Phase != TablePhase.WaitingForPlayers) break; // bots chegaram: recompra só entre mãos
        }
    }

    /// <summary>A mesa que pegou o comando no fim do prazo e responde antes do segundo não é mesa travada.</summary>
    [Fact]
    public async Task P_362_table_that_answers_before_the_second_deadline_does_not_alert()
    {
        StickySink sink = null!;
        await using var h = new MatchmakerHarness(historySink: (inner, _) => sink = new StickySink(inner)) { HumansPlay = false };
        await h.SeatAsync("a", 400);
        var inside = sink.Arm();
        var rebuy = h.Matchmaker.RebuyAsync("a", 100, Guid.NewGuid());
        await inside.WaitAsync(Soon);
        await ExpireAsync(h);
        sink.Release();
        Assert.True((await rebuy.WaitAsync(Soon)).Ok);
        Assert.Empty(Alerts(h));
    }

    /// <summary>Mesa normal, com mãos, bots, recompra e saída: nenhum alerta.</summary>
    [Fact]
    public async Task P_362_normal_table_never_alerts()
    {
        await using var h = new MatchmakerHarness();
        await h.SeatAsync("a", 400);
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Guid.NewGuid())).Ok);
        await h.AdvanceAsync(300_000);
        Assert.Contains(h.Sink.Updates.SelectMany(u => u.Events), e => e is PotsAwarded);
        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceAsync(60_000);
        Assert.Empty(Alerts(h));
    }

    /// <summary>O monitor do host acha o alerta pelo EventId (<c>infra/monitor/integrity-watch.sh</c>).</summary>
    [Fact]
    public void P_362_event_ids_are_the_ones_the_monitor_reads()
    {
        var log = new IdLogger();
        IntegrityLog.TableStuck(log, "t1", "recompra", 4_000);
        IntegrityLog.TableUnstuck(log, "t1", "recompra", 5_000);
        Assert.Equal([(4405, LogLevel.Critical), (4406, LogLevel.Warning)], log.Seen);
        Assert.Equal((4405, 4406), (IntegrityLog.TableStuckId.Id, IntegrityLog.TableUnstuckId.Id));
    }

    private sealed class IdLogger : ILogger
    {
        public List<(int, LogLevel)> Seen { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Seen.Add((eventId.Id, logLevel));
    }

    /// <summary>Prende a thread da mesa dentro da publicação do próximo <see cref="PlayerRebought"/> depois de <see cref="Arm"/>.</summary>
    private sealed class StickySink(ITableEventSink inner) : ITableEventSink
    {
        private readonly SemaphoreSlim _gate = new(0);
        private volatile TaskCompletionSource? _inside;

        public Task Arm() => (_inside = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        public void Release() => _gate.Release();

        public void Publish(TableUpdate update)
        {
            inner.Publish(update);
            if (_inside is not { } inside || !update.Events.Any(e => e is PlayerRebought)) return;
            _inside = null;
            inside.TrySetResult();
            _gate.Wait(TimeSpan.FromSeconds(20));
        }
    }
}
