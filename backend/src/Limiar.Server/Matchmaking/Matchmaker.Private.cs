using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Social;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;

namespace Limiar.Server.Matchmaking;

/// <summary>
/// Partida privada no <see cref="Matchmaker"/> (03 §3.12, S1-T7a): entrada do grupo em transação única, trava inicial sem
/// timer de 3 s (SEC-S1-179), saída decidida pelo servidor (SEC-S1-180), bots sem recompra e com cota por partida, apelidos
/// próprios (C8), parada de emergência (C11) e fim automático.
/// </summary>
public sealed partial class Matchmaker
{
    /// <summary>Faixa fixa da partida privada (03 §3.12.10: Novato, ante 10, entrada e teto 200).</summary>
    private const string PrivateTier = "rookie";

    /// <summary>No máximo 2 bots sentados ao mesmo tempo na mesa privada (03 §3.12.6).</summary>
    private const int MaxSimultaneousPrivateBots = 2;

    // Leituras sem lock de qualquer thread (IPrivateTables.IsBusy / Status). Escritas só pelo laço (exceto Resume).
    private readonly ConcurrentDictionary<string, byte> _queuedUsers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _quarantinedUsers = new(StringComparer.Ordinal);
    private int _privateTablesCount;
    private bool _privateStoppedFlag;

    public event Action<PrivateTableEnded>? Ended;

    public PrivateTablesStatus Status
    {
        get
        {
            var enabled = _s.PrivateTables is not null;
            var stopped = Volatile.Read(ref _privateStoppedFlag);
            var draining = Volatile.Read(ref _drainingFlag);
            var tables = Volatile.Read(ref _privateTablesCount);
            var full = enabled && tables >= _s.PrivateTables!.MaxTables;
            return new PrivateTablesStatus(enabled, stopped, draining, full, tables);
        }
    }

    public bool IsBusy(Guid account)
    {
        var userId = account.ToString("D");
        return _s.Registry.TryGetSeat(userId, out _)
            || _queuedUsers.ContainsKey(userId)
            || _quarantinedUsers.ContainsKey(userId);
    }

    public Task<PrivateStartResult> StartAsync(PrivateStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        return Ask<PrivateStartResult>(reply => new StartPrivateMessage(start, reply));
    }

    public Task<bool> RemoveAfterHandAsync(string tableId, Guid userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        return Ask<bool>(reply => new RemoveAfterHandMessage(tableId, userId, reply));
    }

    public Task<int> StopAsync() => Ask<int>(reply => new StopPrivateMessage(reply));

    public void Resume() => Volatile.Write(ref _privateStoppedFlag, false);

    // ---------------------------------------------------------------- fila de quarentena / fila pública (rastreamento lock-free)

    private void TrackQuarantine(string? userId)
    {
        if (userId is not null)
            _quarantinedUsers.AddOrUpdate(userId, 1, static (_, c) => c + 1);
    }

    private void UntrackQuarantine(string? userId)
    {
        if (userId is null) return;
        if (_quarantinedUsers.TryGetValue(userId, out var c))
        {
            if (c <= 1) _quarantinedUsers.TryRemove(userId, out _);
            else _quarantinedUsers[userId] = c - 1;
        }
    }

    private void EnqueueUser(string userId, Queued queued)
    {
        _queue[userId] = queued;
        _queuedUsers[userId] = 0;
    }

    private bool DequeueUser(string userId, out Queued queued)
    {
        if (_queue.Remove(userId, out queued!))
        {
            _queuedUsers.TryRemove(userId, out _);
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- começo da partida privada (03 §3.12.2)

    private async Task<PrivateStartResult> StartPrivateCoreAsync(PrivateStart start)
    {
        if (_s.PrivateTables is not { } opts || Volatile.Read(ref _privateStoppedFlag) || _draining || LeaseLost)
            return new PrivateStartResult(PrivateStartCodes.NotAvailable);

        if (string.IsNullOrWhiteSpace(start.TableId)
            || start.TableId.Length > 16
            || start.Players is null
            || start.Players.Count < 2
            || start.Players.Count > HandRules.SeatCount
            || (!start.FillWithBots && start.Players.Count < HandRules.MinPlayers))
            return PrivateStartResult.Failed;

        if (start.Players.Select(p => p.Account).Distinct().Count() != start.Players.Count
            || start.Players.Any(p => string.IsNullOrWhiteSpace(p.Nickname)))
            return PrivateStartResult.Failed;

        if (!_rooms.TryGetValue(PrivateTier, out var room))
            return new PrivateStartResult(PrivateStartCodes.NotAvailable);

        var activePrivate = _tables.Values.Count(t => t.IsPrivate && t.Private!.Started);
        if (activePrivate >= opts.MaxTables)
            return new PrivateStartResult(PrivateStartCodes.RoomsFull);

        // Passo 7.1: conferências em memória sem debitar.
        foreach (var p in start.Players)
        {
            var userId = p.Account.ToString("D");
            if (IsQuarantined(userId))
                return PrivateStartResult.Failed; // 03 §3.12.2: conta em quarentena → START_FAILED para todos
            if (IsSeatedOrReserved(userId))
                return new PrivateStartResult(PrivateStartCodes.Seated, p.Account);
        }

        if (SharesAnyDevice(start.Players))
            return PrivateStartResult.Failed; // 03 §3.12.3: aparelho em comum → START_FAILED para todos (rede pode!)

        if (_tables.ContainsKey(start.TableId) || _ownTables.Contains(start.TableId))
            return PrivateStartResult.Failed;

        if (await ConfirmLeaseAsync().ConfigureAwait(false) is not { } lease)
            return new PrivateStartResult(PrivateStartCodes.NotAvailable);

        // Confere no banco que o id da mesa é novo (SEC-M4L-02).
        try
        {
            var used = await AttemptAsync("conferência do id de mesa privada", start.TableId,
                () => _s.Escrow.IsTableIdUsedAsync(start.TableId)).ConfigureAwait(false);
            if (used.Value)
                return PrivateStartResult.Failed;
        }
        catch (WalletUnavailableException)
        {
            return PrivateStartResult.Failed;
        }

        // Devolve escrow órfão de outro processo antes do débito coletivo (P-402, PRV-08).
        foreach (var p in start.Players)
            await RefundOrphanEscrowAsync(p.Account.ToString("D")).ConfigureAwait(false);

        // Passo 7.2: cria a mesa privada com TableConfig(10, 200, 200) e trava inicial sem timer (SEC-S1-179).
        var buyIn = room.MinBuyIn;
        var tableConfig = new TableConfig(room.Ante, buyIn, buyIn);
        var resolvedNames = SeatNames.ResolvePrivateHumanNames([.. start.Players.Select(p => p.Nickname)]);
        var botPool = start.FillWithBots ? BuildPrivateBotNamePool(resolvedNames) : new Queue<string>();
        var maxBots = start.FillWithBots ? MaxSimultaneousPrivateBots + opts.MaxBotReplacements : 0;

        var sink = new MatchmakerSink(this, _s.TableServices.Sink, _log);
        var actor = new TableActor(start.TableId, tableConfig, _s.TableServices with { Sink = sink }, privateTable: true, holdStart: true);
        var slot = new Slot(start.TableId, room, actor, ++_tableSequence)
        {
            Private = new PrivateState(start.FillWithBots, maxBots, opts.StallSeconds * 1_000L, botPool),
        };
        _tables.Add(start.TableId, slot);
        _ownTables.Add(start.TableId);
        _s.Registry.AddTable(start.TableId, room.Tier, actor, isPrivate: true);

        var players = new MatchmakingPlayer[start.Players.Count];
        var reverts = new CashOutRequest[start.Players.Count];
        for (var seat = 0; seat < start.Players.Count; seat++)
        {
            var p = start.Players[seat];
            var userId = p.Account.ToString("D");
            players[seat] = new MatchmakingPlayer(userId, resolvedNames[seat], null, p.Network);
            slot.Seats[seat] = new Reserved(players[seat], p.Network);
            var key = LedgerService.PrivateBuyInKey(start, seat);
            reverts[seat] = CashOutRequest.RevertOf(new BuyInRequest(start.TableId, seat, room.Tier, EscrowOwner.User(userId), buyIn, key));
        }

        // Passo 7.3: débito coletivo numa transação só (03 §3.12.3). NUNCA repetir em caso de exceção!
        PrivateEntryRefusal? refusal;
        try
        {
            refusal = await _s.Wallet.BuyInGroupAsync(start, room.Tier, buyIn).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            // Commit sem resposta (PRV-04): ninguém senta; cada assento vai para a quarentena com revert:{chave}.
            _log.LogCritical(ex,
                "Matchmaker: débito coletivo da mesa privada {TableId} ({StartId}) sem resposta; {Count} assento(s) em quarentena",
                start.TableId, start.StartId, start.Players.Count);
            slot.Closing = true;
            _s.Registry.RemoveTable(slot.Id);
            for (var seat = 0; seat < start.Players.Count; seat++)
                Quarantine(slot, seat, reverts[seat], "estorno do buy-in coletivo incerto", userId: players[seat].UserId);
            return PrivateStartResult.Failed;
        }

        if (refusal is not null)
        {
            for (var seat = 0; seat < start.Players.Count; seat++)
                slot.Seats[seat] = null;
            await DestroyAsync(slot).ConfigureAwait(false);
            return new PrivateStartResult(refusal.Code, refusal.Account, refusal.RetryAt);
        }

        // Confere a trava de instância depois do commit (SEC-M4L2-06).
        if (!await SameLeaseAsync(lease).ConfigureAwait(false))
        {
            slot.Closing = true;
            _s.Registry.RemoveTable(slot.Id);
            for (var seat = 0; seat < start.Players.Count; seat++)
                await RefundAsync(slot, seat, reverts[seat], "estorno do buy-in coletivo sem a trava de instância",
                    userId: players[seat].UserId).ConfigureAwait(false);
            if (slot.Seats.All(o => o is null))
                await DestroyAsync(slot).ConfigureAwait(false);
            return new PrivateStartResult(PrivateStartCodes.NotAvailable);
        }

        // Passo 7.4: senta todos pelo único chamador de SitAsync (P-68).
        var assignments = new List<SeatAssignment>(start.Players.Count);
        for (var seat = 0; seat < start.Players.Count; seat++)
        {
            var playerId = NewPlayerId(slot);
            var sit = await SeatHumanAsync(slot, seat, playerId, players[seat], buyIn, privateTable: true).ConfigureAwait(false);
            if (sit is not { Ok: true })
            {
                // Falha no meio depois do débito (03 §3.12.2, SEC-S1-188): nenhuma mão começou (holdStart ativo);
                // quem não sentou é estornado e quem já sentou sai com 200 pelo drain.
                slot.Closing = true;
                if (seat == 0)
                    _s.Registry.RemoveTable(slot.Id);
                for (var k = seat; k < start.Players.Count; k++)
                    await RefundAsync(slot, k, reverts[k], "estorno do buy-in coletivo",
                        userId: players[k].UserId).ConfigureAwait(false);
                if (seat > 0)
                    await PostToTableAsync(slot, "drain do começo privado abortado", slot.Actor.DrainAsync()).ConfigureAwait(false);
                if (slot.Seats.All(o => o is null))
                    await DestroyAsync(slot).ConfigureAwait(false);
                return PrivateStartResult.Failed;
            }

            slot.Seats[seat] = new Human(playerId, players[seat], start.Players[seat].Network, Left: false);
            slot.PendingBuyIns[seat] = buyIn;
            slot.Escrowed[seat] = [(0, buyIn)];
            _s.Registry.SetSeat(slot.Id, new RegisteredSeat(seat, playerId, IsBot: false, players[seat].UserId, players[seat].DisplayName));
            assignments.Add(new SeatAssignment(players[seat].UserId, players[seat].DisplayName, slot.Id, room.Tier, seat, playerId));
        }

        // Passo 7.5: bots iniciais até 4 lugares (falha de bot inicial não derruba o começo: vale a regra dos 15 s).
        var botFailed = false;
        if (start.FillWithBots)
        {
            var botsNeeded = Math.Max(0, HandRules.MinPlayers - start.Players.Count);
            for (var i = 0; i < botsNeeded; i++)
            {
                var freeSeat = slot.FirstFreeSeat;
                if (freeSeat < 0 || !await SeatBotAsync(slot, freeSeat).ConfigureAwait(false))
                {
                    botFailed = true;
                    break;
                }
            }
        }

        // Passo 7.6: marca iniciada, notifica conexões e solta a trava inicial.
        slot.Private.Started = true;
        Interlocked.Increment(ref _privateTablesCount);
        foreach (var assignment in assignments)
            _listener.OnSeated(assignment);
        slot.Actor.ReleaseInitialHold();

        if (botFailed || slot.Occupied < HandRules.MinPlayers)
        {
            EnsureStallTimer(slot);
            if (botFailed) RetryFill(slot);
        }

        _log.LogInformation("Matchmaker: partida privada {TableId} iniciada ({Humans} humanos, {Bots} bots)",
            slot.Id, start.Players.Count, slot.Private.BotsUsed);
        return PrivateStartResult.Started;
    }

    private static bool SharesAnyDevice(IReadOnlyList<PrivatePlayer> players)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in players)
        {
            if (p.Devices is null) continue;
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in p.Devices)
            {
                if (string.IsNullOrWhiteSpace(d)) continue;
                if (own.Add(d) && !seen.Add(d))
                    return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- ciclo de vida, bots, saída pelo servidor e parada

    private async Task ReviewPrivateAsync(Slot slot)
    {
        var priv = slot.Private!;
        if (slot.Closing)
        {
            if (slot.Seats.All(o => o is null))
                await DestroyAsync(slot).ConfigureAwait(false);
            return;
        }
        if (!priv.Started)
            return;
        if (slot.Actor.Current.State.Phase != TablePhase.WaitingForPlayers)
            return;

        // 1. Parada, drain ou mesa suspensa
        if (_draining || Volatile.Read(ref _privateStoppedFlag) || slot.SuspendedBy is not null)
        {
            await EndPrivateAsync(slot, PrivateEndReason.Stopped).ConfigureAwait(false);
            return;
        }

        // 2. Menos de 2 pessoas: nunca se joga só contra bots
        var humans = slot.Seats.Count(o => o is Human { Left: false });
        if (humans < 2)
        {
            await EndPrivateAsync(slot, PrivateEndReason.FewPeople).ConfigureAwait(false);
            return;
        }

        // 3. Lugares ocupados (pessoa na janela de 10 s da recompra conta; bot quebrado já saiu em LeaveMarked)
        var bots = slot.Seats.Count(o => o is Bot { Left: false });
        var occupied = humans + bots;
        if (occupied >= HandRules.MinPlayers)
        {
            EnsureStallTimer(slot);
            return;
        }

        // 4. Menos de 4: completa com bots se ligados e com cota suficiente; senão acaba.
        var needed = HandRules.MinPlayers - occupied;
        var remainingQuota = priv.MaxTotalBots - priv.BotsUsed;
        if (!priv.FillWithBots
            || bots + needed > MaxSimultaneousPrivateBots
            || needed > remainingQuota
            || priv.BotNames.Count < needed)
        {
            await EndPrivateAsync(slot, PrivateEndReason.FewPeople).ConfigureAwait(false);
            return;
        }

        var failed = false;
        while (slot.Seats.Count(o => o is Human { Left: false } or Bot { Left: false }) < HandRules.MinPlayers
               && slot.FirstFreeSeat >= 0
               && priv.BotsUsed < priv.MaxTotalBots
               && slot.Seats.Count(o => o is Bot { Left: false }) < MaxSimultaneousPrivateBots)
        {
            if (!await SeatBotAsync(slot, slot.FirstFreeSeat).ConfigureAwait(false))
            {
                failed = true;
                break;
            }
        }

        if (slot.Actor.Current.State.Phase == TablePhase.WaitingForPlayers && !slot.Closing)
        {
            EnsureStallTimer(slot);
            if (failed) RetryFill(slot);
        }
    }

    private async Task EndPrivateAsync(Slot slot, PrivateEndReason reason)
    {
        var priv = slot.Private!;
        priv.EndReason ??= reason;
        if (slot.Closing)
        {
            if (slot.Seats.All(o => o is null))
                await DestroyAsync(slot).ConfigureAwait(false);
            return;
        }
        slot.Closing = true;
        slot.FillTimer?.Dispose();
        slot.FillTimer = null;
        CancelStallTimer(slot);
        await PostToTableAsync(slot, "fim da partida privada", slot.Actor.DrainAsync()).ConfigureAwait(false);
        if (slot.Seats.All(o => o is null))
            await DestroyAsync(slot).ConfigureAwait(false);
    }

    private void EnsureStallTimer(Slot slot)
    {
        var priv = slot.Private;
        if (priv is null || slot.Closing || priv.StallTimer is not null)
            return;
        var id = slot.Id;
        var hand = slot.Actor.Current.State.HandNumber;
        var token = new object();
        priv.StallToken = token;
        priv.StallTimer = _s.TableServices.Clock.Schedule(
            _s.TableServices.Clock.NowMs + priv.StallMs,
            () => Post(new PrivateStallDueMessage(id, hand, token)));
    }

    private static void CancelStallTimer(Slot slot)
    {
        if (slot.Private is not { } priv) return;
        priv.StallTimer?.Dispose();
        priv.StallTimer = null;
        priv.StallToken = null;
    }

    private async Task OnPrivateStallDueAsync(PrivateStallDueMessage m)
    {
        if (!_tables.TryGetValue(m.TableId, out var slot)
            || slot.Private is not { } priv
            || !ReferenceEquals(priv.StallToken, m.Token)
            || slot.Closing)
            return;
        CancelStallTimer(slot);
        var state = slot.Actor.Current.State;
        if (state.Phase != TablePhase.WaitingForPlayers || state.HandNumber != m.HandNumber)
            return;
        _log.LogInformation("Matchmaker: partida privada {TableId} parada sem mão por {StallMs} ms; encerrando", slot.Id, priv.StallMs);
        await EndPrivateAsync(slot, PrivateEndReason.FewPeople).ConfigureAwait(false);
    }

    private async Task<bool> RemoveAfterHandCoreAsync(string tableId, Guid userId)
    {
        if (!_tables.TryGetValue(tableId, out var slot) || slot.Private is not { Started: true } priv)
            return false;
        var user = userId.ToString("D");
        if (!_s.Registry.TryGetSeat(user, out var a) || a.TableId != tableId)
            return false;

        priv.ServerRemovals.Add(a.PlayerId);
        var (reply, timedOut) = await AskTableAsync(slot, "saída decidida pelo servidor",
            async claim => new BoolReply(await slot.Actor.MarkServerRemovalAsync(a.Seat, a.PlayerId, claim).ConfigureAwait(false)))
            .ConfigureAwait(false);
        if (timedOut)
            return true; // mesa lenta: mantém bloqueio de recompra; nova checagem de 30 s repete
        if (reply is { Value: true })
            return true;
        priv.ServerRemovals.Remove(a.PlayerId);
        return false;
    }

    private async Task<int> StopPrivateCoreAsync()
    {
        Volatile.Write(ref _privateStoppedFlag, true);
        var active = _tables.Values.Where(t => t.IsPrivate && t.Private!.Started).ToList();
        var drains = new List<(Slot Slot, Task Drain)>(active.Count);
        foreach (var slot in active)
        {
            slot.Private!.EndReason ??= PrivateEndReason.Stopped;
            slot.FillTimer?.Dispose();
            slot.FillTimer = null;
            CancelStallTimer(slot);
            slot.Closing = true;
            drains.Add((slot, slot.Actor.DrainAsync()));
        }
        await CompletesInTimeAsync(Task.WhenAll(drains.Where(d => !d.Slot.Stalled).Select(d => d.Drain))).ConfigureAwait(false);
        foreach (var (slot, drain) in drains)
        {
            if (!drain.IsCompleted) MarkStalled(slot, "stop privado");
            _ = drain.Exception;
            if (slot.Seats.All(o => o is null)) await DestroyAsync(slot).ConfigureAwait(false);
        }
        _log.LogWarning("Matchmaker: partidas privadas paradas ({Tables} mesa(s))", active.Count);
        return active.Count;
    }

    private void NotifyPrivateEnded(Slot slot)
    {
        if (slot.Private is not { Started: true } priv)
            return;
        Interlocked.Decrement(ref _privateTablesCount);
        var evt = new PrivateTableEnded(
            slot.Id,
            priv.EndReason ?? PrivateEndReason.FewPeople,
            new Dictionary<Guid, long>(priv.Returned));
        if (Ended is not { } handlers)
            return;
        _ = Task.Run(() =>
        {
            try { handlers(evt); }
            catch (Exception ex) { _log.LogError(ex, "Matchmaker: ouvinte de fim da partida privada {TableId} lançou", evt.TableId); }
        });
    }

    // ---------------------------------------------------------------- nomes dos bots privados (03 §3.12.6, C8)

    private Queue<string> BuildPrivateBotNamePool(string[] resolvedHumanNames)
    {
        var blocked = resolvedHumanNames.Select(SimilarityKey).ToHashSet(StringComparer.Ordinal);
        var free = PrivateBotNames.Roster.Where(n => !blocked.Contains(SimilarityKey(n))).ToList();
        for (var i = free.Count - 1; i > 0; i--)
        {
            var j = _s.Rng.NextInt(i + 1);
            (free[i], free[j]) = (free[j], free[i]);
        }
        return new Queue<string>(free);
    }

    private string SimilarityKey(string value) =>
        _s.NicknamePolicy is { } policy ? policy.SimilarityKey(value) : FoldSimilarityKey(value);

    private static string FoldSimilarityKey(string value)
    {
        var clean = value.Replace("_", "");
        return string.Create(clean.Length, clean, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.ToLowerInvariant(source[i]) switch
                {
                    '0' => 'o', '1' or 'l' => 'i', '2' => 'z', '3' => 'e', '4' => 'a', '5' => 's',
                    '6' => 'g', '7' => 't', '8' => 'b', '9' => 'g', var c => c,
                };
        });
    }

    // ---------------------------------------------------------------- tipos internos da partida privada

    private sealed class PrivateState(bool fillWithBots, int maxTotalBots, long stallMs, Queue<string> botNames)
    {
        public bool FillWithBots { get; } = fillWithBots;
        public int MaxTotalBots { get; } = maxTotalBots;
        public long StallMs { get; } = stallMs;
        public Queue<string> BotNames { get; } = botNames;
        public int BotsUsed { get; set; }
        public bool Started { get; set; }
        public PrivateEndReason? EndReason { get; set; }
        public IDisposable? StallTimer { get; set; }
        public object? StallToken { get; set; }
        public Dictionary<Guid, long> Returned { get; } = [];
        public HashSet<string> ServerRemovals { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeftBeforeEnd { get; } = new(StringComparer.Ordinal);
    }

    private sealed record BoolReply(bool Value);

    private sealed record StartPrivateMessage(PrivateStart Start, TaskCompletionSource<PrivateStartResult> Reply) : AskMessage<PrivateStartResult>(Reply);
    private sealed record RemoveAfterHandMessage(string TableId, Guid UserId, TaskCompletionSource<bool> Reply) : AskMessage<bool>(Reply);
    private sealed record StopPrivateMessage(TaskCompletionSource<int> Reply) : AskMessage<int>(Reply);
    private sealed record PrivateStallDueMessage(string TableId, long HandNumber, object Token) : Message;
}
