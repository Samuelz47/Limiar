using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Server.Projections;

namespace Limiar.Server.Tables;

/// <summary>
/// <c>TableSnapshot</c> de um assento (03 §3.6), num caminho só para os dois usos: snapshot automático ao conectar/
/// sentar (<c>OnConnectedAsync</c>, 03 §3.1) e ack do <c>Resync</c> (03 §3.3). A projeção é do
/// <see cref="Projector.ProjectSnapshot"/> (inclusive <c>reveal</c> em
/// <c>Dealing.ChoosingReveal</c>, D-024); aqui ficam a leitura na thread da mesa (consistência com o stream de
/// eventos) e a checagem de que o assento ainda é de quem pediu.
/// </summary>
public sealed class SnapshotBuilder(Projector projector, IClock clock)
{
    private readonly Projector _projector = projector ?? throw new ArgumentNullException(nameof(projector));
    private readonly IClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>
    /// Snapshot de <paramref name="seat"/> para o ocupante <paramref name="playerId"/> (id interno do assento), ou
    /// <c>null</c> se o assento não é mais dele (saiu, foi removido — <c>Leaving</c> — ou outro sentou). <b>Chamar na
    /// thread da mesa</b> (<see cref="TableActor.InvokeAsync{T}"/>): a versão do snapshot é a do último lote já
    /// entregue ao dispatcher.
    /// </summary>
    public OutboundFrame? Build(TableActorState table, string tier, int seat, string playerId, bool privateTable = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (seat is < 0 or >= Engine.Hand.HandRules.SeatCount
            || table.State.Seats[seat] is not { } occupant
            || occupant.PlayerId != playerId
            || occupant.Status == Engine.Table.SeatStatus.Leaving)
            return null;

        return _projector.ProjectSnapshot(table, tier, seat, _clock.NowMs, privateTable);
    }

    /// <summary>
    /// Lê o snapshot pela fila da mesa (ack do <c>Resync</c>). <c>null</c> se o assento não é mais dele ou a mesa fechou. É
    /// pedido de cliente: acima do teto da fila, <see cref="TableBusyException"/> (P-03 b).
    /// </summary>
    public async Task<OutboundFrame?> ReadAsync(TableActor actor, string tier, int seat, string playerId, bool privateTable = false)
    {
        ArgumentNullException.ThrowIfNull(actor);
        try
        {
            return await actor.InvokeFromClientAsync(playerId, state => Build(state, tier, seat, playerId, privateTable)).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return null; // mesa encerrada
        }
    }

    /// <summary>
    /// Envelope tipado do snapshot (ack do <c>Resync</c>, <c>ITableGateway.GetSnapshotAsync</c>). Desserializa o JSON
    /// já projetado com as opções do contrato: o hub o reserializa com as mesmas opções, então o ack carrega o mesmo
    /// JSON que o <c>Event</c> do snapshot automático.
    /// </summary>
    public static EventEnvelope<TableSnapshotPayload> ToEnvelope(OutboundFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Type != EventTypes.TableSnapshot)
            throw new ArgumentException($"Frame {frame.Type} não é um TableSnapshot.", nameof(frame));
        return frame.Envelope.Deserialize<EventEnvelope<TableSnapshotPayload>>(ContractJson.Options)
            ?? throw new InvalidOperationException("Snapshot vazio.");
    }
}
