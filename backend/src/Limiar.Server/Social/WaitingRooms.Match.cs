using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Social;

/// <summary>Opções da sala para a partida privada (<c>Social:PrivateTables:*</c>, 03 §3.12.10).</summary>
internal sealed record PrivateRoomOptions(bool Enabled, int ConfirmSeconds = 45, int CheckSeconds = 30, long DailyLossLimit = 1200)
{
    public static PrivateRoomOptions Disabled { get; } = new(false);
}

internal sealed partial class WaitingRooms
{
    private const int MaxLeftForTableEntries = 10_000;
    private static readonly TimeSpan LeftForTableTtl = TimeSpan.FromMinutes(10);

    // P-967 / SEC-S1-184 / SEC-S1-202: aviso único de saída para mesa pública, em memória com TTL de 10 min e teto de 10.000 entradas.
    private readonly Dictionary<Guid, LinkedListNode<(Guid User, DateTimeOffset At)>> _leftForTable = [];
    private readonly LinkedList<(Guid User, DateTimeOffset At)> _leftForTableOrder = [];

    // ------------------------------------------------------------------ começar, confirmar e cancelar (03 §3.12.2)

    /// <summary>Anfitrião abre a rodada de confirmação (e já confirma).</summary>
    public Task<(RoomStartFailure? Error, RoomView? Room)> StartMatchAsync(RoomCaller caller, int version, CancellationToken ct) =>
        WithMineAsync<(RoomStartFailure?, RoomView?)>(caller, async (room, people) =>
        {
            if (Refusal(caller, people) is { } refused) return (new(refused), null);
            if (room == null) return (new(RoomStatus.NotFound), null);
            if (!privateOptions.Enabled) return (new(RoomStatus.NotAvailable), null);
            if (room.Host != caller.User) return (new(RoomStatus.NotHost), null);
            if (room.Phase == RoomPhase.Confirming)
                return (null, await ViewAsync(room, caller.User, people, ct));
            if (room.Phase is RoomPhase.Starting or RoomPhase.Playing) return (new(RoomStatus.MatchInProgress), null);

            var status = privateTables.Status;
            if (!status.Enabled || status.Stopped || status.Draining) return (new(RoomStatus.NotAvailable), null);
            if (status.Full) return (new(RoomStatus.NoRoomLeft), null);
            if (room.Version != version) return (new(RoomStatus.RoomChanged), null);
            if (room.Members.Count < (room.FillWithBots ? 2 : 4)) return (new(RoomStatus.NotEnoughPeople), null);

            // Passo 3: releitura no banco com as contas travadas em ordem crescente de id.
            var (fresh, anyBlock) = await store.ReadForStartAsync(caller.User, room.Members.Select(m => m.User), ct);
            if (Refusal(caller, fresh) is { } freshRefused) return (new(freshRefused), null);

            var gone = Invalid(room, fresh, requireEntryProfile: true);
            foreach (var seated in room.Members.Where(m => IsSeatedPublic(room, m.User)))
                if (!gone.Contains(seated))
                {
                    RecordLeftForTable(seated.User);
                    gone.Add(seated);
                }
            if (gone.Count > 0)
            {
                foreach (var m in gone) await RemoveAsync(room, m, ct);
                return (new(RoomStatus.RoomChanged), null);
            }
            if (anyBlock) return (new(RoomStatus.StartFailed), null);
            if (IsBusyOrSeated(caller.User)) return (new(RoomStatus.Seated), null);
            if (await PreviewFailureAsync(caller.User, ct) is { } entryFail) return (entryFail, null);

            lock (_sync)
            {
                room.Phase = RoomPhase.Confirming;
                room.StartId = Guid.NewGuid();
                room.StartBaseVersion = room.Version;
                room.StartDeadline = Now.AddSeconds(privateOptions.ConfirmSeconds);
                room.Confirmed.Clear();
                room.Confirmed.Add(caller.User);
                room.Notices.Clear();
                room.Version++;
            }
            return (null, View(room, caller.User, fresh, yourEntry: null));
        }, ct);

    /// <summary>Cada pessoa confirma sua entrada de 200 fichas. A última transição vai a <c>starting</c> uma vez só.</summary>
    public async Task<(RoomStartFailure? Error, RoomView? Room)> ConfirmStartAsync(RoomCaller caller, Guid startId, CancellationToken ct)
    {
        Room? startingRoom = null;
        PrivateStart? pendingStart = null;

        var early = await WithMineAsync<(RoomStartFailure? Error, RoomView? Room)?>(caller, async (room, people) =>
        {
            if (Refusal(caller, people) is { } refused) return (new(refused), null);
            if (room == null) return (new(RoomStatus.NotFound), null);
            if (!privateOptions.Enabled) return (new(RoomStatus.NotAvailable), null);

            if (room.Phase is RoomPhase.Starting or RoomPhase.Playing)
            {
                if (room.StartId == startId) return (null, await ViewAsync(room, caller.User, people, ct));
                return (new(RoomStatus.StartOver), null);
            }
            if (room.Phase != RoomPhase.Confirming || room.StartId != startId) return (new(RoomStatus.StartOver), null);
            if (room.Confirmed.Contains(caller.User)) return (null, await ViewAsync(room, caller.User, people, ct));
            if (IsBusyOrSeated(caller.User)) return (new(RoomStatus.Seated), null);
            if (await PreviewFailureAsync(caller.User, ct) is { } entryFail) return (entryFail, null);

            var ready = false;
            lock (_sync)
            {
                room.Confirmed.Add(caller.User);
                room.Version++;
                if (room.Members.All(m => room.Confirmed.Contains(m.User)))
                {
                    var tableId = PrivateStart.NewTableId();
                    var players = room.Members.Select(m => new PrivatePlayer(
                        m.User,
                        people.TryGetValue(m.User, out var p) && p.Nickname is not null ? p.Nickname : "",
                        m.Via,
                        [.. DevicesOf(m, people)],
                        m.Network)).ToArray();
                    pendingStart = new PrivateStart(startId, tableId, room.Host, room.FillWithBots, players);
                    tableDevices?.Set(tableId, players.ToDictionary(p => p.Account, p => p.Devices.ToArray()));
                    room.Phase = RoomPhase.Starting;
                    room.MatchTableId = tableId;
                    room.EarlyEnd = null;
                    room.Evicted.Clear();
                    _byTable[tableId] = room;
                    startingRoom = room;
                    ready = true;
                }
            }
            if (!ready) return (null, await ViewAsync(room, caller.User, people, ct));
            return null; // solta room.Gate antes de chamar privateTables.StartAsync (§3.12.2 passo 8)
        }, ct);

        if (early is { } done) return done;

        // Fora da trava da sala: leituras continuam respondendo e mutações recebem ROOM_BUSY.
        // SEC-S1-200: qualquer exceção inesperada devolve a sala para waiting com START_FAILED, nunca deixando presa em starting.
        PrivateStartResult result;
        try
        {
            result = await privateTables.StartAsync(pendingStart!);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Falha inesperada ao iniciar partida privada da sala {RoomId}; devolvendo para waiting", startingRoom!.Id);
            result = PrivateStartResult.Failed;
        }
        return await FinishStartAsync(startingRoom!, pendingStart!, result, caller.User, ct);
    }

    /// <summary>Anula imediatamente rodadas em <c>confirming</c> ao parar partidas privadas ou iniciar drain (03 §3.12.7 / PRV-20).</summary>
    public async Task CancelConfirmingRoundsAsync()
    {
        Room[] confirming;
        lock (_sync) confirming = [.. _rooms.Values.Where(r => r.Phase == RoomPhase.Confirming)];
        foreach (var room in confirming)
        {
            await room.Gate.WaitAsync(CancellationToken.None);
            try
            {
                lock (_sync)
                    if (room.Phase == RoomPhase.Confirming)
                        CancelRoundLocked(room, "START_FAILED");
            }
            finally
            {
                room.Gate.Release();
            }
        }
    }

    /// <summary>Cancela a rodada em <c>confirming</c>. Em <c>starting</c>/<c>playing</c> ou rodada encerrada, sem efeito (204).</summary>
    public Task<RoomStatus> CancelStartAsync(RoomCaller caller, Guid startId, CancellationToken ct) =>
        WithMineAsync(caller, (room, people) =>
        {
            if (Refusal(caller, people) is { } refused) return Task.FromResult(refused);
            if (room == null) return Task.FromResult(RoomStatus.NotFound);
            lock (_sync)
                if (room.Phase == RoomPhase.Confirming && room.StartId == startId)
                    CancelRoundLocked(room, "START_DECLINED");
            return Task.FromResult(RoomStatus.Ok);
        }, ct);

    private async Task<(RoomStartFailure? Error, RoomView? Room)> FinishStartAsync(
        Room room, PrivateStart start, PrivateStartResult result, Guid reader, CancellationToken ct)
    {
        var cancelInvites = false;
        try
        {
            await room.Gate.WaitAsync(CancellationToken.None);
            try
            {
                lock (_sync)
                {
                    if (room.Phase == RoomPhase.Starting && room.MatchTableId == start.TableId)
                    {
                        if (result.Ok)
                        {
                            cancelInvites = true;
                            DropLink(room);
                            if (room.EarlyEnd is { } ended)
                            {
                                ApplyMatchEndedLocked(room, ended);
                            }
                            else
                            {
                                var now = Now;
                                foreach (var m in room.Members) m.Seen = now;
                                room.Phase = RoomPhase.Playing;
                                room.Notices.Clear();
                                room.Version++;
                            }
                        }
                        else
                        {
                            _byTable.Remove(start.TableId);
                            tableDevices?.Remove(start.TableId);
                            room.Phase = RoomPhase.Waiting;
                            room.MatchTableId = null;
                            room.StartId = null;
                            room.EarlyEnd = null;
                            room.Confirmed.Clear();
                            room.Version++;
                            SetStartRefusalNoticesLocked(room, result);
                        }
                    }
                }
                if (room.Members.Count == 0 || Find(room, reader) is null)
                    return (new(RoomStatus.NotFound), null);
                var people = await store.PeopleAsync(reader, room.Members.Select(m => m.User), ct);
                return (null, await ViewAsync(room, reader, people, ct));
            }
            finally
            {
                room.Gate.Release();
            }
        }
        finally
        {
            // SEC-S1-200: fora de room.Gate e depois da transição Starting → Playing; falha transitória no banco não trava a sala.
            if (cancelInvites)
            {
                try { await store.CancelRoomInvitesAsync(room.Id, CancellationToken.None); }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Falha ao cancelar convites em aberto da sala {RoomId} após início da partida privada", room.Id);
                }
            }
        }
    }

    // ------------------------------------------------------------------ fim da partida e conferência de 30 s (§3.12.5)

    private void OnMatchEnded(PrivateTableEnded ended)
    {
        Room? room;
        lock (_sync)
        {
            if (!_byTable.TryGetValue(ended.TableId, out room)) return;
            if (room.Phase == RoomPhase.Starting && room.MatchTableId == ended.TableId)
            {
                room.EarlyEnd = ended;
                return;
            }
        }
        // Não bloqueia o laço do Matchmaker (IPrivateTables.Ended).
        _ = Task.Run(() => ApplyMatchEndedAsync(room, ended));
    }

    private async Task ApplyMatchEndedAsync(Room room, PrivateTableEnded ended)
    {
        await room.Gate.WaitAsync();
        try
        {
            lock (_sync)
            {
                if (room.Phase != RoomPhase.Playing || room.MatchTableId != ended.TableId) return;
                ApplyMatchEndedLocked(room, ended);
            }
        }
        finally
        {
            room.Gate.Release();
        }
    }

    private void ApplyMatchEndedLocked(Room room, PrivateTableEnded ended)
    {
        _byTable.Remove(ended.TableId);
        tableDevices?.Remove(ended.TableId);
        DropLink(room);
        room.Phase = RoomPhase.Waiting;
        room.MatchTableId = null;
        room.StartId = null;
        room.EarlyEnd = null;
        room.Confirmed.Clear();

        // Quem foi expulso pela conferência de 30 s não volta à sala.
        if (room.Evicted.Count > 0)
        {
            foreach (var m in room.Members.Where(m => room.Evicted.Contains(m.User)).ToArray())
            {
                room.Members.Remove(m);
                _byUser.Remove(m.User);
                room.Notices.Remove(m.User);
            }
            room.Evicted.Clear();
        }

        if (room.Members.Count == 0)
        {
            End(room);
            return;
        }

        var now = Now;
        foreach (var m in room.Members) m.Seen = now;
        room.Version++;
        var code = ended.Reason == PrivateEndReason.Stopped ? "MATCH_STOPPED" : "MATCH_FEW_PEOPLE";
        room.Notices.Clear();
        foreach (var m in room.Members)
        {
            long? returned = ended.Returned.TryGetValue(m.User, out var r) ? r : null;
            room.Notices[m.User] = new RoomNoticeView(code, room.Version, Returned: returned);
        }
    }

    /// <summary>
    /// Conferência de 30 s durante partidas privadas (03 §3.12.5, PRV-17): suspensão social, conta banida, nick apagado e mesmo
    /// aparelho descoberto no meio (sai a conta que chegou depois na sala).
    /// </summary>
    public async Task CheckPlayingRoomsAsync(CancellationToken ct)
    {
        Room[] active;
        lock (_sync) active = [.. _byTable.Values.Where(r => r.Phase == RoomPhase.Playing)];

        foreach (var room in active)
        {
            await room.Gate.WaitAsync(ct);
            try
            {
                if (room.Phase != RoomPhase.Playing || room.MatchTableId is not { } tableId || room.Members.Count == 0) continue;

                // Estar sentado conta como atividade; não sentados seguem inatividade e P-967 (03 §3.12.4/§3.12.5, SEC-S1-201).
                var now = Now;
                var seatedNow = room.Members.Where(m => IsSeatedIn(room, m.User)).ToArray();
                lock (_sync)
                    foreach (var m in seatedNow) m.Seen = now;

                foreach (var idle in room.Members.Where(m => !IsSeatedIn(room, m.User) && m.Seen + Idle <= now).ToArray())
                    await RemoveAsync(room, idle, ct);
                foreach (var leftForTable in room.Members.Where(m => !IsSeatedIn(room, m.User) && IsSeatedPublic(room, m.User)).ToArray())
                {
                    RecordLeftForTable(leftForTable.User);
                    await RemoveAsync(room, leftForTable, ct);
                }
                if (room.Members.Count == 0) continue;

                var people = await store.PeopleAsync(room.Host, room.Members.Select(m => m.User), ct);

                var seenDevices = new HashSet<string>(StringComparer.Ordinal);
                var seatedToEvict = new List<Member>();
                var unseatedToRemove = new List<Member>();

                foreach (var m in room.Members)
                {
                    var valid = people.TryGetValue(m.User, out var p) && p.Ok && p.Nickname != null && p.RulesAccepted;
                    var devs = DevicesOf(m, people);
                    if (!valid || seenDevices.Overlaps(devs))
                    {
                        if (IsSeatedIn(room, m.User)) seatedToEvict.Add(m);
                        else unseatedToRemove.Add(m);
                    }
                    else
                    {
                        seenDevices.UnionWith(devs);
                    }
                }

                foreach (var m in unseatedToRemove)
                    await RemoveAsync(room, m, ct);

                foreach (var m in seatedToEvict)
                {
                    lock (_sync) room.Evicted.Add(m.User);
                    await privateTables.RemoveAfterHandAsync(tableId, m.User);
                    if (!IsSeatedIn(room, m.User)) await RemoveAsync(room, m, ct);
                }
            }
            finally
            {
                room.Gate.Release();
            }
        }
    }

    // ------------------------------------------------------------------ auxiliares

    private (bool CanStart, string? Reason) StartAvailability(Room room, int minHumans)
    {
        var st = privateTables.Status;
        if (!privateOptions.Enabled || !st.Enabled || st.Stopped || st.Draining) return (false, "NOT_AVAILABLE");
        if (room.Phase != RoomPhase.Waiting) return (false, "MATCH_IN_PROGRESS");
        if (room.Members.Count < minHumans) return (false, "NOT_ENOUGH_PEOPLE");
        return (true, null);
    }

    private void CancelRoundLocked(Room room, string noticeCode)
    {
        room.Phase = RoomPhase.Waiting;
        room.StartId = null;
        room.Confirmed.Clear();
        room.Version++;
        room.Notices.Clear();
        foreach (var m in room.Members) room.Notices[m.User] = new RoomNoticeView(noticeCode, room.Version);
    }

    private void SetStartRefusalNoticesLocked(Room room, PrivateStartResult result)
    {
        room.Notices.Clear();
        // SEC-S1-181: recusa do grupo (Account nulo ou START_FAILED) devolve START_FAILED igual para todos.
        if (result.Account is { } culprit && result.Code != PrivateEntryCodes.StartFailed)
        {
            foreach (var m in room.Members)
            {
                if (m.User == culprit)
                    room.Notices[m.User] = NoticeFor(result.Code!, room.Version, result.RetryAt);
                else
                    room.Notices[m.User] = new RoomNoticeView("START_FAILED", room.Version);
            }
            return;
        }
        foreach (var m in room.Members) room.Notices[m.User] = new RoomNoticeView("START_FAILED", room.Version);
    }

    private RoomNoticeView NoticeFor(string code, int version, DateTimeOffset? retryAt) => code switch
    {
        PrivateEntryCodes.InsufficientBalance => new("YOUR_BALANCE", version),
        PrivateEntryCodes.StoreAccountRequired => new("YOUR_ACCOUNT", version),
        PrivateEntryCodes.ChipDebt => new("YOUR_DEBT", version),
        PrivateEntryCodes.PrivateLossLimit => new("YOUR_LIMIT", version, Limit: privateOptions.DailyLossLimit,
            RetryAt: retryAt?.ToUnixTimeMilliseconds()),
        PrivateStartCodes.Seated => new("YOU_ARE_SEATED", version),
        _ => new("YOUR_ENTRY", version),
    };

    private async Task<RoomStartFailure?> PreviewFailureAsync(Guid user, CancellationToken ct)
    {
        if (entryGate is null || db is null) return new(RoomStatus.EntryNotAllowed);
        return await entryGate.PreviewAsync(db, user, ct) is { } refused ? ToFailure(refused) : null;
    }

    private RoomStartFailure ToFailure(PrivateEntryRefusal refused) => refused.Code switch
    {
        PrivateEntryCodes.InsufficientBalance => new(RoomStatus.InsufficientBalance),
        PrivateEntryCodes.StoreAccountRequired => new(RoomStatus.StoreAccountRequired),
        PrivateEntryCodes.ChipDebt => new(RoomStatus.ChipDebt),
        PrivateEntryCodes.PrivateLossLimit => new(RoomStatus.PrivateLossLimit, privateOptions.DailyLossLimit,
            refused.RetryAt?.ToUnixTimeMilliseconds()),
        _ => new(RoomStatus.EntryNotAllowed),
    };

    private RoomEntryView? ToEntryView(PrivateEntryRefusal? refused) => refused is null ? null
        : refused.Code == PrivateEntryCodes.PrivateLossLimit
            ? new(refused.Code, privateOptions.DailyLossLimit, refused.RetryAt?.ToUnixTimeMilliseconds())
            : new(refused.Code);

    private bool IsSeatedIn(Room room, Guid user) =>
        room.MatchTableId is { } tid && tables.TryGetSeat(user.ToString("D"), out var seat) && seat.TableId == tid;

    private bool IsSeatedPublic(Room room, Guid user) =>
        tables.TryGetSeat(user.ToString("D"), out var seat) && seat.TableId != room.MatchTableId;

    private bool IsBusyOrSeated(Guid user) =>
        tables.TryGetSeat(user.ToString("D"), out _) || privateTables.IsBusy(user);

    internal int LeftForTableCount
    {
        get { lock (_sync) return _leftForTable.Count; }
    }

    internal void RecordLeftForTable(Guid user)
    {
        lock (_sync)
        {
            var now = Now;
            PruneLeftForTableLocked(now);
            if (_leftForTable.TryGetValue(user, out var existing))
            {
                _leftForTableOrder.Remove(existing);
                existing.Value = (user, now);
                _leftForTableOrder.AddLast(existing);
                return;
            }
            while (_leftForTable.Count >= MaxLeftForTableEntries && _leftForTableOrder.First is { } oldest)
            {
                _leftForTableOrder.RemoveFirst();
                _leftForTable.Remove(oldest.Value.User);
            }
            _leftForTable[user] = _leftForTableOrder.AddLast((user, now));
        }
    }

    internal bool ConsumeLeftForTable(Guid user)
    {
        lock (_sync)
        {
            var now = Now;
            PruneLeftForTableLocked(now);
            if (!_leftForTable.Remove(user, out var node)) return false;
            _leftForTableOrder.Remove(node);
            return now - node.Value.At <= LeftForTableTtl;
        }
    }

    private void RemoveLeftForTableLocked(Guid user)
    {
        if (_leftForTable.Remove(user, out var node))
            _leftForTableOrder.Remove(node);
    }

    private void PruneLeftForTableLocked(DateTimeOffset now)
    {
        while (_leftForTableOrder.First is { } oldest && now - oldest.Value.At > LeftForTableTtl)
        {
            _leftForTableOrder.RemoveFirst();
            _leftForTable.Remove(oldest.Value.User);
        }
    }
}

/// <summary>Executa a conferência periódica de 30 s nas partidas privadas em curso (03 §3.12.5).</summary>
internal sealed class PrivateMatchMonitorService(
    WaitingRooms rooms,
    PrivateRoomOptions options,
    TimeProvider clock,
    ILogger<PrivateMatchMonitorService>? log = null) : BackgroundService
{
    private readonly ILogger _log = (ILogger?)log ?? NullLogger.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.CheckSeconds), clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await rooms.CheckPlayingRoomsAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception ex) { _log.LogWarning(ex, "Conferência periódica das partidas privadas falhou; tenta na próxima"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
