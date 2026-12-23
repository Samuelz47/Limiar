using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

public sealed class ClockAndRandomTests
{
    [Fact]
    public async Task System_clock_fires_a_scheduled_callback_and_cancel_prevents_it()
    {
        var clock = new SystemClock(TimeProvider.System);

        // Cancelado: vence em 1 s, folga para o Dispose chegar antes mesmo com a máquina carregada (P-433).
        var cancelled = 0;
        var cancelledDue = clock.NowMs + 1_000;
        var handle = clock.Schedule(cancelledDue, () => Interlocked.Increment(ref cancelled));
        handle.Dispose();
        handle.Dispose(); // idempotente

        var fired = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var due = clock.NowMs + 200;
        using var live = clock.Schedule(due, () => fired.TrySetResult(clock.NowMs));
        var at = await fired.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // Folga da granularidade do timer do runtime, que não é a do relógio de parede.
        Assert.True(at >= due - 20, $"disparou {due - at} ms antes");

        // Sentinela que vence depois do cancelado: quando ela disparar, ele já teria disparado.
        var sentinel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var after = clock.Schedule(cancelledDue + 250, () => sentinel.TrySetResult());
        await sentinel.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, Volatile.Read(ref cancelled));
    }

    [Fact]
    public void Turn_scheduler_keeps_one_pending_turn()
    {
        var clock = new FakeClock(0);
        var fired = new List<long>();
        using var turns = new TurnScheduler(clock, (turn, _) => fired.Add(turn));

        turns.Schedule(1, 10_000);
        turns.Schedule(2, 12_000);
        Assert.False(turns.IsPending(1));
        Assert.True(turns.IsPending(2));

        clock.AdvanceTo(11_000);
        Assert.Empty(fired);
        clock.AdvanceTo(12_000);
        Assert.Equal([2L], fired);

        turns.Schedule(3, 20_000);
        turns.Cancel();
        clock.AdvanceTo(30_000);
        Assert.Equal([2L], fired);
    }

    [Fact]
    public void Bot_random_source_is_reproducible_per_seed()
    {
        static int[] Draw(ulong seed)
        {
            var rng = new BotRandomSource(seed);
            return [.. Enumerable.Range(0, 200).Select(_ => rng.NextInt(1_000_000))];
        }

        Assert.Equal(Draw(42), Draw(42));
        Assert.NotEqual(Draw(42), Draw(43));
    }

    [Fact]
    public void Bot_random_source_is_in_range_and_roughly_uniform()
    {
        var rng = new BotRandomSource(7);
        var counts = new int[6];
        for (var i = 0; i < 60_000; i++) counts[rng.NextInt(6)]++;
        Assert.All(counts, c => Assert.InRange(c, 9_400, 10_600));
        Assert.Equal(0, rng.NextInt(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => rng.NextInt(0));
    }
}
