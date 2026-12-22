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

    /// <summary>
    /// Prazo duro para fechar a conexão substituída (SEC-T12-07): mesmo com o envio do <c>SessionReplaced</c> travado
    /// (socket sem ACK), ela é abortada no máximo este tempo depois de <see cref="Replace"/>.
    /// </summary>
    public static readonly TimeSpan DefaultReplacedAbortTimeout = TimeSpan.FromSeconds(5);

    private readonly Channel<JsonElement> _outbox;
    private readonly Func<JsonElement, Task> _send;
    private readonly Action _abort;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly TimeSpan _replacedAbortTimeout;
    private readonly Lock _gate = new(); // escrita × substituição: nada entra na fila depois do SessionReplaced
    private int _state; // 0 aberta; 1 encerrando (substituída/estourou: envia o que já está na fila e fecha); 2 descartando
    private int _replaced; // 1 depois de Replace (mesmo que a fila já estivesse cheia)
    private int _aborted; // _abort é chamado uma única vez
    private ITimer? _replacedTimer;

    /// <param name="send">Envia um envelope para esta conexão (no servidor: <c>IHubContext.Clients.Client(id).SendAsync</c>).</param>
    /// <param name="abort">Fecha a conexão (<c>HubCallerContext.Abort</c>).</param>
    /// <param name="time">Relógio dos timers (padrão <see cref="TimeProvider.System"/>).</param>
    /// <param name="replacedAbortTimeout">Prazo duro após <see cref="Replace"/> (padrão <see cref="DefaultReplacedAbortTimeout"/>).</param>
    public ClientConnection(
        string connectionId, string userId, Func<JsonElement, Task> send, Action abort, ILogger log, int capacity = DefaultCapacity,
        TimeProvider? time = null, TimeSpan? replacedAbortTimeout = null)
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
        _time = time ?? TimeProvider.System;
        _replacedAbortTimeout = replacedAbortTimeout ?? DefaultReplacedAbortTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_replacedAbortTimeout, TimeSpan.Zero, nameof(replacedAbortTimeout));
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
        HubCallerContext context, IHubContext<TableHub> hub, ILogger log, int capacity = DefaultCapacity,
        TimeProvider? time = null, TimeSpan? replacedAbortTimeout = null)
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
            capacity,
            time,
            replacedAbortTimeout);
    }

    public string ConnectionId { get; }

    public string UserId { get; }

    public int Capacity { get; }

    /// <summary>Aceita frames novos (não foi substituída, fechada nem estourou).</summary>
    public bool IsOpen => Volatile.Read(ref _state) == 0;

    /// <summary>Foi substituída por outra conexão do mesmo usuário: não deve mais responder comandos (SEC-T12-07).</summary>
    public bool IsReplaced => Volatile.Read(ref _replaced) == 1;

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
        AbortOnce();
        return false;
    }

    /// <summary>
    /// Sessão substituída por outra conexão do mesmo usuário (03 §3.1): <paramref name="lastEnvelope"/>
    /// (<c>SessionReplaced</c>) é o último envelope enviado; depois dele a conexão é fechada e não recebe mais nada.
    /// A conexão é fechada assim que esse envio termina ou, se ele travar, no máximo <c>replacedAbortTimeout</c>
    /// depois desta chamada (SEC-T12-07).
    /// </summary>
    public void Replace(JsonElement lastEnvelope)
    {
        bool abortNow;
        lock (_gate)
        {
            Volatile.Write(ref _replaced, 1);
            if (!IsOpen) return;
            abortNow = !_outbox.Writer.TryWrite(lastEnvelope); // fila cheia: fecha sem mais nada
            Volatile.Write(ref _state, abortNow ? 2 : 1);
            _outbox.Writer.TryComplete();
            if (!abortNow)
                Interlocked.Exchange(ref _replacedTimer,
                    _time.CreateTimer(static s => ((ClientConnection)s!).OnReplacedTimeout(), this, _replacedAbortTimeout, Timeout.InfiniteTimeSpan));
        }
        if (abortNow) AbortOnce();
        else if (Volatile.Read(ref _aborted) == 1) Interlocked.Exchange(ref _replacedTimer, null)?.Dispose(); // o envio terminou antes do timer existir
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

    /// <summary>Fecha a conexão, descartando o pendente (ex.: a mesa recusou a inscrição). O app reconecta e recebe o snapshot.</summary>
    public void Abort()
    {
        Close();
        AbortOnce();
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
            AbortOnce(); // substituída: SessionReplaced já foi o último envio
    }

    private void OnReplacedTimeout()
    {
        if (Volatile.Read(ref _aborted) == 1) return;
        _log.LogInformation("Conexão {ConnectionId} substituída não fechou em {Timeout}; abortando", ConnectionId, _replacedAbortTimeout);
        Volatile.Write(ref _state, 2); // o que ainda estiver na fila é descartado
        AbortOnce();
    }

    /// <summary>Chama <c>_abort</c> uma única vez (fila cheia, fim do envio pós-substituição ou prazo duro).</summary>
    private void AbortOnce()
    {
        if (Interlocked.Exchange(ref _aborted, 1) == 1) return;
        Interlocked.Exchange(ref _replacedTimer, null)?.Dispose();
        try
        {
            _abort();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Conexão {ConnectionId}: falha ao abortar", ConnectionId);
        }
    }
}
