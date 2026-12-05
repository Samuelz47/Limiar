using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Server.Hubs;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Hubs;

public sealed class CommandIdempotencyCacheTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000);

    private static (CommandIdempotencyCache Cache, ManualTimeProvider Time) Create()
    {
        var time = new ManualTimeProvider(Start);
        return (new CommandIdempotencyCache(time, Options.Create(new LimiarHubOptions())), time);
    }

    [Fact]
    public async Task Repeats_return_the_same_ack_without_reexecuting()
    {
        var (cache, _) = Create();
        var id = Guid.NewGuid();
        var runs = 0;
        Task<CommandAck> Run() { runs++; return Task.FromResult(new CommandAck(true, id, runs)); }

        var a = await cache.GetOrExecuteAsync("u1", id, Run);
        var b = await cache.GetOrExecuteAsync("u1", id, Run);

        Assert.Same(a, b);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task Concurrent_calls_execute_once()
    {
        var (cache, _) = Create();
        var id = Guid.NewGuid();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        async Task<CommandAck> Run()
        {
            Interlocked.Increment(ref runs);
            await gate.Task;
            return new CommandAck(true, id, 1);
        }

        var calls = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => cache.GetOrExecuteAsync("u1", id, Run)))
            .ToArray();
        await Task.Delay(50);
        gate.SetResult();
        var acks = await Task.WhenAll(calls);

        Assert.Equal(1, runs);
        Assert.All(acks, a => Assert.Same(acks[0], a));
    }

    [Fact]
    public async Task Entry_expires_60s_after_first_call()
    {
        var (cache, time) = Create();
        var id = Guid.NewGuid();
        var runs = 0;
        Task<CommandAck> Run() { runs++; return Task.FromResult(new CommandAck(true, id, runs)); }

        await cache.GetOrExecuteAsync("u1", id, Run);
        time.Advance(TimeSpan.FromMilliseconds(59_999));
        Assert.Equal(1, (await cache.GetOrExecuteAsync("u1", id, Run)).StateVersion);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, (await cache.GetOrExecuteAsync("u1", id, Run)).StateVersion);
    }

    [Fact]
    public async Task Exception_is_not_cached()
    {
        var (cache, _) = Create();
        var id = Guid.NewGuid();
        var runs = 0;
        Task<CommandAck> Run() => ++runs == 1
            ? Task.FromException<CommandAck>(new InvalidOperationException("falha"))
            : Task.FromResult(new CommandAck(true, id, 9));

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrExecuteAsync("u1", id, Run));
        Assert.True((await cache.GetOrExecuteAsync("u1", id, Run)).Ok);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Expired_entries_are_swept()
    {
        var (cache, time) = Create();
        for (var i = 0; i < 100; i++)
            await cache.GetOrExecuteAsync("u1", Guid.NewGuid(), () => Task.FromResult(new CommandAck(true, Guid.Empty)));
        Assert.Equal(100, cache.Count);

        time.Advance(TimeSpan.FromSeconds(61));
        await cache.GetOrExecuteAsync("u2", Guid.NewGuid(), () => Task.FromResult(new CommandAck(true, Guid.Empty)));

        Assert.Equal(1, cache.Count);
    }
}

public sealed class ConnectionRateLimiterTests
{
    private static (ConnectionRateLimiter Limiter, ManualTimeProvider Time) Create()
    {
        var time = new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        return (new ConnectionRateLimiter(time, new LimiarHubOptions()), time);
    }

    [Fact]
    public void Ten_per_second_then_limited_then_disconnect_on_third_excess()
    {
        var (limiter, _) = Create();
        for (var i = 0; i < 10; i++) Assert.Equal(RateLimitDecision.Allowed, limiter.TryAcquire());
        Assert.Equal(RateLimitDecision.Limited, limiter.TryAcquire());
        Assert.Equal(RateLimitDecision.Limited, limiter.TryAcquire());
        Assert.Equal(RateLimitDecision.Disconnect, limiter.TryAcquire());
    }

    [Fact]
    public void Window_is_sliding_over_one_second()
    {
        var (limiter, time) = Create();
        for (var i = 0; i < 5; i++) Assert.Equal(RateLimitDecision.Allowed, limiter.TryAcquire());
        time.Advance(TimeSpan.FromMilliseconds(500));
        for (var i = 0; i < 5; i++) Assert.Equal(RateLimitDecision.Allowed, limiter.TryAcquire());
        Assert.Equal(RateLimitDecision.Limited, limiter.TryAcquire());

        time.Advance(TimeSpan.FromMilliseconds(500)); // os 5 primeiros saem da janela
        for (var i = 0; i < 5; i++) Assert.Equal(RateLimitDecision.Allowed, limiter.TryAcquire());
        Assert.Equal(RateLimitDecision.Limited, limiter.TryAcquire());
    }

    [Fact]
    public void Excesses_older_than_60s_are_forgotten()
    {
        var (limiter, time) = Create();
        void Burst(RateLimitDecision expectedExcess)
        {
            for (var i = 0; i < 10; i++) Assert.Equal(RateLimitDecision.Allowed, limiter.TryAcquire());
            Assert.Equal(expectedExcess, limiter.TryAcquire());
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Burst(RateLimitDecision.Limited);   // t=0
        time.Advance(TimeSpan.FromSeconds(29));
        Burst(RateLimitDecision.Limited);   // t=30
        time.Advance(TimeSpan.FromSeconds(30));
        Burst(RateLimitDecision.Limited);   // t=61: o de t=0 saiu da janela
        Burst(RateLimitDecision.Disconnect); // t=62: 3 em 60 s (30, 61, 62)
    }
}

public sealed class HubJsonTests
{
    [Fact]
    public void Unknown_property_is_rejected()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LeaveTableCommand>(
            """{"commandId":"e1c8a8e2-0000-4000-8000-000000000001","tableId":"tbl_A","seat":2}""", HubJson.Options));
    }

    [Fact]
    public void Numeric_enum_is_rejected_and_named_enum_accepted()
    {
        const string prefix = """{"commandId":"e1c8a8e2-0000-4000-8000-000000000001","tableId":"t","handId":"e1c8a8e2-0000-4000-8000-000000000002","turnId":1,"decision":""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HitOrStayCommand>(prefix + "1}", HubJson.Options));
        Assert.Equal(HitDecision.Stay, JsonSerializer.Deserialize<HitOrStayCommand>(prefix + "\"stay\"}", HubJson.Options)!.Decision);
    }

    [Fact]
    public void Contract_options_are_not_modified()
    {
        Assert.Equal(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip, ContractJson.Options.UnmappedMemberHandling);
        Assert.True(HubJson.Options.IsReadOnly);
    }
}
