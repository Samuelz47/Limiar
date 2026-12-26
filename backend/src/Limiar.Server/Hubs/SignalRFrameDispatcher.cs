using System.Collections.Concurrent;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Server.Projections;

namespace Limiar.Server.Hubs;

/// <summary>
/// <see cref="IFrameDispatcher"/> sobre SignalR (D-023). O "grupo da mesa" é a lista de membros mantida aqui
/// (<c>playerId</c> interno do assento → <see cref="ClientConnection"/>), não um grupo do SignalR:
/// <list type="bullet">
/// <item><b>Ordem</b>: cada frame vai para a fila da conexão (<see cref="ClientConnection.TryEnqueue"/>) na ordem do
/// lote, e cada conexão tem um único leitor que envia em sequência. <c>Clients.Group</c> + <c>Clients.Client</c> do
/// SignalR são envios independentes e poderiam trocar a ordem de versões entre o frame do grupo e o individual.</item>
/// <item><b>Sem bloqueio</b>: só enfileira. O lock por mesa é curto e quase sempre sem disputa (a thread da mesa é
/// quem chama <see cref="Dispatch"/> e <see cref="Attach"/>; o Matchmaker só chama <see cref="Detach"/>).</item>
/// <item><b>Snapshot sem buraco nem duplicata</b>: <see cref="Attach"/> é chamado na thread da mesa (dentro de
/// <c>TableActor.InvokeAsync</c>), junto com a leitura do <c>TableSnapshot</c> de versão V. Todo lote ≤ V já passou
/// por <see cref="Dispatch"/> antes (a conexão não era membro: não recebeu) e todo lote &gt; V passa depois (já é
/// membro: recebe), e o snapshot entra na fila da conexão antes de qualquer frame &gt; V.</item>
/// <item><b>Destinatários</b> (<see cref="FrameRecipient"/>): <c>Group</c> → todos os membros; <c>GroupExcept</c> →
/// membros fora da lista; <c>Player</c> → o membro com aquele <c>playerId</c>. Bots e quem não tem conexão inscrita
/// não são membros: o frame é descartado. Quem recebe o próprio <c>PlayerRemoved</c> sai do grupo logo depois.</item>
/// </list>
/// </summary>
public sealed class SignalRFrameDispatcher(ILogger<SignalRFrameDispatcher> log) : IFrameDispatcher
{
    private readonly ConcurrentDictionary<string, Members> _tables = new(StringComparer.Ordinal);
    private readonly ILogger _log = log ?? throw new ArgumentNullException(nameof(log));

    public void Dispatch(string tableId, IReadOnlyList<OutboundFrame> frames)
    {
        try
        {
            if (frames.Count == 0 || !_tables.TryGetValue(tableId, out var members)) return;
            lock (members)
            {
                foreach (var frame in frames)
                {
                    switch (frame.Recipient)
                    {
                        case FrameRecipient.Group:
                            foreach (var c in members.ByPlayer.Values) c.TryEnqueue(frame.Envelope);
                            break;
                        case FrameRecipient.GroupExcept except:
                            foreach (var (playerId, c) in members.ByPlayer)
                                if (!except.Excludes(playerId)) c.TryEnqueue(frame.Envelope);
                            break;
                        case FrameRecipient.Player p:
                            if (members.ByPlayer.TryGetValue(p.PlayerId, out var target))
                            {
                                target.TryEnqueue(frame.Envelope);
                                if (frame.Type == EventTypes.PlayerRemoved) members.ByPlayer.Remove(p.PlayerId);
                            }
                            break;
                    }
                }
                Prune(tableId, members);
            }
        }
        catch (Exception ex)
        {
            // Contrato de IFrameDispatcher: nunca lança na thread da mesa (o cliente se recupera por Resync).
            _log.LogError(ex, "Mesa {TableId}: falha ao despachar frames", tableId);
        }
    }

    /// <summary>
    /// Inscreve <paramref name="connection"/> no grupo da mesa como dono de <paramref name="playerId"/> e enfileira
    /// <paramref name="snapshot"/> (o <c>TableSnapshot</c> lido agora). <b>Chamar na thread da mesa</b> (dentro de
    /// <c>TableActor.InvokeAsync</c>, junto com a leitura do snapshot). Outras entradas do mesmo usuário na mesa
    /// (conexão anterior, assento antigo) saem. Devolve <c>false</c> se a conexão já estava inscrita ali (nada é
    /// enviado) ou está fechada.
    /// </summary>
    public bool Attach(string tableId, string playerId, ClientConnection connection, Func<OutboundFrame?> snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(snapshot);
        while (true)
        {
            var members = _tables.GetOrAdd(tableId, _ => new Members());
            lock (members)
            {
                if (members.Removed) continue; // corrida com a remoção da mesa vazia: pega a nova
                if (members.ByPlayer.TryGetValue(playerId, out var current) && ReferenceEquals(current, connection))
                    return false;
                if (!connection.IsOpen || snapshot() is not { } frame)
                {
                    Prune(tableId, members); // não deixa entrada vazia criada pelo GetOrAdd
                    return false;
                }

                foreach (var stale in members.ByPlayer.Where(kv => kv.Value.UserId == connection.UserId).Select(kv => kv.Key).ToList())
                    members.ByPlayer.Remove(stale);
                members.ByPlayer[playerId] = connection;
                connection.TryEnqueue(frame.Envelope);
                return true;
            }
        }
    }

    /// <summary>Tira o assento do grupo (o usuário saiu da mesa). Thread-safe; idempotente.</summary>
    public void Detach(string tableId, string playerId)
    {
        if (!_tables.TryGetValue(tableId, out var members)) return;
        lock (members)
        {
            members.ByPlayer.Remove(playerId);
            Prune(tableId, members);
        }
    }

    /// <summary>
    /// Enfileira <paramref name="notice"/> (evento de conexão, <c>stateVersion</c> 0) para cada membro da mesa. Thread-safe.
    /// </summary>
    public void Notify(string tableId, JsonElement notice)
    {
        if (!_tables.TryGetValue(tableId, out var members)) return;
        lock (members)
            foreach (var c in members.ByPlayer.Values) c.TryEnqueue(notice);
    }

    /// <summary>Membros atuais da mesa (testes e diagnóstico).</summary>
    public IReadOnlyList<(string PlayerId, string ConnectionId)> MembersOf(string tableId)
    {
        if (!_tables.TryGetValue(tableId, out var members)) return [];
        lock (members) return [.. members.ByPlayer.Select(kv => (kv.Key, kv.Value.ConnectionId))];
    }

    /// <summary>Remove conexões fechadas e, se a mesa ficou sem membros, a própria entrada. Chamar sob o lock.</summary>
    private void Prune(string tableId, Members members)
    {
        foreach (var closed in members.ByPlayer.Where(kv => !kv.Value.IsOpen).Select(kv => kv.Key).ToList())
            members.ByPlayer.Remove(closed);
        if (members.ByPlayer.Count == 0)
        {
            members.Removed = true;
            _tables.TryRemove(new KeyValuePair<string, Members>(tableId, members));
        }
    }

    private sealed class Members
    {
        public Dictionary<string, ClientConnection> ByPlayer { get; } = new(StringComparer.Ordinal);
        public bool Removed { get; set; }
    }
}
