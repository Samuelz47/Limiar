using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Limiar.Bots;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using ContractBetAction = Limiar.Contracts.BetAction;
using ContractHitDecision = Limiar.Contracts.HitDecision;
using EngineBetAction = Limiar.Engine.Betting.BetAction;
using EngineHitDecision = Limiar.Engine.Hand.HitDecision;

namespace Limiar.HeadlessClient;

/// <summary>Opções de um <see cref="HeadlessPlayer"/>.</summary>
public sealed record HeadlessOptions
{
    public string Tier { get; init; } = "rookie";
    public long BuyIn { get; init; } = 600;

    /// <summary>Atraso aleatório antes de enviar a intenção (simula "pensar"); 0 = age na hora.</summary>
    public int ThinkMinMs { get; init; }
    public int ThinkMaxMs { get; init; }

    /// <summary>Não envia se faltar menos que isso para o prazo do servidor: o timeout é do servidor (regra de ouro 4).</summary>
    public long MinRemainingMs { get; init; } = 150;

    /// <summary>
    /// A cada N decisões de aposta/compra, chama <c>Resync</c> e confere que a <c>SeatView</c> reconstruída pelos
    /// eventos é igual à do snapshot (detector de dessincronização). 0 = desligado.
    /// </summary>
    public int VerifyEvery { get; init; }

    /// <summary>
    /// Intervalo mínimo entre chamadas ao hub (03 §3.3: 10/s por conexão, janela deslizante; 115 ms = ~9/s, com folga).
    /// 0 desliga (testes com o limite do servidor aberto e relógio virtual).
    /// </summary>
    public int MinSpacingMs { get; init; } = 115;

    /// <summary>Aceita a <c>RebuyOffer</c> (recompra mínima).</summary>
    public bool AutoRebuy { get; init; } = true;

    /// <summary>Volta ao matchmaking se for removido (broke/afk) enquanto a execução segue.</summary>
    public bool Rejoin { get; init; } = true;

    /// <summary>Relógio local em epoch ms UTC (injetável para teste).</summary>
    public Func<long> NowMs { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Espera antes de cada tentativa de reconexão (03 §3.1: 0, 1, 2, 5, 10 s e depois a cada 10 s).</summary>
    public IReadOnlyList<int> ReconnectBackoffMs { get; init; } = [0, 1_000, 2_000, 5_000, 10_000];

    /// <summary>
    /// Medidas de latência (M4-T14, <c>04</c> B4): <c>("ack", ms)</c> do envio de uma ação ao ack, e <c>("event", ms)</c>
    /// do envio ao evento público que a aplica (<c>BetPlaced</c>/<c>PlayerHit</c>/<c>PlayerStayed</c>/<c>PlayerReady</c>
    /// do próprio assento). O relógio começa depois do auto-limite de ritmo, na hora em que o comando sai. Nulo = não mede.
    /// </summary>
    public Action<string, double>? OnLatency { get; init; }
}

/// <summary>Contadores compartilhados entre os clientes de uma execução.</summary>
public sealed class HeadlessStats
{
    private readonly ConcurrentDictionary<string, byte> _hands = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _handsByTable = new(StringComparer.Ordinal);

    /// <summary>Mãos distintas terminadas (<c>HandEnded</c> de qualquer mesa; vários clientes da mesma mesa contam uma só vez).</summary>
    public int HandsCompleted => _hands.Count;

    public IReadOnlyDictionary<string, long> HandsByTable => _handsByTable;

    public void RecordHand(string tableId, Guid handId)
    {
        if (_hands.TryAdd($"{tableId}|{handId}", 0))
            _handsByTable.AddOrUpdate(tableId, 1, (_, n) => n + 1);
    }
}

/// <summary>
/// Cliente que joga sozinho pelo SignalR real (03 §3): reconstrói o estado só do <c>TableSnapshot</c> e dos eventos
/// (<see cref="TableModel"/>), decide com a <see cref="BotPolicy"/> da produção a partir da projeção que recebeu
/// (nunca do estado do servidor) e envia só intenções (<c>ChooseReveal</c>, <c>HitOrStay</c>, <c>PlaceBet</c>).
/// <list type="bullet">
/// <item>Versões: <c>v == last+1</c> aplica, <c>v ≤ last</c> ignora, <c>v &gt; last+1</c> chama <c>Resync</c> (03 §3.2),
/// guardando os eventos que chegam durante o <c>Resync</c> e aplicando só os mais novos que o snapshot.</item>
/// <item>Tempo: <c>deadline − (agora + offset)</c>, com <c>offset = serverTime − relógio local</c> (mediana das últimas
/// 5 amostras); sem tempo suficiente não envia e deixa o servidor decidir o timeout.</item>
/// <item>Reconexão: ao cair, reabre com backoff e nova conexão; o servidor reenvia o snapshot se estiver sentado.</item>
/// </list>
/// </summary>
public sealed class HeadlessPlayer : IAsyncDisposable
{
    private readonly string _userId;
    private readonly Func<Task<HubConnection>> _connect;
    private readonly BotPolicy _policy;
    private readonly BotProfile _profile;
    private readonly byte[] _secret;
    private readonly HeadlessOptions _options;
    private readonly HeadlessStats _stats;
    private readonly Random _rng;

    private readonly Lock _gate = new();
    private readonly TableModel _model = new();
    private readonly List<JsonElement> _buffer = [];
    private readonly HashSet<long> _drop = [];
    private readonly HashSet<(Guid, int)> _doneTurns = [];
    private readonly HashSet<(Guid, int)> _inflightTurns = [];
    private readonly HashSet<Guid> _doneReveals = [];
    private readonly HashSet<Guid> _inflightReveals = [];
    private readonly List<long> _offsets = [];
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly ConcurrentQueue<string> _fallbacks = new();
    private readonly ConcurrentQueue<string> _desyncs = new();
    private readonly ConcurrentDictionary<string, int> _rejected = new(StringComparer.Ordinal);

    private HubConnection? _connection;
    private long _last = -1;
    private bool _resyncing;
    private bool _stopping;
    private bool _chaosDrop;
    private bool _wantTable = true;
    private int _pending;
    private long _arrived = -1;
    private int _decisions;
    private int _received;
    private int _verifyCounter;
    private long _actionSentAt; // Stopwatch.GetTimestamp() da última ação ainda sem evento (0 = nenhuma)

    public HeadlessPlayer(
        string userId, Func<Task<HubConnection>> connect, BotPolicy policy, BotProfile profile, byte[] secret,
        HeadlessOptions options, HeadlessStats stats, int seed = 0)
    {
        _userId = userId;
        _connect = connect;
        _policy = policy;
        _profile = profile;
        _secret = secret;
        _options = options;
        _stats = stats;
        _rng = new Random(seed);
    }

    public string UserId => _userId;
    public BotProfile Profile => _profile;

    public int Received => Volatile.Read(ref _received);
    public int Decisions => Volatile.Read(ref _decisions);
    public int Resyncs { get; private set; }
    public int Reconnects { get; private set; }
    public int UnexpectedDisconnects { get; private set; }
    public int LateSkips { get; private set; }
    public int VerifyChecks { get; private set; }
    public int VerifySkips { get; private set; }
    public int HandsSeen { get; private set; }
    public int Rebuys { get; private set; }
    public int Rejoins { get; private set; }
    public bool SessionReplaced { get; private set; }

    /// <summary>Saldo insuficiente: o cliente para de tentar entrar numa mesa.</summary>
    public bool Broke { get; private set; }

    /// <summary>Erros inesperados (acks recusados, exceções de invocação fora de reconexão, falha de conexão).</summary>
    public IReadOnlyList<string> Errors => [.. _errors];

    /// <summary><c>BOT_FALLBACK</c> (a <see cref="BotPolicy"/> teve de trocar uma ação ilegal): bug do cliente ou do contrato.</summary>
    public IReadOnlyList<string> Fallbacks => [.. _fallbacks];

    /// <summary>Divergências entre o modelo por eventos e o snapshot (ver <see cref="HeadlessOptions.VerifyEvery"/>).</summary>
    public IReadOnlyList<string> Desyncs => [.. _desyncs];

    public IReadOnlyDictionary<string, int> RejectedByCode => _rejected;

    public bool Seated { get { lock (_gate) return _model.YourSeat is not null && !_model.Removed && _last >= 0; } }
    public int? Seat { get { lock (_gate) return _model.YourSeat; } }
    public string? TableId { get { lock (_gate) return _model.TableId; } }
    public long LastVersion { get { lock (_gate) return _last; } }

    /// <summary>Maior versão que chegou a este cliente, contando a "perdida" pelo teste (<see cref="DropVersion"/>).</summary>
    public long LastArrived { get { lock (_gate) return Math.Max(_arrived, _last); } }

    /// <summary>Há trabalho em andamento (comando em voo, <c>Resync</c>, reconexão): o teste não deve avançar o relógio.</summary>
    public bool Busy => Volatile.Read(ref _pending) > 0;

    /// <summary>Devendo uma ação que vai tomar sozinho (turno aberto ou escolha de carta pendente).</summary>
    public bool OwesAction
    {
        get
        {
            lock (_gate)
            {
                if (_stopping || _model.HandId is not { } handId || _model.YourSeat is not { } me) return false;
                if (_model.Turn is { Legal: not null } t && t.Seat == me && !_doneTurns.Contains((handId, t.TurnId))) return true;
                return _model.MustChooseReveal && !_doneReveals.Contains(handId);
            }
        }
    }

    /// <summary>Simula a perda do frame com essa versão (o cliente nunca o vê).</summary>
    public void DropVersion(long version)
    {
        lock (_gate) _drop.Add(version);
    }

    // ------------------------------------------------------------ ciclo de vida

    public async Task StartAsync()
    {
        var connection = await _connect();
        Attach(connection);
        await connection.StartAsync();
        await SyncClockAsync(connection);
    }

    /// <summary><c>JoinMatchmaking</c>; <c>ALREADY_SEATED</c> é normal depois de reconectar.</summary>
    public async Task JoinAsync()
    {
        var connection = _connection ?? throw new InvalidOperationException("Não conectado.");
        try
        {
            var ack = await PacedAsync<CommandAck>(connection, "JoinMatchmaking",
                new JoinMatchmakingCommand(Guid.NewGuid(), _options.Tier, _options.BuyIn));
            if (ack.Ok || ack.Error?.Code == ErrorCodes.AlreadySeated) return;
            if (ack.Error?.Code is ErrorCodes.InsufficientBalance or ErrorCodes.InvalidBuyIn)
            {
                Broke = true;
                _wantTable = false;
                return;
            }
            Fail($"JoinMatchmaking: {ack.Error?.Code}");
        }
        catch (Exception e) when (!_stopping)
        {
            Fail($"JoinMatchmaking: {e.GetType().Name}");
        }
    }

    /// <summary>Derruba a conexão (como a rede); o laço de reconexão a reabre.</summary>
    public async Task DropConnectionAsync()
    {
        var connection = _connection;
        if (connection is null || _stopping) return;
        _chaosDrop = true;
        await connection.StopAsync();
    }

    /// <summary>
    /// Começo do encerramento: não decide mais nada nem volta para a fila. O <see cref="HeadlessRunner"/> chama em
    /// todos antes de qualquer um sair, porque a saída de um oponente no meio da mão a encerra por W.O. e a ação ainda
    /// em voo do vizinho volta <c>STALE_TURN</c> (resposta certa do servidor, artefato do fim da execução).
    /// </summary>
    public void BeginStop()
    {
        lock (_gate)
        {
            _stopping = true;
            _wantTable = false;
        }
    }

    /// <summary>Sai da mesa (se sentado) e fecha a conexão.</summary>
    public async Task StopAsync()
    {
        string? tableId;
        lock (_gate)
        {
            _stopping = true;
            _wantTable = false;
            tableId = _model.Removed ? null : _model.TableId; // removido: o servidor já o tirou do assento
        }
        var connection = _connection;
        if (connection is null) return;
        try
        {
            if (tableId is not null && connection.State == HubConnectionState.Connected)
                await PacedAsync<CommandAck>(connection, "LeaveTable", new LeaveTableCommand(Guid.NewGuid(), tableId));
        }
        catch (Exception)
        {
            // saída é melhor esforço: o servidor remove o assento por AFK/queda de qualquer forma
        }
        await connection.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        if (_connection is { } c) await c.DisposeAsync();
    }

    private void Attach(HubConnection connection)
    {
        _connection = connection;
        connection.On<JsonElement>(HubNames.ClientEventMethod, e => OnEvent(connection, e));
        connection.Closed += ex => OnClosed(connection, ex);
    }

    // ------------------------------------------------------------ conexão

    private Task OnClosed(HubConnection closed, Exception? ex)
    {
        if (_stopping || SessionReplaced || !ReferenceEquals(closed, _connection)) return Task.CompletedTask;
        if (!_chaosDrop)
        {
            UnexpectedDisconnects++;
            if (ex is not null) _errors.Enqueue($"conexão caiu: {ex.GetType().Name}");
        }
        _chaosDrop = false;
        Interlocked.Increment(ref _pending);
        _ = Task.Run(ReconnectLoopAsync);
        return Task.CompletedTask;
    }

    private async Task ReconnectLoopAsync()
    {
        try
        {
            for (var attempt = 0; !_stopping && !SessionReplaced; attempt++)
            {
                var wait = _options.ReconnectBackoffMs[Math.Min(attempt, _options.ReconnectBackoffMs.Count - 1)];
                if (wait > 0) await Task.Delay(wait);
                if (_stopping) return;
                try
                {
                    var connection = await _connect();
                    lock (_gate)
                    {
                        _last = -1;
                        _resyncing = false;
                        _buffer.Clear();
                    }
                    Attach(connection);
                    await connection.StartAsync();
                    Reconnects++;
                    await SyncClockAsync(connection);
                    if (_wantTable) await JoinAsync(); // ALREADY_SEATED se o servidor ainda o mantém sentado
                    return;
                }
                catch (Exception) when (!_stopping)
                {
                    // tenta de novo com o próximo backoff
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _pending);
        }
    }

    private async Task SyncClockAsync(HubConnection connection)
    {
        var sent = _options.NowMs();
        var ack = await PacedAsync<CommandAck<SyncClockResult>>(connection, "SyncClock", new SyncClockCommand(sent));
        if (ack.Ok && ack.Payload is { } r)
            lock (_gate)
                if (!_offsetsFromEvents) // calibração inicial: o 1º envelope já tem o relógio da mesa e a substitui
                    AddOffset(r.ServerTime - (sent + _options.NowMs()) / 2);
    }

    private bool _offsetsFromEvents;

    /// <summary>Amostra <c>serverTime − relógio local</c> de um envelope (03 §3.2); a mediana das últimas 5 é o offset.</summary>
    private void AddEventOffset(long offset)
    {
        if (!_offsetsFromEvents)
        {
            _offsetsFromEvents = true;
            _offsets.Clear();
        }
        AddOffset(offset);
    }

    private void AddOffset(long offset)
    {
        _offsets.Add(offset);
        if (_offsets.Count > 5) _offsets.RemoveAt(0);
    }

    private long ServerNow()
    {
        lock (_gate)
        {
            var sorted = _offsets.Order().ToList();
            return _options.NowMs() + (sorted.Count == 0 ? 0 : sorted[sorted.Count / 2]);
        }
    }

    // ------------------------------------------------------------ recepção (03 §3.2)

    private void OnEvent(HubConnection from, JsonElement raw)
    {
        if (!ReferenceEquals(from, _connection)) return;
        var e = raw.Clone();
        lock (_gate)
        {
            Interlocked.Increment(ref _received);
            var type = e.GetProperty("type").GetString()!;
            if (type is EventTypes.SessionReplaced or EventTypes.ClientOutdated)
            {
                if (type == EventTypes.SessionReplaced) SessionReplaced = true;
                else Fail("ClientOutdated");
                return;
            }
            if (e.TryGetProperty("serverTime", out var st) && st.ValueKind == JsonValueKind.Number)
                AddEventOffset(st.GetInt64() - _options.NowMs());
            if (type == EventTypes.TableSnapshot)
            {
                ApplySnapshot(e);
                return;
            }

            var v = e.GetProperty("stateVersion").GetInt64();
            _arrived = Math.Max(_arrived, v);
            if (_drop.Remove(v)) return; // "perdido" na rede
            if (_resyncing)
            {
                _buffer.Add(e);
                return;
            }
            if (_last < 0 || v <= _last) return;
            if (v > _last + 1)
            {
                _buffer.Add(e);
                StartResync();
                return;
            }
            Apply(e, v);
        }
    }

    private void StartResync()
    {
        _resyncing = true;
        Resyncs++;
        var tableId = _model.TableId!;
        var connection = _connection!;
        Interlocked.Increment(ref _pending);
        _ = Task.Run(async () =>
        {
            try
            {
                var ack = await PacedAsync<CommandAck<JsonElement>>(connection, "Resync", new ResyncCommand(tableId));
                lock (_gate)
                {
                    _resyncing = false;
                    if (!ack.Ok)
                    {
                        Fail($"Resync: {ack.Error?.Code}");
                        return;
                    }
                    ApplySnapshot(ack.Payload);
                    var pending = _buffer.OrderBy(b => b.GetProperty("stateVersion").GetInt64()).ToList();
                    _buffer.Clear();
                    foreach (var b in pending)
                    {
                        var v = b.GetProperty("stateVersion").GetInt64();
                        if (v <= _last) continue;
                        if (v > _last + 1)
                        {
                            _buffer.AddRange(pending.Where(x => x.GetProperty("stateVersion").GetInt64() >= v));
                            StartResync();
                            return;
                        }
                        Apply(b, v);
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_gate) _resyncing = false;
                if (!_stopping) Fail($"Resync: {ex.GetType().Name}");
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    private void ApplySnapshot(JsonElement e)
    {
        var v = e.GetProperty("stateVersion").GetInt64();
        if (v < _last) return; // snapshot mais velho que o que já temos
        _last = v;
        _model.Apply(e);
        Evaluate();
    }

    private void Apply(JsonElement e, long version)
    {
        _last = version;
        var type = e.GetProperty("type").GetString()!;
        var payload = e.GetProperty("payload");
        _model.Apply(e);
        if (_actionSentAt != 0 && type is EventTypes.BetPlaced or EventTypes.PlayerHit or EventTypes.PlayerStayed or EventTypes.PlayerReady
            && payload.TryGetProperty("seat", out var seatEl) && seatEl.GetInt32() == _model.YourSeat)
        {
            _options.OnLatency?.Invoke("event", Stopwatch.GetElapsedTime(_actionSentAt).TotalMilliseconds);
            _actionSentAt = 0;
        }
        switch (type)
        {
            case EventTypes.HandEnded:
                HandsSeen++;
                if (_model.TableId is { } tableId && e.GetProperty("handId").ValueKind == JsonValueKind.String)
                    _stats.RecordHand(tableId, e.GetProperty("handId").GetGuid());
                break;
            case EventTypes.RebuyOffer when _options.AutoRebuy && !_stopping:
                StartRebuy(payload.GetProperty("min").GetInt64());
                break;
            case EventTypes.PlayerRemoved when _model.Removed && _wantTable && _options.Rejoin && !_stopping:
                StartRejoin();
                break;
        }
        Evaluate();
    }

    // ------------------------------------------------------------ decisões

    private sealed record Pending(
        Guid HandId, string TableId, int Seat, SeatView View, LegalActions? Legal, long TurnId, long Deadline, bool IsReveal, string? LegalRaw);

    /// <summary>Chamado com o lock: vê se o estado atual pede uma ação do próprio jogador (ainda não enviada).</summary>
    private void Evaluate()
    {
        if (_stopping || _model.HandId is not { } handId || _model.YourSeat is not { } me || _model.TableId is not { } tableId)
            return;

        if (_model.MustChooseReveal && _model.RevealDeadline is { } revealDeadline
            && !_doneReveals.Contains(handId) && _inflightReveals.Add(handId))
        {
            if (_model.ToSeatView() is { } view)
                Queue(new Pending(handId, tableId, me, view, null, 0, revealDeadline, true, null));
            else
                _inflightReveals.Remove(handId);
        }

        if (_model.Turn is { Legal: not null } t && t.Seat == me && !_doneTurns.Contains((handId, t.TurnId))
            && _inflightTurns.Add((handId, t.TurnId)))
        {
            if (_model.ToSeatView() is { } view)
                Queue(new Pending(handId, tableId, me, view, _model.BettingLegal(), t.TurnId, t.Deadline, false, t.Legal!.Value.GetRawText()));
            else
                _inflightTurns.Remove((handId, t.TurnId));
        }
    }

    private void Queue(Pending p)
    {
        Interlocked.Increment(ref _pending);
        _ = Task.Run(async () =>
        {
            try
            {
                await ActAsync(p);
            }
            catch (Exception e) when (!_stopping)
            {
                Fail($"decisão: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                lock (_gate)
                {
                    _inflightReveals.Remove(p.HandId);
                    _inflightTurns.Remove((p.HandId, (int)p.TurnId));
                }
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    private async Task ActAsync(Pending p)
    {
        if (_options.ThinkMaxMs > 0)
            await Task.Delay(_options.ThinkMinMs + _rng.Next(_options.ThinkMaxMs - _options.ThinkMinMs + 1));

        if (!p.IsReveal && _options.VerifyEvery > 0 && Interlocked.Increment(ref _verifyCounter) % _options.VerifyEvery == 0)
            await VerifyAsync(p);

        var remaining = p.Deadline - ServerNow();
        if (remaining < _options.MinRemainingMs)
        {
            LateSkips++;
            return;
        }

        // Só a projeção que o cliente recebeu + o legal do fio: o mesmo que um humano no assento (regra de ouro 8).
        var ctx = new BotContext(p.View, p.Legal, _profile, new SeededRandomSource(BotSeed.Compute(p.HandId, p.Seat, p.TurnId, _secret)));
        var decision = _policy.Decide(ctx);
        if (decision is null)
            return;
        Interlocked.Increment(ref _decisions);
        if (decision.IsFallback)
            _fallbacks.Enqueue($"mão {p.HandId} assento {p.Seat}: {decision.FallbackReason}");

        var connection = _connection!;
        CommandAck ack;
        string method;
        try
        {
            switch (decision.Command)
            {
                case ChooseReveal c:
                    method = "ChooseReveal";
                    ack = await ActionAsync(connection, method, new ChooseRevealCommand(Guid.NewGuid(), p.TableId, p.HandId, c.Slot));
                    if (ack.Ok) lock (_gate) _model.NoteOwnChoice(c.Slot);
                    break;
                case HitOrStay h:
                    method = "HitOrStay";
                    ack = await ActionAsync(connection, method, new HitOrStayCommand(
                        Guid.NewGuid(), p.TableId, p.HandId, (int)h.TurnId,
                        h.Decision == EngineHitDecision.Hit ? ContractHitDecision.Hit : ContractHitDecision.Stay));
                    break;
                case PlaceBet b:
                    method = "PlaceBet";
                    ack = await ActionAsync(connection, method, new PlaceBetCommand(
                        Guid.NewGuid(), p.TableId, p.HandId, (int)b.TurnId, Map(b.Action), b.Amount));
                    break;
                default:
                    Fail($"comando inesperado da BotPolicy: {decision.Command}");
                    return;
            }
        }
        catch (Exception e) when (!_stopping)
        {
            // Conexão caiu no meio do comando: o snapshot da reconexão reabre a decisão (não conta como erro se reconectou).
            if (!Reconnecting()) Fail($"envio: {e.GetType().Name}");
            return;
        }

        if (ack.Ok)
        {
            lock (_gate)
            {
                if (p.IsReveal) _doneReveals.Add(p.HandId);
                else _doneTurns.Add((p.HandId, (int)p.TurnId));
            }
            return;
        }
        var code = ack.Error?.Code ?? "?";
        _rejected.AddOrUpdate(code, 1, (_, n) => n + 1);
        if (_stopping) return; // encerramento: ver BeginStop
        // Mão, turno e prazo no texto: o handoff QA → BE pede o handId (AGENTS.md §3).
        Fail($"{method}: {code} (mesa {p.TableId}, mão {p.HandId}, assento {p.Seat}, turno {p.TurnId}, restavam {p.Deadline - ServerNow()} ms)");
    }

    private long _nextSendAt;

    /// <summary>
    /// Toda chamada ao hub (comando, <c>Resync</c>, <c>SyncClock</c>) conta no rate limit da conexão, e o 3º excesso em
    /// 60 s a fecha: o cliente se auto-limita a ~9 chamadas/s em vez de depender do <c>RATE_LIMITED</c>.
    /// </summary>
    private async Task<T> PacedAsync<T>(HubConnection connection, string method, object arg, Action? onSend = null)
    {
        long wait;
        lock (_pace)
        {
            var now = Environment.TickCount64;
            var at = Math.Max(now, _nextSendAt);
            _nextSendAt = at + _options.MinSpacingMs;
            wait = at - now;
        }
        if (wait > 0) await Task.Delay((int)wait);
        onSend?.Invoke();
        return await connection.InvokeAsync<T>(method, arg);
    }

    private readonly object _pace = new();

    /// <summary>Uma ação do jogador (<see cref="PacedAsync{T}"/>) com as medidas de <see cref="HeadlessOptions.OnLatency"/>.</summary>
    private async Task<CommandAck> ActionAsync(HubConnection connection, string method, object arg)
    {
        if (_options.OnLatency is null) return await PacedAsync<CommandAck>(connection, method, arg);
        long sent = 0;
        var ack = await PacedAsync<CommandAck>(connection, method, arg, () =>
        {
            sent = Stopwatch.GetTimestamp();
            lock (_gate) _actionSentAt = sent;
        });
        _options.OnLatency("ack", Stopwatch.GetElapsedTime(sent).TotalMilliseconds);
        return ack;
    }

    private bool Reconnecting() => Volatile.Read(ref _pending) > 1 || _connection?.State != HubConnectionState.Connected;

    private static ContractBetAction Map(EngineBetAction a) => a switch
    {
        EngineBetAction.Check => ContractBetAction.Check,
        EngineBetAction.Call => ContractBetAction.Call,
        EngineBetAction.Bet => ContractBetAction.Bet,
        EngineBetAction.Raise => ContractBetAction.Raise,
        EngineBetAction.AllIn => ContractBetAction.AllIn,
        EngineBetAction.Fold => ContractBetAction.Fold,
        _ => throw new ArgumentOutOfRangeException(nameof(a), a, null),
    };

    // ------------------------------------------------------------ recompra e volta à mesa

    private void StartRebuy(long amount)
    {
        var tableId = _model.TableId;
        var connection = _connection;
        if (tableId is null || connection is null) return;
        Interlocked.Increment(ref _pending);
        _ = Task.Run(async () =>
        {
            try
            {
                var ack = await PacedAsync<CommandAck>(connection, "Rebuy", new RebuyCommand(Guid.NewGuid(), tableId, amount));
                if (ack.Ok) Rebuys++;
                else if (ack.Error?.Code == ErrorCodes.InsufficientBalance) Broke = true;
                else Fail($"Rebuy: {ack.Error?.Code}");
            }
            catch (Exception e) when (!_stopping)
            {
                Fail($"Rebuy: {e.GetType().Name}");
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    private void StartRejoin()
    {
        Rejoins++;
        Interlocked.Increment(ref _pending);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300);
                if (!_stopping && _wantTable) await JoinAsync();
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    // ------------------------------------------------------------ verificação contra o snapshot

    /// <summary>
    /// Chama <c>Resync</c> e compara a <see cref="SeatView"/> do modelo por eventos com a do snapshot (mesma
    /// <c>stateVersion</c>). Divergência = o cliente dessincronizou (ou o contrato não carrega o que ele precisa).
    /// </summary>
    private async Task VerifyAsync(Pending p)
    {
        string mine;
        long version;
        lock (_gate)
        {
            if (_resyncing || _model.ToSeatView() is not { } view)
            {
                VerifySkips++;
                return;
            }
            mine = ViewFingerprint.Of(view, _model.Turn?.Legal);
            version = _last;
        }

        var connection = _connection!;
        var ack = await PacedAsync<CommandAck<JsonElement>>(connection, "Resync", new ResyncCommand(p.TableId));
        if (!ack.Ok)
        {
            Fail($"Resync (verificação): {ack.Error?.Code}");
            return;
        }
        var snapshot = ack.Payload;
        if (snapshot.GetProperty("stateVersion").GetInt64() != version)
        {
            VerifySkips++;
            return;
        }
        var other = new TableModel();
        other.Apply(snapshot);
        if (other.ToSeatView() is not { } snapView)
        {
            VerifySkips++;
            return;
        }
        VerifyChecks++;
        var theirs = ViewFingerprint.Of(snapView, other.Turn?.Legal);
        if (mine != theirs)
            _desyncs.Enqueue($"mão {p.HandId} v{version}: eventos={mine} | snapshot={theirs}");
    }

    private void Fail(string message) => _errors.Enqueue(message);
}

/// <summary>Constantes do hub (03 §3.1–3.2) para não depender do projeto do servidor.</summary>
public static class HubNames
{
    public const string Path = "/hubs/table";
    public const string ClientEventMethod = "Event";
}
