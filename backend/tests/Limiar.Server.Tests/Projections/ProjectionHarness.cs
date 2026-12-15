using System.Collections.Concurrent;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Tables;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Projections;

/// <summary>Grava os frames na ordem em que a mesa os entrega.</summary>
internal sealed class CapturingDispatcher : IFrameDispatcher
{
    private readonly ConcurrentQueue<OutboundFrame> _frames = new();

    public IReadOnlyList<OutboundFrame> Frames => [.. _frames];

    public int Count => _frames.Count;

    public void Dispatch(string tableId, IReadOnlyList<OutboundFrame> frames)
    {
        foreach (var f in frames) _frames.Enqueue(f);
    }
}

/// <summary>Repassa ao sink real e grava o lote de domínio (a "verdade" para comparar com o que saiu).</summary>
internal sealed class TeeSink(ITableEventSink inner) : ITableEventSink
{
    private readonly ConcurrentQueue<TableUpdate> _updates = new();

    public IReadOnlyList<TableUpdate> Updates => [.. _updates];

    public void Publish(TableUpdate update)
    {
        _updates.Enqueue(update);
        inner.Publish(update);
    }
}

internal sealed class FixedWallet(long balance) : IWalletBalanceReader
{
    public long GetBalance(string playerId) => balance;
}

internal sealed class ListLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message, Exception? Error)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Error)> Entries => [.. _entries];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _entries.Enqueue((logLevel, formatter(state, exception), exception));
}

/// <summary>
/// Conexão de teste com a semântica de <see cref="FrameRecipient"/> (o que o dispatcher SignalR da M2-T6 fará): está
/// no grupo desde que entrou; recebe <c>Group</c>, <c>GroupExcept</c> que não a exclui e <c>Player</c> com o seu id.
/// </summary>
internal sealed record TestConnection(string Name, string? PlayerId, int? Seat, int JoinedAtFrame)
{
    public const string Spectator = "spectator";

    public bool Receives(OutboundFrame f) => f.Recipient switch
    {
        FrameRecipient.Group => true,
        FrameRecipient.GroupExcept g => PlayerId is null || !g.Excludes(PlayerId),
        FrameRecipient.Player p => PlayerId is not null && p.PlayerId == PlayerId,
        _ => false,
    };
}

/// <summary>
/// Mesa real (<see cref="TableActor"/>) com <see cref="ProjectingEventSink"/>: relógio virtual, RNG semeado, frames
/// gravados e conexões de teste (uma por assento + um espectador no grupo).
/// </summary>
internal sealed class ProjectionTable : IAsyncDisposable
{
    public const string TableId = "tbl_proj";
    public const string Tier = "rookie";
    public static readonly byte[] DirectorySecret = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];

    private static readonly Lazy<BotPolicy> Policy = new(() =>
        new BotPolicy(BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"))));

    private readonly List<TestConnection> _connections = [];
    private long _hands;
    private int _refills;

    public ProjectionTable(ulong seed)
    {
        Seed = seed;
        Clock = new FakeClock(TableHarness.StartMs);
        Projector = new Projector(new OpaquePlayerDirectory(DirectorySecret), new FixedWallet(3_150));
        Dispatcher = new CapturingDispatcher();
        Sink = new TeeSink(new ProjectingEventSink(Projector, Dispatcher));
        Actor = new TableActor(TableId, TableHarness.Rookie, new TableActorServices(
            Clock,
            new SeededRandomSource(seed),
            new SeededRandomSource(seed ^ 0x5EED),
            Policy.Value,
            [.. Enumerable.Range(0, 32).Select(i => (byte)i)],
            Sink,
            HandIdFactory: () => HandId(seed, ++_hands)));
        _connections.Add(new TestConnection(TestConnection.Spectator, null, null, 0));
    }

    public ulong Seed { get; }
    public FakeClock Clock { get; }
    public Projector Projector { get; }
    public CapturingDispatcher Dispatcher { get; }
    public TeeSink Sink { get; }
    public TableActor Actor { get; }

    public TableState State => Actor.Current.State;
    public IReadOnlyList<OutboundFrame> Frames => Dispatcher.Frames;
    public IReadOnlyList<TestConnection> Connections => [.. _connections];

    public IReadOnlyList<OutboundFrame> FramesFor(TestConnection c) =>
        [.. Dispatcher.Frames.Skip(c.JoinedAtFrame).Where(c.Receives)];

    private static Guid HandId(ulong seed, long hand)
    {
        Span<byte> bytes = stackalloc byte[16];
        BitConverter.TryWriteBytes(bytes[..8], seed);
        BitConverter.TryWriteBytes(bytes[8..], hand);
        return new Guid(bytes);
    }

    public Task SyncAsync() => Actor.InvokeAsync(_ => 0);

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

    /// <summary>A conexão entra no grupo antes de o assento ser ocupado (como o hub faria ao sentar).</summary>
    private async Task<TestConnection> JoinAsync(string playerId, int seat)
    {
        await SyncAsync();
        var c = new TestConnection(playerId, playerId, seat, Dispatcher.Count);
        _connections.Add(c);
        return c;
    }

    public async Task SeatHumansAsync(int count, long buyIn = 1000)
    {
        for (var seat = 0; seat < count; seat++)
            await SeatHumanAsync(seat, buyIn);
    }

    /// <summary>Senta um humano (<c>human-{seat}</c>) com o buy-in dado; a conexão entra no grupo antes.</summary>
    public async Task<TestConnection> SeatHumanAsync(int seat, long buyIn)
    {
        var id = $"human-{seat}";
        var c = await JoinAsync(id, seat);
        Assert.True((await Actor.SubmitAsync(new SitDown(seat, id, buyIn))).Ok);
        return c;
    }

    /// <summary>Roda tempo virtual em blocos de 30 s, sentando bots nos assentos vazios (papel do Matchmaker).</summary>
    public async Task RunBotsWithRefillAsync(long ms, long buyIn = 1000)
    {
        var profiles = new[] { BotProfile.Conservative, BotProfile.Aggressive, BotProfile.Bluffer };
        var end = Clock.NowMs + ms;
        while (Clock.NowMs < end)
        {
            for (var seat = 0; seat < 6; seat++)
            {
                if (State.Seats[seat] is not null) continue;
                var id = $"bot-{seat}-{_refills++}";
                await JoinAsync(id, seat);
                Assert.True((await Actor.SeatBotAsync(seat, id, buyIn, profiles[_refills % 3])).Ok);
            }
            await AdvanceToAsync(Math.Min(end, Clock.NowMs + 30_000));
        }
    }

    /// <summary>Frame a partir do qual começa a mão em foco (ver <see cref="StartSixHandedAsync"/>).</summary>
    public int MarkFrame { get; private set; }

    /// <summary>Lote a partir do qual começa a mão em foco.</summary>
    public int MarkUpdate { get; private set; }

    /// <summary>Frames da mão em foco em diante.</summary>
    public IReadOnlyList<OutboundFrame> HandFrames => [.. Dispatcher.Frames.Skip(MarkFrame)];

    /// <summary>Frames da mão em foco em diante, na visão de uma conexão.</summary>
    public IReadOnlyList<OutboundFrame> HandFramesFor(TestConnection c) => [.. FramesFor(c).Where(f => f.StateVersion > MarkVersion)];

    private long MarkVersion { get; set; }

    /// <summary>Eventos de domínio da mão em foco em diante.</summary>
    public IReadOnlyList<Engine.Events.DomainEvent> HandEvents => [.. Sink.Updates.Skip(MarkUpdate).SelectMany(u => u.Events)];

    /// <summary>
    /// Mesa com 6 humanos de stacks iguais numa mão de 6 participantes. A mesa começa a mão assim que há 4 prontos
    /// (03 §2.2), então os 2 últimos esperam: a 1ª mão acaba por W.O., todos completam o stack até o do vencedor
    /// (recompra entre mãos) e o cleanup abre a 2ª mão, com os 6. <see cref="MarkFrame"/> aponta para ela.
    /// <para>
    /// A recompra vai por <see cref="TableActor.RebuyAsync"/>, o mesmo método que o Matchmaker chama depois do débito
    /// (M4-T19: <c>SubmitAsync</c> recusa <c>Rebuy</c>). Aqui não há carteira: o débito é coberto pelos testes do
    /// Matchmaker; este harness só confere a projeção dos eventos da mesa.
    /// </para>
    /// </summary>
    public async Task StartSixHandedAsync(long buyIn = 600)
    {
        await SeatHumansAsync(6, buyIn);
        await PlayHandAsync(HandScript.WalkOver());
        var top = State.Seats.Max(s => s!.Stack);
        for (var seat = 0; seat < 6; seat++)
            if (State.Seats[seat] is { } s && s.Stack < top)
                Assert.True((await Actor.RebuyAsync(seat, s.PlayerId, top - s.Stack)).Ok);

        await SyncAsync();
        MarkFrame = Dispatcher.Count;
        MarkUpdate = Sink.Updates.Count;
        MarkVersion = Actor.Current.StateVersion;
        await AdvanceToAsync(State.NextHandAtMs);
        Assert.Equal(TablePhase.InHand, State.Phase);
        Assert.Equal(6, State.Hand!.Players.Count);
        Assert.Single(State.Hand.Players.Values.Select(p => p.Stack + p.HandContrib).Distinct());
    }

    /// <summary>Snapshot do assento lido na thread da mesa (consistente com os frames já entregues).</summary>
    public async Task<OutboundFrame> SnapshotAsync(int seat) =>
        await Actor.InvokeAsync(s => Projector.ProjectSnapshot(s, Tier, seat, Clock.NowMs));

    /// <summary>Joga a mão em curso com humanos roteirizados até ela acabar (cada intenção pela validação normal).</summary>
    public async Task PlayHandAsync(HandScript script, Func<TableState, Task>? onStep = null)
    {
        int? round = null;
        var indexInRound = 0;
        for (var guard = 0; guard < 500; guard++)
        {
            await SyncAsync();
            var state = State;
            if (state.Phase != TablePhase.InHand)
                return;
            if (onStep is not null)
                await onStep(state);

            var hand = state.Hand!;
            EngineCommand command;
            switch (hand.Phase)
            {
                case HandPhase.ChoosingReveal:
                    var seat = hand.ActionOrder.First(s => hand.Players[s].ChosenSlot is null);
                    command = new ChooseReveal(seat, script.RevealSlot(seat));
                    break;
                case HandPhase.Betting:
                    if (round != hand.BettingRound) (round, indexInRound) = (hand.BettingRound, 0);
                    var toAct = hand.ToActSeat!.Value;
                    var legal = BettingRules.Legal(hand, toAct)!;
                    var (action, amount) = script.Bet(hand.BettingRound!.Value, indexInRound++, legal);
                    command = new PlaceBet(toAct, hand.TurnId, action, amount);
                    break;
                case HandPhase.HitOrStay:
                    var hitter = hand.Players[hand.ToActSeat!.Value];
                    command = new HitOrStay(hitter.Seat, hand.TurnId, script.Hit(hitter.Hits.Length) ? HitDecision.Hit : HitDecision.Stay);
                    break;
                default:
                    throw new InvalidOperationException($"Fase {hand.Phase} inesperada com a mesa em mão.");
            }

            var result = await Actor.SubmitAsync(new PlayHand(command));
            Assert.True(result.Ok, $"{command} recusado: {result.Code}");
        }
        throw new InvalidOperationException("A mão não terminou.");
    }

    public ValueTask DisposeAsync() => Actor.DisposeAsync();
}

/// <summary>
/// Roteiro de humanos que <b>não olha cartas</b>: decide pela posição na rodada e pelo <c>legal</c> (fichas e
/// apostas). Com as mesmas stacks, mesas com cartas diferentes recebem a mesma sequência de ações (PROJ-05).
/// </summary>
internal sealed record HandScript(
    Func<int, int> RevealSlot,
    Func<int, int, LegalActions, (BetAction Action, long? Amount)> Bet,
    Func<int, bool> Hit)
{
    /// <summary>1º aposta 20; o 2º aumenta para o mínimo; <paramref name="foldAt"/> desiste; o resto paga. Rodada 2: check. Compra 1 carta e para.</summary>
    public static HandScript ToShowdown(int? foldAt = null) => new(
        seat => seat % 3,
        (round, i, legal) =>
        {
            if (round == 1 && i == 0 && legal.CanCheck) return (BetAction.Bet, 20);
            if (round == 1 && i == 1 && legal.MinRaiseTo is { } to) return (BetAction.Raise, to);
            if (i == foldAt && legal.CanFold && round == 1) return (BetAction.Fold, null);
            return legal.CanCheck ? (BetAction.Check, null) : (BetAction.Call, null);
        },
        hits => hits == 0);

    /// <summary>W.O.: o 1º aposta e todos os outros desistem (PROJ-03).</summary>
    public static HandScript WalkOver() => new(
        seat => (seat + 1) % 3,
        (round, i, legal) => i == 0 && legal.CanCheck ? (BetAction.Bet, 20) : (BetAction.Fold, null),
        _ => false);
}
