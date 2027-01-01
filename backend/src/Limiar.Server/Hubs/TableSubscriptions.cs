using System.Collections.Concurrent;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Public;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using RemovalReason = Limiar.Engine.Table.RemovalReason;

namespace Limiar.Server.Hubs;

/// <summary>Liga uma conexão à mesa onde o usuário está sentado (grupo + <c>TableSnapshot</c>, 03 §3.1).</summary>
public interface ITableSubscriptions
{
    /// <summary>
    /// Se o usuário da conexão está sentado, inscreve a conexão no grupo da mesa e envia o <c>TableSnapshot</c>
    /// (reconexão transparente). Não lança por falta de assento ou mesa encerrada. Mesa com pedidos de clientes demais na
    /// fila (P-03 b): a conexão é fechada, porque aberta sem inscrição ela não receberia nenhum evento.
    /// </summary>
    Task SubscribeAsync(ClientConnection connection);
}

/// <summary>Sem mesas (host do hub sem matchmaking, testes do hub).</summary>
public sealed class NoTableSubscriptions : ITableSubscriptions
{
    public static readonly NoTableSubscriptions Instance = new();
    public Task SubscribeAsync(ClientConnection connection) => Task.CompletedTask;
}

/// <summary>
/// Entrada e saída do grupo da mesa (D-023): ao conectar (<see cref="SubscribeAsync"/>), ao sentar
/// (<see cref="IMatchmakingListener.OnSeated"/>, inclusive quem sai da fila do tier) e ao levantar
/// (<see cref="IMatchmakingListener.OnUnseated"/>). A entrada é sempre feita na thread da mesa, junto com a leitura
/// do snapshot (ver <see cref="SignalRFrameDispatcher"/>).
/// <para>
/// Corrida conectar × sentar: o hub registra a conexão antes de procurar o assento, e o Matchmaker grava o assento
/// no <see cref="TableRegistry"/> antes de chamar <c>OnSeated</c>; então pelo menos um dos dois lados vê o outro.
/// Se os dois virem, a segunda inscrição é ignorada (<see cref="SignalRFrameDispatcher.Attach"/> devolve
/// <c>false</c> para a mesma conexão), sem snapshot duplicado.
/// </para>
/// </summary>
public sealed class TableSubscriptions(
    TableRegistry tables,
    ConnectionRegistry connections,
    SignalRFrameDispatcher dispatcher,
    SnapshotBuilder snapshots,
    TimeProvider time,
    ILogger<TableSubscriptions> log) : ITableSubscriptions, IMatchmakingListener
{
    /// <summary>
    /// Verdadeiro para qualquer gatilho de 04 A7: a mão em curso não conta no dinheiro e a saída é paga pelo escrow, isto é,
    /// pelo último valor que o servidor gravou.
    /// </summary>
    internal const string TableSuspendedMessage =
        "Mesa encerrada por uma falha do servidor. A mão em andamento não conta: você recebe o último saldo gravado na mesa.";

    // Mesas suspensas (raras, só por bug): quem reconecta antes de sair da mesa também recebe o aviso.
    private readonly ConcurrentDictionary<string, byte> _suspended = new(StringComparer.Ordinal);

    public Task SubscribeAsync(ClientConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return tables.TryGetSeat(connection.UserId, out var seat) ? AttachAsync(seat, connection, fromClient: true) : Task.CompletedTask;
    }

    public void OnSeated(SeatAssignment seat)
    {
        // Thread do Matchmaker: não espera a mesa.
        if (seat is not null && connections.TryGet(seat.UserId, out var connection))
            _ = AttachAsync(seat, connection, fromClient: false); // uma por buy-in, não é volume do cliente: fora do teto
    }

    public void OnUnseated(SeatAssignment seat, RemovalReason reason, long cashOut)
    {
        // O dispatcher já tirou o assento do grupo ao entregar o PlayerRemoved; isto cobre o caso de a conexão ter
        // entrado depois do frame (a inscrição recusa assento Leaving, mas o Detach é idempotente).
        if (seat is not null) dispatcher.Detach(seat.TableId, seat.PlayerId);
    }

    public void OnQueueFailed(string userId, string errorCode) =>
        log.LogInformation("Fila do matchmaking: {UserId} saiu sem sentar ({Code})", userId, errorCode);

    public void OnTableSuspended(string tableId)
    {
        _suspended[tableId] = 0;
        dispatcher.Notify(tableId, SuspendedNotice(tableId));
    }

    private JsonElement SuspendedNotice(string tableId) =>
        JsonSerializer.SerializeToElement(
            new EventEnvelope<ServerNoticePayload>(EventTypes.ServerNotice, tableId, null, 0,
                time.GetUtcNow().ToUnixTimeMilliseconds(), new ServerNoticePayload(NoticeCodes.TableSuspended, TableSuspendedMessage)),
            ContractJson.Options);

    private async Task AttachAsync(SeatAssignment seat, ClientConnection connection, bool fromClient)
    {
        if (!tables.TryGetTable(seat.TableId, out var table)) return;
        try
        {
            bool Attach(TableActorState state) => dispatcher.Attach(
                seat.TableId, seat.PlayerId, connection,
                () => snapshots.Build(state, table.Tier, seat.Seat, seat.PlayerId, table.IsPrivate));
            var attached = await (fromClient
                ? table.Actor.InvokeFromClientAsync(seat.PlayerId, Attach)
                : table.Actor.InvokeAsync(Attach)).ConfigureAwait(false);
            // Depois de inscrever: suspensa antes disto, o aviso sai aqui; depois, sai no OnTableSuspended. Nos dois ao mesmo
            // tempo sai duas vezes, e o aviso é idempotente.
            if (attached && _suspended.ContainsKey(seat.TableId))
                connection.TryEnqueue(SuspendedNotice(seat.TableId));
            if (attached)
                log.LogDebug("Conexão {ConnectionId} inscrita na mesa {TableId} (assento {Seat})", connection.ConnectionId, seat.TableId, seat.Seat);
        }
        catch (TableBusyException)
        {
            connection.Abort();
        }
        catch (ObjectDisposedException)
        {
            // Mesa encerrada entre a consulta e a inscrição: nada a fazer.
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Falha ao inscrever a conexão {ConnectionId} na mesa {TableId}", connection.ConnectionId, seat.TableId);
        }
    }
}
