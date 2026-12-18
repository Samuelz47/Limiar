using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;

namespace Limiar.Server.Tests.Hubs;

/// <summary>
/// <see cref="ITableGateway"/> de teste: assentos fixos por usuário, registra tudo o que chega e responde com
/// <see cref="NextResult"/> (padrão: sucesso com <c>stateVersion</c> crescente). <see cref="Gate"/> segura as
/// chamadas de efeito para testar concorrência.
/// </summary>
internal sealed class FakeTableGateway : ITableGateway
{
    private long _version = 100;

    public ConcurrentDictionary<string, SeatLocation> Seats { get; } = new(StringComparer.Ordinal);
    public ConcurrentQueue<(SeatLocation Seat, TableCommand Command, Guid? HandId)> Submitted { get; } = new();

    /// <summary><c>commandId</c> de cada <see cref="Submitted"/>, na mesma ordem.</summary>
    public ConcurrentQueue<Guid> SubmittedCommandIds { get; } = new();
    public ConcurrentQueue<(PlayerContext Player, string Tier, long BuyIn)> Joined { get; } = new();
    public ConcurrentQueue<PlayerContext> Cancelled { get; } = new();

    /// <summary>Resposta das chamadas de efeito; <c>null</c> → sucesso com a próxima versão.</summary>
    public Func<GatewayResult>? NextResult { get; set; }

    /// <summary>Se definido, as chamadas de efeito esperam este gate antes de responder.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Quantas chamadas de efeito começaram (antes do gate).</summary>
    public int EffectCalls => _effectCalls;
    private int _effectCalls;

    public EventEnvelope<TableSnapshotPayload> Snapshot { get; set; } = new(
        EventTypes.TableSnapshot, "tbl_A", Guid.Parse("6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f"), 1842, 1_796_320_800_123,
        new TableSnapshotPayload(ProtocolInfo.ProtocolVersion, "rookie", 10, "WaitingForPlayers", null, null, null, null,
            35, 0, [], [], null, null, 0));

    public SeatLocation Seat(string userId, string tableId = "tbl_A", int seat = 0)
    {
        var location = new SeatLocation(tableId, seat, $"p_{userId}");
        Seats[userId] = location;
        return location;
    }

    public ValueTask<SeatLocation?> FindSeatAsync(string userId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Seats.TryGetValue(userId, out var s) ? s : null);

    public async Task<GatewayResult> SubmitAsync(
        SeatLocation seat, TableCommand command, Guid commandId, Guid? handId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _effectCalls);
        if (Gate is { } gate) await gate.Task;
        lock (Submitted)
        {
            Submitted.Enqueue((seat, command, handId));
            SubmittedCommandIds.Enqueue(commandId);
        }
        return Respond();
    }

    public async Task<GatewayResult> JoinMatchmakingAsync(PlayerContext player, string tier, long buyIn, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _effectCalls);
        if (Gate is { } gate) await gate.Task;
        Joined.Enqueue((player, tier, buyIn));
        return NextResult?.Invoke() ?? GatewayResult.Success();
    }

    public Task<GatewayResult> CancelMatchmakingAsync(PlayerContext player, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _effectCalls);
        Cancelled.Enqueue(player);
        return Task.FromResult(NextResult?.Invoke() ?? GatewayResult.Success());
    }

    /// <summary>Se definido, <see cref="GetSnapshotAsync"/> espera este gate (Resync em andamento).</summary>
    public TaskCompletionSource? SnapshotGate { get; set; }

    /// <summary>Quantas leituras de snapshot começaram (antes do gate).</summary>
    public int SnapshotCalls => _snapshotCalls;
    private int _snapshotCalls;

    public async Task<EventEnvelope<TableSnapshotPayload>?> GetSnapshotAsync(SeatLocation seat, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _snapshotCalls);
        if (SnapshotGate is { } gate) await gate.Task;
        return Snapshot with { TableId = seat.TableId };
    }

    private GatewayResult Respond() => NextResult?.Invoke() ?? GatewayResult.Success(Interlocked.Increment(ref _version));
}
