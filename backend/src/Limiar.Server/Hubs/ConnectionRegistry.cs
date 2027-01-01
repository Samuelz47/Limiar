using System.Collections.Concurrent;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Public;
using Limiar.Server.Social;
using Microsoft.AspNetCore.SignalR;

namespace Limiar.Server.Hubs;

/// <summary>
/// <c>userId → conexão atual</c> (03 §3.1; instância única, sem backplane, 03 §1). Uma conexão nova do mesmo usuário
/// substitui a anterior: a antiga recebe <c>SessionReplaced</c> como último envelope e é fechada, e a partir da troca
/// não aceita mais nenhum frame (PROJ-06). A entrada no grupo da mesa e o <c>TableSnapshot</c> ficam com
/// <see cref="ITableSubscriptions"/>; o envio, com a <see cref="ClientConnection"/>.
/// </summary>
public sealed class ConnectionRegistry
{
    private readonly ConcurrentDictionary<string, ClientConnection> _byUser = new(StringComparer.Ordinal);
    private readonly IHubContext<TableHub> _hub;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly int _capacity;
    private readonly FriendPresence? _friendPresence;

    public ConnectionRegistry(IHubContext<TableHub> hub, TimeProvider time, ILogger<ConnectionRegistry> log,
        IConfiguration? configuration = null)
        : this(hub, time, log, ClientConnection.DefaultCapacity)
    {
        if (configuration?.GetValue<bool>("Social:Enabled") == true)
            _friendPresence = new FriendPresence(time);
    }

    internal ConnectionRegistry(IHubContext<TableHub> hub, TimeProvider time, ILogger<ConnectionRegistry> log, int capacity)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _capacity = capacity;
    }

    /// <summary>Conexões registradas (uma por usuário).</summary>
    public int Count => _byUser.Count;

    /// <summary>Conexão atual do usuário, se houver e estiver aberta.</summary>
    public bool TryGet(string userId, out ClientConnection connection)
    {
        if (_byUser.TryGetValue(userId, out connection!) && connection.IsOpen) return true;
        connection = null!;
        return false;
    }

    /// <summary>
    /// <c>true</c> se <paramref name="connectionId"/> é a conexão atual e aberta do usuário. Uma conexão substituída
    /// (ou já desregistrada) não responde mais comandos que devolvem estado, como o <c>Resync</c> (SEC-T12-07).
    /// </summary>
    public bool IsCurrent(string userId, string connectionId) =>
        TryGet(userId, out var current) && !current.IsReplaced
        && string.Equals(current.ConnectionId, connectionId, StringComparison.Ordinal);

    /// <summary>
    /// Registra a conexão do hub como a atual do usuário. A anterior (se houver) recebe <c>SessionReplaced</c> e é
    /// fechada. Chamar no <c>OnConnectedAsync</c>, antes de inscrever a conexão na mesa.
    /// </summary>
    public ClientConnection Register(HubCallerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Register(ClientConnection.ForHub(context, _hub, _log, _capacity, _time));
    }

    internal ClientConnection Register(ClientConnection connection)
    {
        ClientConnection? previous = null;
        _byUser.AddOrUpdate(connection.UserId, connection, (_, old) =>
        {
            previous = old;
            return connection;
        });
        if (previous is not null && !ReferenceEquals(previous, connection))
        {
            _log.LogInformation("Sessão de {UserId} substituída: conexão {Old} → {New}", connection.UserId, previous.ConnectionId, connection.ConnectionId);
            previous.Replace(SessionReplacedEnvelope());
        }
        return connection;
    }

    /// <summary>A conexão caiu (<c>OnDisconnectedAsync</c>): sai do registro se ainda for a atual e descarta o pendente.</summary>
    public void Unregister(string userId, string connectionId)
    {
        ClientConnection? connection;
        if (_friendPresence is { } presence)
        {
            lock (presence.SyncRoot)
                connection = RemoveCurrent(userId, connectionId);
        }
        else
        {
            connection = RemoveCurrent(userId, connectionId);
        }
        connection?.Close();
    }

    private ClientConnection? RemoveCurrent(string userId, string connectionId)
    {
        if (!_byUser.TryGetValue(userId, out var current) || current.ConnectionId != connectionId)
            return null;

        if (_byUser.TryRemove(new KeyValuePair<string, ClientConnection>(userId, current)))
            _friendPresence?.RememberDisconnect(userId);
        return current;
    }

    /// <summary>
    /// Consulta interna para a projeção de amizades que já confirmou o vínculo vigente e a conta ativa.
    /// Devolve nulo quando a presença não está disponível, para omitir o campo.
    /// </summary>
    internal bool? IsFriendOnline(Guid friendUserId)
    {
        if (_friendPresence is not { } presence) return null;

        var userId = friendUserId.ToString("D");
        lock (presence.SyncRoot)
        {
            var grace = presence.ReadGrace(userId);
            return _byUser.ContainsKey(userId) ? true : grace;
        }
    }

    /// <summary>Fecha a conexão da conta, se houver (conta suspensa, excluída ou trocada). O app reconecta e leva <c>401</c>.</summary>
    public void Drop(string userId)
    {
        if (_byUser.TryGetValue(userId, out var current)) current.Abort();
    }

    /// <summary>
    /// <c>ServerNotice</c> (03 §3.2) para todas as conexões abertas: evento de conexão, sem mesa e com
    /// <c>stateVersion</c> 0, como o <c>SessionReplaced</c>. Devolve quantas conexões aceitaram o envelope.
    /// </summary>
    public int BroadcastNotice(string code, string message)
    {
        var envelope = JsonSerializer.SerializeToElement(
            new EventEnvelope<ServerNoticePayload>(
                EventTypes.ServerNotice, "", null, 0, _time.GetUtcNow().ToUnixTimeMilliseconds(), new ServerNoticePayload(code, message)),
            ContractJson.Options);
        var sent = 0;
        foreach (var connection in _byUser.Values)
            if (connection.IsOpen && connection.TryEnqueue(envelope)) sent++;
        return sent;
    }

    /// <summary>
    /// <c>SessionReplaced</c> (03 §3.1): evento de conexão, como o <c>ClientOutdated</c> — sem mesa, <c>stateVersion</c> 0
    /// (fora da sequência da mesa) e payload vazio.
    /// </summary>
    private JsonElement SessionReplacedEnvelope() =>
        JsonSerializer.SerializeToElement(
            new EventEnvelope<SessionReplacedPayload>(
                EventTypes.SessionReplaced, "", null, 0, _time.GetUtcNow().ToUnixTimeMilliseconds(), new SessionReplacedPayload()),
            ContractJson.Options);
}
