using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Microsoft.AspNetCore.SignalR.Client;

namespace Limiar.Server.Tests.Integration;

/// <summary>
/// Cliente de teste com a regra do app (03 §3.2): <c>v == last+1</c> aplica; <c>v ≤ last</c> ignora; <c>v &gt; last+1</c>
/// chama <c>Resync</c>. Enquanto o <c>Resync</c> não volta, guarda os eventos que chegam e, com o snapshot do ack
/// (versão V), aplica só os de versão &gt; V (o ack e os eventos seguintes andam por caminhos diferentes da conexão).
/// <para>
/// Joga sozinho quando <see cref="AutoPlay"/>: escolhe a carta 0, paga/passa (ou aposta o mínimo se
/// <see cref="BetWhenOpen"/>), compra 1 carta e para. Decide só pelo <c>legal</c> e pelo próprio estado (regra 1: o
/// cliente não calcula nada). Mantém um "resumo público" (stack por assento) só a partir do snapshot e dos eventos,
/// para comparar a convergência entre clientes (HUB-04).
/// </para>
/// </summary>
internal sealed class GameClient
{
    private readonly AppHost _host;
    private readonly Lock _gate = new();
    private readonly List<JsonElement> _received = [];
    private readonly List<JsonElement> _applied = [];
    private readonly List<JsonElement> _buffer = [];
    private readonly HashSet<long> _drop = [];
    private readonly HashSet<long> _actedTurns = [];
    private readonly HashSet<Guid> _chosenHands = [];
    private readonly HashSet<Guid> _hitHands = [];
    private readonly List<string> _errors = [];
    private readonly TaskCompletionSource<Exception?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private JsonElement? _lastSnapshot;
    private (Guid HandId, JsonElement Turn)? _held;
    private long _last = -1;

    public GameClient(AppHost host, string userId, HubConnection connection)
    {
        _host = host;
        UserId = userId;
        Connection = connection;
        connection.On<JsonElement>(Limiar.Server.Hubs.TableHub.ClientEventMethod, OnEvent);
        connection.Closed += ex =>
        {
            _closed.TrySetResult(ex);
            return Task.CompletedTask;
        };
    }

    public string UserId { get; }
    public HubConnection Connection { get; }
    public bool AutoPlay { get; set; }

    /// <summary>Segura os próprios turnos de aposta/compra (não age; a mesa fica esperando) até <see cref="StartPlaying"/>.</summary>
    public bool Hold { get; set; }

    /// <summary>Está devendo uma ação que vai tomar sozinho (o host espera em vez de deixar o prazo vencer).</summary>
    public bool WillAct => AutoPlay && !Hold && IsCurrent;
    public bool BetWhenOpen { get; set; }
    public Task<Exception?> Closed => _closed.Task;

    /// <summary>Ainda é a sessão ativa do usuário (não recebeu <c>SessionReplaced</c> nem caiu).</summary>
    public bool IsCurrent => !SessionReplaced && !_closed.Task.IsCompleted;

    public bool SessionReplaced { get; private set; }
    public int Resyncs { get; private set; }
    public bool Resyncing { get; private set; }
    public int? Seat { get; private set; }
    public string? TableId { get; private set; }

    public int ReceivedCount { get { lock (_gate) return _received.Count; } }
    public IReadOnlyList<JsonElement> Received { get { lock (_gate) return [.. _received]; } }
    public IReadOnlyList<JsonElement> Applied { get { lock (_gate) return [.. _applied]; } }
    public IReadOnlyList<string> Errors { get { lock (_gate) return [.. _errors]; } }
    public long LastVersion { get { lock (_gate) return _last; } }

    /// <summary>Stack por assento, só a partir do que chegou pelo fio.</summary>
    public SortedDictionary<int, long> Stacks { get; } = [];

    public IReadOnlyDictionary<int, long> StacksCopy { get { lock (_gate) return new SortedDictionary<int, long>(Stacks); } }

    /// <summary>Simula perda do frame com essa versão (o cliente nunca o vê).</summary>
    public void DropVersion(long version)
    {
        lock (_gate) _drop.Add(version);
    }

    public int CountApplied(string type) => Applied.Count(e => Type(e) == type);

    public Task<CommandAck> JoinAsync(string tier = "rookie", long buyIn = 600) =>
        Connection.InvokeAsync<CommandAck>("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), tier, buyIn));

    public Task<CommandAck> LeaveAsync() =>
        Connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), TableId!));

    public Task<CommandAck<JsonElement>> ResyncAsync() =>
        Connection.InvokeAsync<CommandAck<JsonElement>>("Resync", new ResyncCommand(TableId!));

    /// <summary>Esquece o turno segurado (o teste agiu por ele).</summary>
    public void DiscardHeldTurn()
    {
        lock (_gate) _held = null;
    }

    /// <summary>Liga o jogo automático e age no turno segurado ou a partir do último snapshot (se for a vez).</summary>
    public void StartPlaying()
    {
        lock (_gate)
        {
            AutoPlay = true;
            Hold = false;
            if (_held is { } held)
            {
                _held = null;
                ActOnTurn(held.HandId, held.Turn);
            }
            else if (_lastSnapshot is { } s)
            {
                ActOnSnapshot(s);
            }
        }
    }

    // ------------------------------------------------------------ recepção

    private void OnEvent(JsonElement raw)
    {
        var e = raw.Clone();
        lock (_gate)
        {
            _received.Add(e);
            var type = Type(e);
            if (type is EventTypes.SessionReplaced or EventTypes.ClientOutdated)
            {
                SessionReplaced |= type == EventTypes.SessionReplaced;
                return;
            }
            if (type == EventTypes.TableSnapshot)
            {
                ApplySnapshot(e);
                return;
            }

            var v = Version(e);
            if (_drop.Remove(v)) return; // "perdido" na rede
            if (Resyncing)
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
            Apply(e);
        }
    }

    private void StartResync()
    {
        Resyncing = true;
        Resyncs++;
        var tableId = TableId!;
        _host.BeginCommand();
        _ = Task.Run(async () =>
        {
            try
            {
                var ack = await Connection.InvokeAsync<CommandAck<JsonElement>>("Resync", new ResyncCommand(tableId));
                lock (_gate)
                {
                    Resyncing = false;
                    if (!ack.Ok)
                    {
                        _errors.Add($"Resync: {ack.Error?.Code}");
                        return;
                    }
                    ApplySnapshot(ack.Payload);
                    var pending = _buffer.OrderBy(Version).ToList();
                    _buffer.Clear();
                    foreach (var b in pending)
                    {
                        var v = Version(b);
                        if (v <= _last) continue;
                        if (v > _last + 1)
                        {
                            _buffer.AddRange(pending.Where(x => Version(x) >= v));
                            StartResync();
                            return;
                        }
                        Apply(b);
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    Resyncing = false;
                    _errors.Add($"Resync: {ex.GetType().Name}");
                }
            }
            finally
            {
                _host.EndCommand();
            }
        });
    }

    private void ApplySnapshot(JsonElement e)
    {
        var v = Version(e);
        if (v < _last) return; // snapshot mais velho que o que já temos
        _last = v;
        _applied.Add(e);
        _lastSnapshot = e;
        var payload = e.GetProperty("payload");
        TableId = e.GetProperty("tableId").GetString();
        Seat = payload.GetProperty("yourSeat").GetInt32();
        Stacks.Clear();
        foreach (var seat in payload.GetProperty("seats").EnumerateArray())
            if (seat.GetProperty("status").GetString() != "empty")
                Stacks[seat.GetProperty("seat").GetInt32()] = seat.GetProperty("stack").GetInt64();
        if (AutoPlay) ActOnSnapshot(e);
    }

    private void Apply(JsonElement e)
    {
        _last = Version(e);
        _applied.Add(e);
        var p = e.GetProperty("payload");
        switch (Type(e))
        {
            case EventTypes.SeatChanged:
                var s = p.GetProperty("seat");
                var n = s.GetProperty("seat").GetInt32();
                if (s.GetProperty("status").GetString() == "empty") Stacks.Remove(n);
                else Stacks[n] = s.GetProperty("stack").GetInt64();
                break;
            case EventTypes.AntesPosted:
                foreach (var a in p.GetProperty("posted").EnumerateArray())
                    Stacks[a.GetProperty("seat").GetInt32()] -= a.GetProperty("amount").GetInt64();
                break;
            case EventTypes.BetPlaced:
                Stacks[p.GetProperty("seat").GetInt32()] = p.GetProperty("stack").GetInt64();
                break;
            case EventTypes.BettingRoundEnded:
                foreach (var u in p.GetProperty("uncalledReturned").EnumerateArray())
                    Stacks[u.GetProperty("seat").GetInt32()] += u.GetProperty("amount").GetInt64();
                break;
            case EventTypes.PotsAwarded:
                foreach (var st in p.GetProperty("stacks").EnumerateArray())
                    Stacks[st.GetProperty("seat").GetInt32()] = st.GetProperty("stack").GetInt64();
                break;
            case EventTypes.CardsDealt when AutoPlay && p.GetProperty("yourCards").ValueKind == JsonValueKind.Array:
                Choose(HandId(e));
                break;
            case EventTypes.TurnStarted when AutoPlay:
                ActOnTurn(HandId(e), p);
                break;
        }
    }

    // ------------------------------------------------------------ decisões (só pelo legal)

    private void ActOnSnapshot(JsonElement e)
    {
        var p = e.GetProperty("payload");
        if (e.GetProperty("handId").ValueKind != JsonValueKind.String) return;
        var handId = HandId(e);
        if (p.GetProperty("turn") is { ValueKind: JsonValueKind.Object } turn)
        {
            ActOnTurn(handId, turn);
            return;
        }
        // ChoosingReveal: snapshot sem turn (D-024 pendente, M2-T14); escolhe se tem as 3 cartas fechadas.
        if (p.GetProperty("phase").GetString() == "Dealing" && Seat is { } me)
        {
            var mine = p.GetProperty("seats")[me].GetProperty("cards");
            if (mine.GetArrayLength() == 3 && mine.EnumerateArray().All(c => !c.GetProperty("faceUp").GetBoolean()))
                Choose(handId);
        }
    }

    private void Choose(Guid handId)
    {
        if (!_chosenHands.Add(handId)) return;
        Send("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), TableId!, handId, 0));
    }

    private void ActOnTurn(Guid handId, JsonElement turn)
    {
        if (turn.GetProperty("legal") is not { ValueKind: JsonValueKind.Object } legal) return;
        if (turn.GetProperty("seat").GetInt32() != Seat) return;
        if (Hold)
        {
            _held = (handId, turn.Clone());
            return;
        }
        var turnId = turn.GetProperty("turnId").GetInt32();
        if (!_actedTurns.Add(turnId)) return;

        if (legal.TryGetProperty("canHit", out var canHit))
        {
            var hit = canHit.GetBoolean() && _hitHands.Add(handId);
            Send("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), TableId!, handId, turnId, hit ? HitDecision.Hit : HitDecision.Stay));
            return;
        }

        BetAction action;
        long? amount = null;
        if (legal.GetProperty("canCheck").GetBoolean())
        {
            if (BetWhenOpen && legal.GetProperty("minBet") is { ValueKind: JsonValueKind.Number } minBet)
                (action, amount) = (BetAction.Bet, minBet.GetInt64());
            else
                action = BetAction.Check;
        }
        else
        {
            // allInAmount null = all-in fechado por BET-05 (03 §3.5): só call/fold.
            var call = legal.GetProperty("callAmount").GetInt64();
            var allIn = legal.GetProperty("allInAmount") is { ValueKind: JsonValueKind.Number } a ? a.GetInt64() : (long?)null;
            action = allIn is { } stack && call >= stack ? BetAction.AllIn : BetAction.Call;
        }
        Send("PlaceBet", new PlaceBetCommand(Guid.NewGuid(), TableId!, handId, turnId, action, amount));
    }

    private void Send<T>(string method, T command)
    {
        _host.BeginCommand();
        _ = Task.Run(async () =>
        {
            try
            {
                var ack = await Connection.InvokeAsync<CommandAck>(method, command);
                if (!ack.Ok)
                    lock (_gate) _errors.Add($"{method}: {ack.Error?.Code}");
            }
            catch (Exception ex)
            {
                lock (_gate) _errors.Add($"{method}: {ex.GetType().Name}");
            }
            finally
            {
                _host.EndCommand();
            }
        });
    }

    public static string Type(JsonElement e) => e.GetProperty("type").GetString()!;

    public static long Version(JsonElement e) => e.GetProperty("stateVersion").GetInt64();

    private static Guid HandId(JsonElement e) => e.GetProperty("handId").GetGuid();
}
