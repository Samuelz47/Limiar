using System.Collections.Concurrent;
using Limiar.Bots;
using Limiar.Engine.Events;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>Sempre devolve o mesmo valor (limitado ao intervalo pedido).</summary>
internal sealed class FixedRandom(int value) : IRandomSource
{
    public int NextInt(int maxExclusive) => Math.Min(value, maxExclusive - 1);
}

internal sealed class RecordingSink : ITableEventSink
{
    private readonly ConcurrentQueue<TableUpdate> _updates = new();
    public IReadOnlyList<TableUpdate> Updates => [.. _updates];
    public void Publish(TableUpdate update) => _updates.Enqueue(update);
    public void Clear() => _updates.Clear();
}

/// <summary>Uma mesa com relógio virtual, RNG semeado e eventos gravados.</summary>
internal sealed class TableHarness : IAsyncDisposable
{
    public const long StartMs = 1_796_320_800_000;
    public static readonly TableConfig Rookie = new(Ante: 10, MinBuyIn: 200, MaxBuyIn: 1000);

    private static readonly Lazy<BotPolicy> Policy = new(() =>
        new BotPolicy(BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"))));

    private TableHarness(IRandomSource? delayRng, ulong seed)
    {
        Clock = new FakeClock(StartMs);
        Actor = new TableActor("tbl_test", Rookie, new TableActorServices(
            Clock,
            new SeededRandomSource(seed),
            delayRng ?? new SeededRandomSource(seed ^ 0x5EED),
            Policy.Value,
            [.. Enumerable.Range(0, 32).Select(i => (byte)i)],
            Sink,
            HandIdFactory: () => HandId(seed, ++_hands)));
    }

    private long _hands;

    /// <summary>Id de mão determinístico: com a mesma seed, os bots tomam as mesmas decisões.</summary>
    private static Guid HandId(ulong seed, long hand)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes[..8], seed);
        BitConverter.TryWriteBytes(bytes[8..], hand);
        return new Guid(bytes);
    }

    public FakeClock Clock { get; }
    public RecordingSink Sink { get; } = new();
    public TableActor Actor { get; }

    public TableState State => Actor.Current.State;
    public IReadOnlyList<TableUpdate> Updates => Sink.Updates;
    public IEnumerable<DomainEvent> Events => Updates.SelectMany(u => u.Events);

    public static TableHarness Create(IRandomSource? delayRng = null, ulong seed = 1) => new(delayRng, seed);

    /// <summary>Espera a mesa processar tudo o que já está na fila.</summary>
    public Task SyncAsync() => Actor.InvokeAsync(_ => 0);

    /// <summary>
    /// Avança o relógio em <paramref name="ms"/>, prazo a prazo, deixando a mesa processar cada disparo
    /// antes do próximo (o que a mesa agenda no caminho também dispara).
    /// </summary>
    public async Task AdvanceAsync(long ms) => await AdvanceToAsync(Clock.NowMs + ms);

    public async Task AdvanceToAsync(long targetMs)
    {
        await SyncAsync();
        while (Clock.NextDueMs is { } due && due <= targetMs)
        {
            Clock.AdvanceTo(due);
            await SyncAsync();
        }
        Clock.AdvanceTo(targetMs);
        await SyncAsync();
    }

    public async Task SeatHumansAsync(int count, long buyIn = 1000)
    {
        for (var seat = 0; seat < count; seat++)
            Assert.True((await Actor.SitAsync(seat, $"human-{seat}", buyIn)).Ok);
    }

    public async Task SeatBotsAsync(int count, long buyIn = 1000)
    {
        var profiles = new[] { BotProfile.Conservative, BotProfile.Aggressive, BotProfile.Bluffer };
        for (var seat = 0; seat < count; seat++)
            Assert.True((await Actor.SeatBotAsync(seat, $"bot-{seat}", buyIn, profiles[seat % profiles.Length])).Ok);
    }

    /// <summary>
    /// Roda <paramref name="ms"/> de tempo virtual em blocos de 30 s, repondo com bots os assentos vazios no
    /// fim de cada bloco (papel do Matchmaker, M2-T7), para a mesa nunca parar com menos de 4.
    /// </summary>
    public async Task RunWithRefillAsync(long ms, long buyIn = 1000)
    {
        var profiles = new[] { BotProfile.Conservative, BotProfile.Aggressive, BotProfile.Bluffer };
        var end = Clock.NowMs + ms;
        while (Clock.NowMs < end)
        {
            for (var seat = 0; seat < 6; seat++)
                if (State.Seats[seat] is null)
                    Assert.True((await Actor.SeatBotAsync(seat, $"bot-{seat}-{_refills++}", buyIn, profiles[_refills % 3])).Ok);
            await AdvanceToAsync(Math.Min(end, Clock.NowMs + 30_000));
        }
    }

    private int _refills;

    public ValueTask DisposeAsync() => Actor.DisposeAsync();
}
