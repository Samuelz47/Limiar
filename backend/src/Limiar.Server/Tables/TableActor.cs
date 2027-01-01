using System.Collections.Immutable;
using System.Threading.Channels;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

/// <summary>
/// Dono de uma mesa em memória (03 §1). Toda mudança passa por uma <see cref="Channel{T}"/> com <b>um único
/// leitor</b>: comandos do hub/matchmaker e disparos de timer viram mensagens processadas uma por vez, então o
/// estado da mesa não tem locks. O estado é o <see cref="TableState"/> imutável de <see cref="TableEngine"/>;
/// a mesa só acrescenta tempo e agendamento:
/// <list type="bullet">
/// <item><c>TurnTimeout(turnId)</c> no prazo de cada turno (10.000 ms, 03 §2.2), via <see cref="TurnScheduler"/>;
/// timeout de turno antigo é descartado (AFK-05).</item>
/// <item>Decisão dos bots com atraso uniforme de 2.000–4.000 ms (01 §9.1), pela mesma validação dos humanos
/// (regra de ouro 8).</item>
/// <item><c>HandCleanup</c> em <c>NextHandAtMs</c>, <c>RebuyTimeout</c> no fim da janela de recompra e início
/// automático da mão com ≥ 4 prontos.</item>
/// </list>
/// Os eventos de cada comando aplicado saem, na ordem, por <see cref="ITableEventSink"/>. Fluxos de dinheiro
/// (sair, recompra, livro de fichas) ficam em <c>TableActor.Cash.cs</c>; a saída por mão, em <c>TableActor.Leave.cs</c>; o teto do que vem do cliente, em
/// <c>TableActor.Inbox.cs</c>.
/// </summary>
public sealed partial class TableActor : IAsyncDisposable
{
    private readonly TableActorServices _services;
    private readonly Channel<TableMessage> _inbox;
    private readonly TurnScheduler _turns;
    private readonly Task _loop;
    private readonly bool _privateTable;

    // Estado abaixo: só a thread do leitor da fila toca (sem locks).
    private readonly Dictionary<string, BotProfile> _botProfiles = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (long TurnId, IDisposable Timer)> _botTimers = [];
    private readonly Dictionary<int, (long DeadlineMs, IDisposable Timer)> _rebuyTimers = [];
    private (long HandNumber, IDisposable Timer)? _cleanupTimer;
    private readonly List<BotSwapMessage> _pendingSwaps = [];
    private (long HoldId, IDisposable Timer)? _startHold; // início automático segurado por troca bot → humano
    private bool _initialHold; // trava inicial própria da mesa privada, sem timer (03 §3.12.2, SEC-S1-179)
    private readonly HashSet<string> _serverRemovals = new(StringComparer.Ordinal); // saída decidida pelo servidor (03 §3.12.5, SEC-S1-180)
    private long _holdSequence;
    private TableActorState _current; // escrito só pelo leitor; lido de fora por Volatile.Read (snapshot imutável)
    private bool _draining; // deploy em curso (03 §9): sem nova mão; encerra no próximo HandCleanup
    private int _disposed;

    public TableActor(string tableId, TableConfig config, TableActorServices services, bool privateTable = false, bool holdStart = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        ArgumentNullException.ThrowIfNull(services);
        services.Validate();

        _services = services;
        _privateTable = privateTable;
        _initialHold = holdStart;
        _current = new TableActorState(tableId, TableState.Create(config), 0);
        _inbox = Channel.CreateUnbounded<TableMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _turns = new TurnScheduler(services.Clock, (turnId, deadline) => Post(new TurnTimeoutDue(turnId, deadline)));
        _loop = Task.Run(RunAsync);
    }

    public string TableId => _current.TableId;

    /// <summary>Último estado publicado (imutável). Para ler junto com a fila de eventos, use <see cref="InvokeAsync{T}"/>.</summary>
    public TableActorState Current => Volatile.Read(ref _current);

    /// <summary>Termina quando a fila é fechada por <see cref="DisposeAsync"/> e esvaziada.</summary>
    public Task Completion => _loop;

    /// <summary>
    /// Envia um comando de jogador: <see cref="LeaveTable"/> ou <see cref="PlayHand"/>
    /// com <see cref="ChooseReveal"/>, <see cref="PlaceBet"/> ou <see cref="HitOrStay"/>.
    /// Timeouts, cleanup e início de mão são decididos só pela mesa (regra de ouro 4) e são recusados aqui.
    /// <para>
    /// <see cref="Rebuy"/> (M4-T19) e <see cref="SitDown"/> (P-68) também são recusados: põem fichas na mesa e só podem entrar
    /// depois do débito na carteira, pelo <see cref="RebuyAsync"/> e pelo <see cref="SitAsync"/> que o Matchmaker chama (regras
    /// de ouro 5 e 6, INV-02). Por aqui criariam fichas sem lançamento no ledger.
    /// </para>
    /// </summary>
    /// <param name="command">O comando.</param>
    /// <param name="claim">Permite a quem envia desistir enquanto a mesa não pegou o comando (<see cref="TableClaim"/>).</param>
    /// <exception cref="ArgumentException">Comando agendado pela mesa, <see cref="SitDown"/> ou <see cref="Rebuy"/>.</exception>
    public Task<TableResult> SubmitAsync(TableCommand command, TableClaim? claim = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case SitDown { IsBot: true }:
                throw new ArgumentException("Bot senta por SeatBotAsync (a mesa precisa do perfil).", nameof(command));
            case Rebuy:
                throw new ArgumentException(RebuyOnlyAfterDebit, nameof(command));
            case SitDown:
                throw new ArgumentException(SitOnlyAfterDebit, nameof(command));
            case LeaveTable:
            case PlayHand { Command: ChooseReveal or PlaceBet or HitOrStay }:
                return Enqueue(command, null, claim);
            default:
                throw new ArgumentException(
                    $"{Describe(command)} é agendado pela própria mesa e não pode vir de fora (regra de ouro 4).",
                    nameof(command));
        }
    }

    /// <summary>Senta um bot com o perfil sorteado pelo matchmaker (01 §9.1).</summary>
    public Task<TableResult> SeatBotAsync(int seat, string playerId, long buyIn, BotProfile profile, TableClaim? claim = null) =>
        Enqueue(new SitDown(seat, playerId, buyIn, IsBot: true), profile, claim);

    /// <summary>
    /// Quanto tempo, no máximo, a mesa segura o início da próxima mão depois de tirar um bot para um humano
    /// da fila entrar (03 §4 passo 5). Se o Matchmaker não chamar <see cref="ResumeStart"/> antes, a mesa segue.
    /// </summary>
    public const long BotSwapHoldMs = 3_000;

    /// <summary>
    /// Troca bot → humano (03 §2.2 <c>HandCleanup</c>, §4 passo 5). No próximo <c>HandCleanup</c> (ou já, se a
    /// mesa está em <c>WaitingForPlayers</c>) o bot do assento sai (<see cref="LeaveTable"/>: cash-out para a
    /// <c>house</c> pelos eventos) e o início automático da próxima mão fica segurado até
    /// <see cref="ResumeStart"/> ou <see cref="BotSwapHoldMs"/>, para o humano sentar antes das cartas.
    /// Devolve <c>true</c> se o bot saiu (assento livre, início segurado) e <c>false</c> se não havia bot ali.
    /// </summary>
    public Task<bool> ReleaseBotAtCleanupAsync(int seat)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seat);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(seat, HandRules.SeatCount);
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _inbox.Writer.TryWrite(new BotSwapMessage(seat, reply)) ? reply.Task : Task.FromException<bool>(Closed());
    }

    /// <summary>Libera o início automático segurado por <see cref="ReleaseBotAtCleanupAsync"/> (idempotente).</summary>
    public void ResumeStart() => Post(new ResumeStartMessage(0));

    /// <summary>
    /// Solta a trava inicial própria da mesa privada (03 §3.12.2 passo 7.2, SEC-S1-179): não tem timer de 3 s e só
    /// libera aqui, depois de o Matchmaker sentar todo o grupo e os bots iniciais. Idempotente.
    /// </summary>
    internal void ReleaseInitialHold() => Post(new ReleaseInitialHoldMessage());

    /// <summary>
    /// Lê o estado na thread da mesa, depois de tudo o que já está na fila: o resultado é consistente com a
    /// sequência de <see cref="TableUpdate"/> publicada até ali (base do snapshot de reconexão).
    /// </summary>
    public Task<T> InvokeAsync<T>(Func<TableActorState, T> read) => InvokeAsync(read, null);

    private Task<T> InvokeAsync<T>(Func<TableActorState, T> read, TableClaim? claim)
    {
        ArgumentNullException.ThrowIfNull(read);
        var (message, reply) = Invocation(read);
        return _inbox.Writer.TryWrite(message with { Claim = claim }) ? reply : Task.FromException<T>(Closed());
    }

    private static (InvokeMessage Message, Task<T> Reply) Invocation<T>(Func<TableActorState, T> read)
    {
        var reply = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = new InvokeMessage(state =>
        {
            try { reply.TrySetResult(read(state)); }
            catch (Exception ex) { reply.TrySetException(ex); }
        });
        return (message, reply.Task);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _inbox.Writer.TryComplete();
        await _loop.ConfigureAwait(false);

        // A fila acabou: nenhum leitor concorrente, os timers podem ser cancelados daqui.
        _turns.Dispose();
        CancelBotTimers();
        foreach (var seat in _rebuyTimers.Keys.ToList()) CancelRebuy(seat);
        CancelCleanup();
        CancelHold();
        _serverRemovals.Clear();
        foreach (var swap in _pendingSwaps) swap.Reply.TrySetResult(false);
        _pendingSwaps.Clear();
    }

    /// <summary>Posta uma mensagem interna (callbacks de timer, testes). Ignorada se a mesa já fechou.</summary>
    internal void Post(TableMessage message) => _inbox.Writer.TryWrite(message);

    private Task<TableResult> Enqueue(TableCommand command, BotProfile? profile, TableClaim? claim)
    {
        var reply = new TaskCompletionSource<TableResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _inbox.Writer.TryWrite(new CommandMessage(command, profile, reply) { Claim = claim })
            ? reply.Task
            : Task.FromException<TableResult>(Closed());
    }

    private ObjectDisposedException Closed() => new(nameof(TableActor), $"A mesa {TableId} foi encerrada.");

    // ---------------------------------------------------------------- leitor único

    private async Task RunAsync()
    {
        await foreach (var message in _inbox.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (message.ClientKey is { } client) ReleaseClient(client);
            if (message.Claim is { } claim && !claim.TryTake()) continue; // quem enviou desistiu: nunca aplica (P-08)
            try
            {
                Handle(message);
            }
            catch (Exception ex)
            {
                // Bug (o engine é puro e não lança para comando inválido). O estado não foi trocado; a mesa segue.
                _services.Log.LogError(ex, "Mesa {TableId}: falha ao processar {Message}", TableId, message.GetType().Name);
                if (message is CommandMessage c) c.Reply.TrySetException(ex);
            }
        }
    }

    private void Handle(TableMessage message)
    {
        switch (message)
        {
            case CommandMessage c:
                c.Reply.TrySetResult(OnCommand(c));
                break;
            case TurnTimeoutDue t:
                OnTurnTimeout(t);
                break;
            case BotActDue b:
                OnBotAct(b);
                break;
            case HandCleanupDue h:
                OnCleanup(h);
                break;
            case RebuyTimeoutDue r:
                OnRebuyTimeout(r);
                break;
            case BotSwapMessage s:
                OnBotSwap(s);
                break;
            case ResumeStartMessage r:
                OnResumeStart(r);
                break;
            case ReleaseInitialHoldMessage:
                OnReleaseInitialHold();
                break;
            case InvokeMessage i:
                i.Action(_current);
                break;
            case DrainMessage d:
                OnDrain(d);
                break;
        }
    }

    private TableResult OnCommand(CommandMessage c)
    {
        if (c.Command is Rebuy)
        {
            // Defesa em profundidade (M4-T19): SubmitAsync já recusa, mas um CommandMessage montado à mão e postado
            // (Post é internal) não pode aplicar recompra sem débito. A recompra só entra por RebuyAsync.
            _services.Log.LogCritical("Mesa {TableId}: Rebuy fora do RebuyAsync recusado (sem débito na carteira)", TableId);
            return new TableResult(_current.State, [], TableError.WrongPhase);
        }
        if (c.Command is SitDown { IsBot: false })
        {
            // Mesma defesa (P-68): o humano só senta por SitAsync, depois do débito do buy-in.
            _services.Log.LogCritical("Mesa {TableId}: SitDown de humano fora do SitAsync recusado (sem débito na carteira)", TableId);
            return new TableResult(_current.State, [], TableError.WrongPhase);
        }
        if (c.Command is not SitDown sit)
            return Apply(c.Command, _services.Clock.NowMs);

        // O perfil precisa existir antes do Apply: sentar o 4º pode iniciar a mão e agendar o bot na hora.
        var added = _botProfiles.TryAdd(sit.PlayerId, c.Profile!.Value);
        var result = Apply(sit, _services.Clock.NowMs);
        if (!result.Ok && added) _botProfiles.Remove(sit.PlayerId);
        return result;
    }

    /// <summary>
    /// Prazo do turno venceu. Só vale se ainda é o turno agendado e o turno atual da mão; senão é um
    /// <c>TurnTimeout</c> antigo (o jogador agiu, a mão acabou) e é ignorado sem tocar no estado (AFK-05).
    /// </summary>
    private void OnTurnTimeout(TurnTimeoutDue due)
    {
        var state = _current.State;
        if (!_turns.IsPending(due.TurnId) || state.Phase != TablePhase.InHand || state.Hand!.TurnId != due.TurnId)
        {
            _services.Log.LogDebug("Mesa {TableId}: TurnTimeout obsoleto do turno {TurnId} ignorado", TableId, due.TurnId);
            return;
        }

        _turns.Complete(due.TurnId);
        var result = Apply(new PlayHand(new TurnTimeout(due.TurnId)), At(due.DueAtMs));
        if (!result.Ok)
            _services.Log.LogError("Mesa {TableId}: TurnTimeout {TurnId} recusado ({Code})", TableId, due.TurnId, result.Code);
    }

    /// <summary>
    /// Hora de o bot agir. Recebe a mesma projeção filtrada que um humano no assento (BOT-04) e manda a
    /// intenção pela mesma validação (regra de ouro 8). Turno que já mudou é ignorado.
    /// </summary>
    private void OnBotAct(BotActDue due)
    {
        if (_botTimers.TryGetValue(due.Seat, out var timer) && timer.TurnId == due.TurnId)
        {
            timer.Timer.Dispose();
            _botTimers.Remove(due.Seat);
        }

        var state = _current.State;
        if (state.Phase != TablePhase.InHand || state.Hand is not { } hand || hand.TurnId != due.TurnId)
            return;
        if (state.Seats[due.Seat] is not { IsBot: true, Status: not SeatStatus.Leaving } seat
            || !_botProfiles.TryGetValue(seat.PlayerId, out var profile))
            return;

        var context = new BotContext(
            SeatViewProjector.Project(hand, due.Seat),
            BettingRules.Legal(hand, due.Seat),
            profile,
            new BotRandomSource(BotSeed.Compute(hand.HandId, due.Seat, hand.TurnId, _services.BotSecret)));
        var decision = _services.BotPolicy.Decide(context);
        if (decision is null)
            return; // nada a decidir (já escolheu a carta, não é a vez)
        if (decision.IsFallback)
            LogBotFallback(_services.Log, TableId, due.Seat, decision);

        var result = Apply(new PlayHand(decision.Command), At(due.DueAtMs));
        if (!result.Ok)
            _services.Log.LogError("Mesa {TableId}: comando do bot no assento {Seat} recusado ({Code})", TableId, due.Seat, result.Code);
    }

    /// <summary>Warning só com o código; a intenção do bot fica em Debug (SEC-P09-03).</summary>
    internal static void LogBotFallback(ILogger log, string tableId, int seat, BotDecision decision)
    {
        log.LogWarning("Mesa {TableId}: BOT_FALLBACK no assento {Seat} ({Code})", tableId, seat, decision.FallbackCode);
        log.LogDebug("Mesa {TableId}: BOT_FALLBACK no assento {Seat}, detalhe: {Reason}", tableId, seat, decision.FallbackReason);
    }

    private void OnCleanup(HandCleanupDue due)
    {
        if (_cleanupTimer is { } t && t.HandNumber == due.HandNumber)
            CancelCleanup();

        var state = _current.State;
        if (state.Phase != TablePhase.HandComplete || state.HandNumber != due.HandNumber)
            return;
        LeaveMarked(At(due.DueAtMs)); // D-305: antes da limpeza, em todos os caminhos (drain e troca de bot também)
        if (_draining)
        {
            Apply(new HandCleanup(), At(due.DueAtMs));
            LeaveAll(At(due.DueAtMs));
            return;
        }
        if (_pendingSwaps.Count == 0)
        {
            Apply(new HandCleanup(), At(due.DueAtMs));
            return;
        }

        // Troca bot → humano: segura o início antes do cleanup, senão a próxima mão começaria nele mesmo.
        var now = At(due.DueAtMs);
        Hold(now);
        Apply(new HandCleanup(), now);
        var swaps = _pendingSwaps.ToList();
        _pendingSwaps.Clear();
        RunSwaps(swaps, now);
    }

    private void OnBotSwap(BotSwapMessage swap)
    {
        if (_current.State.Phase != TablePhase.WaitingForPlayers)
        {
            _pendingSwaps.Add(swap); // espera o próximo HandCleanup
            return;
        }
        var now = _services.Clock.NowMs;
        Hold(now);
        RunSwaps([swap], now);
    }

    private void RunSwaps(List<BotSwapMessage> swaps, long nowMs)
    {
        var any = false;
        foreach (var swap in swaps)
        {
            var removed = _current.State.Seats[swap.Seat] is { IsBot: true, Status: not SeatStatus.Leaving }
                && Apply(new LeaveTable(swap.Seat), nowMs).Ok;
            any |= removed;
            swap.Reply.TrySetResult(removed);
        }
        if (!any)
            OnResumeStart(new ResumeStartMessage(0));
    }

    private void Hold(long nowMs)
    {
        CancelHold();
        var id = ++_holdSequence;
        _startHold = (id, _services.Clock.Schedule(nowMs + BotSwapHoldMs, () => Post(new ResumeStartMessage(id))));
    }

    private void CancelHold()
    {
        _startHold?.Timer.Dispose();
        _startHold = null;
    }

    private void OnResumeStart(ResumeStartMessage resume)
    {
        if (_startHold is not { } hold || (resume.HoldId != 0 && resume.HoldId != hold.HoldId))
            return;
        CancelHold();
        if (!_initialHold && !_draining && _current.State.CanStartHand)
            Apply(new StartHand(_services.NewHandId()), _services.Clock.NowMs);
    }

    private void OnReleaseInitialHold()
    {
        if (!_initialHold)
            return;
        _initialHold = false;
        if (_startHold is null && !_draining && _current.State.CanStartHand)
            Apply(new StartHand(_services.NewHandId()), _services.Clock.NowMs);
    }

    private void OnRebuyTimeout(RebuyTimeoutDue due)
    {
        if (_rebuyTimers.TryGetValue(due.Seat, out var t) && t.DeadlineMs == due.DueAtMs)
            CancelRebuy(due.Seat);
        // Recomprou, saiu ou a janela foi reaberta: o engine devolve STALE_TURN e nada muda.
        Apply(new RebuyTimeout(due.Seat), At(due.DueAtMs));
    }

    // ---------------------------------------------------------------- aplicar + reagir

    /// <summary>
    /// Disparo de timer: o tempo da mesa é o do relógio, nunca antes do prazo agendado (um timer real pode
    /// acordar no mesmo milissegundo do prazo, e o engine confere <c>NowMs ≥ prazo</c>).
    /// </summary>
    private long At(long dueAtMs) => Math.Max(_services.Clock.NowMs, dueAtMs);

    private TableResult Apply(TableCommand command, long nowMs)
    {
        var result = TableEngine.Apply(_current.State, command, EngineContext.Create(_services.GameRng, nowMs));
        if (!result.Ok)
            return result;
        result = result with { State = DropDeadMarks(result.State) };

        var firstVersion = _current.StateVersion + 1;
        Volatile.Write(ref _current, _current with
        {
            State = result.State,
            StateVersion = _current.StateVersion + result.Events.Length,
        });
        Account(result.State, result.Events, firstVersion); // INV-02 da mesa (TableActor.Cash.cs)
        if (!result.Events.IsEmpty)
            Publish(new TableUpdate(TableId, firstVersion, nowMs, result.State, result.Events));

        React(result.State, result.Events, nowMs);
        if (!_initialHold && _startHold is null && !_draining && _current.State.CanStartHand)
            Apply(new StartHand(_services.NewHandId()), nowMs); // 03 §2.2: ≥ 4 prontos → Dealing
        return result;
    }

    private void Publish(TableUpdate update)
    {
        try
        {
            _services.Sink.Publish(update);
        }
        catch (Exception ex)
        {
            _services.Log.LogError(ex, "Mesa {TableId}: o sink de eventos lançou na versão {Version}", TableId, update.FirstVersion);
        }
    }

    /// <summary>Agenda e cancela timers a partir dos eventos, na ordem em que aconteceram.</summary>
    private void React(TableState state, ImmutableArray<DomainEvent> events, long nowMs)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case RevealPhaseStarted r:
                    _turns.Schedule(r.TurnId, r.DeadlineMs);
                    CancelBotTimers();
                    foreach (var seat in state.Hand!.ActionOrder)
                        if (IsBot(state, seat)) ScheduleBot(seat, r.TurnId, nowMs);
                    break;
                case TurnStarted t:
                    _turns.Schedule(t.TurnId, t.DeadlineMs);
                    CancelBotTimers();
                    if (IsBot(state, t.Seat)) ScheduleBot(t.Seat, t.TurnId, nowMs);
                    break;
                case HandEnded h:
                    _turns.Cancel();
                    CancelBotTimers();
                    ScheduleCleanup(state.HandNumber, h.NextHandAtMs);
                    break;
                case RebuyOffered o:
                    ScheduleRebuy(o.Seat, o.DeadlineMs);
                    break;
                case PlayerRebought p:
                    CancelRebuy(p.Seat);
                    break;
                case PlayerRemoved p:
                    CancelRebuy(p.Seat);
                    CancelBotTimer(p.Seat);
                    _botProfiles.Remove(p.PlayerId);
                    _serverRemovals.Remove(p.PlayerId);
                    break;
            }
        }
    }

    private static bool IsBot(TableState state, int seat) => state.Seats[seat] is { IsBot: true };

    private void ScheduleBot(int seat, long turnId, long nowMs)
    {
        CancelBotTimer(seat);
        var spread = (int)(TableActorServices.BotMaxDelayMs - TableActorServices.BotMinDelayMs);
        var due = nowMs + TableActorServices.BotMinDelayMs + _services.BotDelayRng.NextInt(spread + 1);
        var timer = _services.Clock.Schedule(due, () => Post(new BotActDue(seat, turnId, due)));
        _botTimers[seat] = (turnId, timer);
    }

    private void CancelBotTimer(int seat)
    {
        if (_botTimers.Remove(seat, out var t)) t.Timer.Dispose();
    }

    private void CancelBotTimers()
    {
        foreach (var (_, t) in _botTimers) t.Timer.Dispose();
        _botTimers.Clear();
    }

    private void ScheduleCleanup(long handNumber, long dueAtMs)
    {
        CancelCleanup();
        _cleanupTimer = (handNumber, _services.Clock.Schedule(dueAtMs, () => Post(new HandCleanupDue(handNumber, dueAtMs))));
    }

    private void CancelCleanup()
    {
        _cleanupTimer?.Timer.Dispose();
        _cleanupTimer = null;
    }

    private void ScheduleRebuy(int seat, long deadlineMs)
    {
        CancelRebuy(seat);
        _rebuyTimers[seat] = (deadlineMs, _services.Clock.Schedule(deadlineMs, () => Post(new RebuyTimeoutDue(seat, deadlineMs))));
    }

    private void CancelRebuy(int seat)
    {
        if (_rebuyTimers.Remove(seat, out var t)) t.Timer.Dispose();
    }

    private static string Describe(TableCommand command) =>
        command is PlayHand p ? p.Command.GetType().Name : command.GetType().Name;
}
