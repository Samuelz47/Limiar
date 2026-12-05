using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;

namespace Limiar.Server.Hubs;

/// <summary>
/// Saída de eventos de uma conexão SignalR (03 §3.2): fila limitada com <b>um único leitor</b> que envia os envelopes
/// em sequência pelo método de cliente <c>Event</c>. Quem enfileira (a thread da mesa, via
/// <see cref="SignalRFrameDispatcher"/>) nunca espera: <see cref="TryEnqueue"/> só escreve na fila. Como o leitor
/// aguarda cada envio antes do próximo, a ordem dos <c>stateVersion</c> por conexão é a ordem de enfileiramento.
/// <para>
/// Cliente lento: se a fila encher (<see cref="Capacity"/> frames pendentes), a conexão é <b>fechada</b> (o resto é
/// descartado). Ao reconectar, o <c>OnConnectedAsync</c> manda um <c>TableSnapshot</c> novo (03 §3.1), então nada se
/// perde; descartar só alguns frames obrigaria o cliente a notar o buraco e pedir <c>Resync</c> sob a mesma pressão.
/// </para>
/// </summary>
public sealed class ClientConnection
{
    /// <summary>Frames pendentes por conexão antes de fechá-la (uma mão tem ~60–100 eventos).</summary>
    public const int DefaultCapacity = 512;

    private readonly Channel<JsonElement> _outbox;
    private readonly Func<JsonElement, Task> _send;
    private readonly Action _abort;
    private readonly ILogger _log;
    private readonly Lock _gate = new(); // escrita × substituição: nada entra na fila depois do SessionReplaced
    private int _state; // 0 aberta; 1 encerrando (substituída/estourou: envia o que já está na fila e fecha); 2 descartando

    /// <param name="send">Envia um envelope para esta conexão (no servidor: <c>IHubContext.Clients.Client(id).SendAsync</c>).</param>
    /// <param name="abort">Fecha a conexão (<c>HubCallerContext.Abort</c>).</param>
    public ClientConnection(
        string connectionId, string userId, Func<JsonElement, Task> send, Action abort, ILogger log, int capacity = DefaultCapacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ConnectionId = connectionId;
        UserId = userId;
        Capacity = capacity;
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _abort = abort ?? throw new ArgumentNullException(nameof(abort));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _outbox = Channel.CreateBounded<JsonElement>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait, // só usamos TryWrite: cheio → false, nunca bloqueia
            AllowSynchronousContinuations = false,
        });
        Completion = Task.Run(PumpAsync);
    }

    /// <summary>Cria a saída de uma conexão do <see cref="TableHub"/>.</summary>
    public static ClientConnection ForHub(
        HubCallerContext context, IHubContext<TableHub> hub, ILogger log, int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(hub);
        var id = context.ConnectionId;
        var client = hub.Clients.Client(id);
        return new ClientConnection(
            id,
            context.UserIdentifier ?? throw new InvalidOperationException("Conexão sem userId."),
            envelope => client.SendAsync(TableHub.ClientEventMethod, envelope),
            context.Abort,
            log,
            capacity);
    }

    public string ConnectionId { get; }

    public string UserId { get; }

    public int Capacity { get; }

    /// <summary>Aceita frames novos (não foi substituída, fechada nem estourou).</summary>
    public bool IsOpen => Volatile.Read(ref _state) == 0;

    /// <summary>Termina quando a fila é fechada e esvaziada.</summary>
    public Task Completion { get; }

    /// <summary>
    /// Enfileira um envelope (JSON exato do fio). Nunca bloqueia nem lança. <c>false</c> se a conexão não aceita
    /// mais frames; fila cheia fecha a conexão (ver resumo da classe).
    /// </summary>
    public bool TryEnqueue(JsonElement envelope)
    {
        lock (_gate)
        {
            if (!IsOpen) return false;
            if (_outbox.Writer.TryWrite(envelope)) return true;
            Volatile.Write(ref _state, 2);
            _outbox.Writer.TryComplete();
        }
        _log.LogWarning("Conexão {ConnectionId}: {Capacity} frames pendentes; cliente lento desconectado (reconecta com TableSnapshot)",
            ConnectionId, Capacity);
        _abort();
        return false;
    }

    /// <summary>
    /// Sessão substituída por outra conexão do mesmo usuário (03 §3.1): <paramref name="lastEnvelope"/>
    /// (<c>SessionReplaced</c>) é o último envelope enviado; depois dele a conexão é fechada e não recebe mais nada.
    /// </summary>
    public void Replace(JsonElement lastEnvelope)
    {
        bool abortNow;
        lock (_gate)
        {
            if (!IsOpen) return;
            abortNow = !_outbox.Writer.TryWrite(lastEnvelope); // fila cheia: fecha sem mais nada
            Volatile.Write(ref _state, abortNow ? 2 : 1);
            _outbox.Writer.TryComplete();
        }
        if (abortNow) _abort();
    }

    /// <summary>A conexão caiu: descarta o que estiver pendente.</summary>
    public void Close()
    {
        lock (_gate)
        {
            Volatile.Write(ref _state, 2);
            _outbox.Writer.TryComplete();
        }
    }

    private async Task PumpAsync()
    {
        await foreach (var envelope in _outbox.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (Volatile.Read(ref _state) == 2) continue; // caiu ou estourou: descarta
            try
            {
                await _send(envelope).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Conexão {ConnectionId}: falha ao enviar frame", ConnectionId);
            }
        }
        if (Volatile.Read(ref _state) == 1)
            _abort(); // substituída: SessionReplaced já foi o último envio
    }
}
