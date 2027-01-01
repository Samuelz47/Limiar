using System.Collections.Concurrent;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Tests.Tables;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Matchmaking;

internal sealed class RecordingListener : IMatchmakingListener
{
    public ConcurrentQueue<SeatAssignment> Seated { get; } = new();
    public ConcurrentQueue<(SeatAssignment Seat, RemovalReason Reason, long CashOut)> Unseated { get; } = new();
    public ConcurrentQueue<(string UserId, string Code)> QueueFailed { get; } = new();

    public ConcurrentQueue<string> Suspended { get; } = new();

    public void OnTableSuspended(string tableId) => Suspended.Enqueue(tableId);
    public void OnSeated(SeatAssignment seat) => Seated.Enqueue(seat);
    public void OnUnseated(SeatAssignment seat, RemovalReason reason, long cashOut) => Unseated.Enqueue((seat, reason, cashOut));
    public void OnQueueFailed(string userId, string errorCode) => QueueFailed.Enqueue((userId, errorCode));
}

/// <summary>
/// Matchmaker com relógio virtual, RNG semeado, carteira/escrow em memória e todos os eventos das mesas gravados.
/// Humanos "jogam" na hora (escolhem a carta 0, check ou fold, param: só perdem antes) para não tomar strike AFK, a menos que
/// <see cref="HumansPlay"/> seja falso.
/// </summary>
internal sealed class MatchmakerHarness : IAsyncDisposable
{
    public const long StartMs = TableHarness.StartMs;
    public const long Balance = 100_000;

    private static readonly Lazy<LimiarConfig> Config = new(() =>
        LimiarConfig.Load(Path.Combine(AppContext.BaseDirectory, "config")));

    private readonly ConcurrentDictionary<string, long> _granted = new();
    private long _tables;
    private long _hands;

    /// <param name="wrapWallet">Troca a carteira que o Matchmaker vê (ex.: para mexer na mesa no meio de uma recompra).</param>
    /// <param name="pg">M4-T2: carteira, escrow e ledger no PostgreSQL (usuários com id uuid, criados por <see cref="User"/>).
    /// Sem ele, tudo em memória (<see cref="Wallet"/>, <see cref="Escrow"/>).</param>
    /// <param name="historySink">Decora o sink das mesas (ex.: <c>HandHistorySink</c> do <c>hand_history</c>).</param>
    /// <param name="tableIds">Troca o gerador de id de mesa (SEC-M4L-02: ids que o banco já conhece).</param>
    /// <param name="wrapEscrow">Troca o escrow que o Matchmaker vê (ex.: gravação do fim de mão que falha). A carteira
    /// continua usando o de verdade.</param>
    /// <param name="names">Troca o sorteio dos nomes da mesa (M4-T35).</param>
    /// <param name="lease">Trava de instância (SEC-M4L2-06); sem ela, como em memória/dev, nada é conferido.</param>
    public MatchmakerHarness(
        ulong seed = 1,
        MatchmakingOptions? options = null,
        Func<IWalletService, IWalletService>? wrapWallet = null,
        PgDatabase? pg = null,
        Func<ITableEventSink, TableRegistry, ITableEventSink>? historySink = null,
        Func<string>? tableIds = null,
        Func<IEscrowStore, IEscrowStore>? wrapEscrow = null,
        IInstanceLease? lease = null,
        SeatNames? names = null,
        PrivateTableOptions? privateTables = null,
        Action<InMemoryWalletOptions>? configureWallet = null)
    {
        Clock = new FakeClock(StartMs);
        Names = names ?? new SeatNames(new byte[32]);
        Pg = pg;
        var walletOptions = new InMemoryWalletOptions { InitialBalance = 0 };
        configureWallet?.Invoke(walletOptions);
        Wallet = new InMemoryWalletService(Escrow, walletOptions);
        IWalletService baseWallet = pg is null ? Wallet : pg.Wallet;
        _wallet = new CountingWallet(wrapWallet?.Invoke(baseWallet) ?? baseWallet, _inFlight);
        // Ids de mesa únicos por banco: as chaves de cash-out/bot levam o id da mesa.
        var tablePrefix = pg is null ? "t" : "p" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()[..3]) + "t";
        var tableServices = new TableActorServices(
            Clock,
            new SeededRandomSource(seed),
            new SeededRandomSource(seed ^ 0x5EED),
            new BotPolicy(Config.Value.Bots),
            [.. Enumerable.Range(0, 32).Select(i => (byte)i)],
            historySink?.Invoke(Sink, Registry) ?? Sink,
            Log,
            HandIdFactory: () => new Guid((int)seed, 0, 0, BitConverter.GetBytes(Interlocked.Increment(ref _hands))));
        Matchmaker = new Matchmaker(new MatchmakerServices(
            Config.Value.Economy,
            Config.Value.Bots.ProfileWeights,
            _wallet,
            new CountingEscrow(wrapEscrow?.Invoke(pg?.Escrow ?? (IEscrowStore)Escrow) ?? pg?.Escrow ?? (IEscrowStore)Escrow, _inFlight),
            Registry,
            tableServices,
            Names,
            new SeededRandomSource(seed * 31 + 7),
            Listener,
            options,
            tableIds ?? (() => $"{tablePrefix}{Interlocked.Increment(ref _tables)}"),
            BuyInNonceFactory: () => Interlocked.Exchange(ref _nextBuyInNonce, null) ?? Guid.NewGuid().ToString("N"),
            InstanceLease: lease,
            PrivateTables: privateTables));
    }

    private string? _nextBuyInNonce;

    /// <summary>
    /// Costura de teste da chave do buy-in (P-136, D-074): o nonce do <b>próximo</b> buy-in de humano
    /// (<c>buyin:{mesa}:{assento}:{nonce}</c>), uma vez; depois volta a ser aleatório. Só para os testes que repetem a chave
    /// de propósito (SEC-M4L2-01, SEC-FX); em produção a costura é <c>null</c> e o cliente não tem como escolher a chave.
    /// </summary>
    public string? NextBuyInNonce
    {
        get => Volatile.Read(ref _nextBuyInNonce);
        set => Volatile.Write(ref _nextBuyInNonce, value);
    }

    /// <summary>Entra no tier <paramref name="tier"/> com o nonce da chave do buy-in escolhido pelo teste (<see cref="NextBuyInNonce"/>).</summary>
    public async Task<JoinResult> JoinWithBuyInNonceAsync(MatchmakingPlayer player, long buyIn, string nonce, string tier = "rookie")
    {
        NextBuyInNonce = nonce;
        try { return await Matchmaker.JoinAsync(new JoinRequest(player, tier, buyIn)); }
        finally { NextBuyInNonce = null; }
    }

    private readonly CountingWallet _wallet;

    /// <summary>Chamadas à carteira e ao escrow sem resposta (P-332); o <see cref="SettleAsync"/> espera chegar a zero.</summary>
    private readonly InFlightCalls _inFlight = new();

    /// <summary>Banco do modo PostgreSQL (<c>null</c> = em memória).</summary>
    public PgDatabase? Pg { get; }

    public static EconomyConfig Economy => Config.Value.Economy;
    public static RoomConfig Rookie => Economy.Rooms.Single(r => r.Tier == "rookie");

    public FakeClock Clock { get; }
    public RecordingSink Sink { get; } = new();
    public RecordingListener Listener { get; } = new();
    public InMemoryEscrowStore Escrow { get; } = new();
    public InMemoryWalletService Wallet { get; }
    public TableRegistry Registry { get; } = new();
    public SeatNames Names { get; }
    public Matchmaker Matchmaker { get; }
    public bool HumansPlay { get; set; } = true;

    /// <summary>Log das mesas e do Matchmaker (os críticos aparecem na falha do <see cref="DisposeAsync"/>).</summary>
    public ListLogger<Matchmaker> Log { get; } = new();

    /// <summary>
    /// O teste provoca de propósito uma divergência mesa × ledger. Sem isso, <see cref="DisposeAsync"/> falha se o
    /// Matchmaker registrou alguma violação da <c>INV-02-LEDGER</c> (SEC-T8-02): todo teste do Matchmaker vira também
    /// teste de falso positivo do detector.
    /// </summary>
    public bool ExpectLedgerViolations { get; set; }

    /// <summary>Σ dos saldos dados aos usuários (a banca começa em 0).</summary>
    public long Granted => _granted.Values.Sum();

    /// <summary>Σ carteiras + Σ escrow + Σ bancas: tem de ser igual a <see cref="Granted"/> entre mãos (regra de ouro 6).</summary>
    public long ChipsInSystem => Wallet.TotalUserBalance + Escrow.TotalStack + Wallet.TotalHouseBalance;

    public MatchmakingPlayer User(string id, string? device = null, string? ip = null, long balance = Balance)
    {
        if (Pg is null) Wallet.SetBalance(id, balance);
        else Pg.NewUserAsync(balance, Guid.Parse(id)).GetAwaiter().GetResult();
        _granted[id] = balance;
        return new MatchmakingPlayer(id, "Nome_" + id, device ?? "dev-" + id, ip ?? IpFor(id));
    }

    private readonly ConcurrentDictionary<string, string> _ips = new();
    private int _nextNet;

    /// <summary>IP fixo por usuário, cada um numa rede /24 diferente.</summary>
    private string IpFor(string id) => _ips.GetOrAdd(id, _ =>
    {
        var n = Interlocked.Increment(ref _nextNet);
        return $"10.{n / 250}.{n % 250}.1";
    });

    public async Task<JoinResult> JoinAsync(MatchmakingPlayer player, long buyIn = 1000, string tier = "rookie")
    {
        var r = await Matchmaker.JoinAsync(new JoinRequest(player, tier, buyIn));
        await SettleAsync();
        return r;
    }

    public async Task<SeatAssignment> SeatAsync(string id, long buyIn = 1000, string? device = null, string? ip = null)
    {
        var r = await JoinAsync(User(id, device, ip), buyIn);
        Assert.Equal(JoinStatus.Seated, r.Status);
        return r.Seat!;
    }

    public RegisteredTable Table(string tableId)
    {
        Assert.True(Registry.TryGetTable(tableId, out var t), $"mesa {tableId} não existe");
        return t;
    }

    public TableState StateOf(string tableId) => Table(tableId).Actor.Current.State;

    /// <summary>
    /// Espera o Matchmaker e as mesas ficarem parados (inclui continuações em thread pool) <b>e</b> toda chamada à carteira
    /// e ao escrow responder. O estorno e a repetição da quarentena rodam fora do laço, que o <c>SyncAsync</c> não vê: sem
    /// isso o teste anda o relógio virtual com o banco ainda respondendo (P-332). Espera em tempo real, até 20 s.
    /// </summary>
    public async Task SettleAsync()
    {
        var last = "";
        var stable = 0;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        for (var i = 0; i < 500 && stable < 2;)
        {
            var idle = _inFlight.Count == 0; // lido antes dos Sync: o Post de quem já respondeu está na fila
            await Matchmaker.SyncAsync();
            foreach (var t in Registry.Tables)
            {
                try { await t.Actor.InvokeAsync(_ => 0); }
                catch (ObjectDisposedException) { }
            }
            await Matchmaker.SyncAsync();
            await Task.Delay(1);
            var now = Fingerprint();
            idle &= _inFlight.Count == 0;
            stable = idle && now == last ? stable + 1 : 0;
            last = now;
            if (stable == 0 && HumansPlay && await PlayHumansAsync())
                last = "";
            if (idle)
                i++;
            else if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Carteira ou escrow sem resposta há 20 s ({_inFlight.Count} chamada(s) em voo).");
        }
    }

    private string Fingerprint() =>
        string.Join(",", Registry.Tables.OrderBy(t => t.TableId).Select(t => $"{t.TableId}:{t.Actor.Current.StateVersion}"))
        + $"|{_wallet.Operations}|{Listener.Seated.Count}|{Listener.QueueFailed.Count}|{Sink.Updates.Count}";

    /// <summary>Cada humano com decisão pendente age na hora. Devolve se alguém agiu.</summary>
    private async Task<bool> PlayHumansAsync()
    {
        var acted = false;
        foreach (var t in Registry.Tables)
        {
            var state = t.Actor.Current.State;
            if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) continue;
            foreach (var seat in t.Seats)
            {
                if (seat is not { IsBot: false } || !hand.Players.TryGetValue(seat.Seat, out var p) || p.Folded) continue;
                EngineCommand? cmd = hand.Phase switch
                {
                    HandPhase.ChoosingReveal when p.ChosenSlot is null => new ChooseReveal(seat.Seat, 0),
                    HandPhase.Betting when hand.ToActSeat == seat.Seat =>
                        new PlaceBet(seat.Seat, hand.TurnId, BettingRules.Legal(hand, seat.Seat)?.CanCheck == true ? BetAction.Check : BetAction.Fold),
                    HandPhase.HitOrStay when hand.ToActSeat == seat.Seat => new HitOrStay(seat.Seat, hand.TurnId, HitDecision.Stay),
                    _ => null,
                };
                if (cmd is null) continue;
                try { acted |= (await t.Actor.SubmitAsync(new PlayHand(cmd))).Ok; }
                catch (ObjectDisposedException) { }
            }
        }
        return acted;
    }

    public Task AdvanceAsync(long ms) => AdvanceToAsync(Clock.NowMs + ms);

    /// <summary>Avança o relógio prazo a prazo, deixando tudo assentar entre os disparos.</summary>
    public async Task AdvanceToAsync(long targetMs)
    {
        await SettleAsync();
        while (Clock.NextDueMs is { } due && due <= targetMs)
        {
            Clock.AdvanceTo(due);
            await SettleAsync();
        }
        Clock.AdvanceTo(targetMs);
        await SettleAsync();
    }

    /// <summary>Avança até a condição valer (ou falha depois de <paramref name="maxMs"/>).</summary>
    public async Task AdvanceUntilAsync(Func<bool> condition, long maxMs = 600_000)
    {
        var end = Clock.NowMs + maxMs;
        await SettleAsync();
        while (!condition())
        {
            Assert.True(Clock.NextDueMs is { } due && due <= end, "condição não aconteceu a tempo");
            Clock.AdvanceTo(Clock.NextDueMs!.Value);
            await SettleAsync();
        }
    }

    /// <summary>
    /// Invariantes sobre todos os eventos gravados: bot só senta com &lt; 4 ocupados (nunca 5ª/6ª vaga,
    /// 03 §4 passo 6) e nenhuma mesa passa de 6.
    /// </summary>
    public void AssertSeatInvariants()
    {
        foreach (var table in Sink.Updates.GroupBy(u => u.TableId))
        {
            var occupied = new HashSet<int>();
            foreach (var e in table.SelectMany(u => u.Events))
            {
                switch (e)
                {
                    case PlayerSeated s:
                        if (s.IsBot) Assert.True(occupied.Count < HandRules.MinPlayers, $"{table.Key}: bot sentou com {occupied.Count} ocupados");
                        Assert.True(occupied.Add(s.Seat));
                        break;
                    case SeatFreed f:
                        Assert.True(occupied.Remove(f.Seat));
                        break;
                }
                Assert.True(occupied.Count <= HandRules.SeatCount);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Matchmaker.DisposeAsync();
        if (!ExpectLedgerViolations)
            Assert.True(Matchmaker.LedgerViolations == 0, string.Join("\n", Log.Entries
                .Where(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Critical).Select(e => e.Message)));
    }
}

/// <summary>
/// Chamadas assíncronas à carteira e ao escrow ainda sem resposta. Uma chamada só sai da conta <b>depois</b> de quem a
/// esperava rodar até o próximo <c>await</c> (o <c>SetResult</c> roda a continuação na hora, por isso o
/// <c>TaskCompletionSource</c> sem <c>RunContinuationsAsynchronously</c>): no estorno e na quarentena, até o <c>Post</c> no
/// laço ou até a chamada seguinte, que já entra na conta.
/// </summary>
internal sealed class InFlightCalls
{
    private long _count;

    public long Count => Interlocked.Read(ref _count);

    public ValueTask<T> Track<T>(ValueTask<T> call) => call.IsCompleted ? call : new ValueTask<T>(Hold(call.AsTask()));

    private Task<T> Hold<T>(Task<T> call)
    {
        Interlocked.Increment(ref _count);
        var done = new TaskCompletionSource<T>();
        _ = call.ContinueWith(t =>
        {
            try
            {
                if (t.IsFaulted) done.TrySetException(t.Exception!.InnerExceptions);
                else if (t.IsCanceled) done.TrySetCanceled();
                else done.TrySetResult(t.Result);
            }
            finally { Interlocked.Decrement(ref _count); }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return done.Task;
    }
}

/// <summary>
/// Conta as chamadas que mexem em dinheiro (o "algo mudou" do <see cref="MatchmakerHarness.SettleAsync"/>) e as que
/// ainda não responderam (<see cref="InFlightCalls"/>).
/// </summary>
internal sealed class CountingWallet(IWalletService inner, InFlightCalls inFlight) : IWalletService
{
    private long _operations;

    public long Operations => Interlocked.Read(ref _operations);

    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inFlight.Track(inner.GetBalanceAsync(userId, ct));
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inFlight.Track(inner.GetHouseBalanceAsync(tier, ct));
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inFlight.Track(inner.FindTopUpAsync(request, ct));
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inFlight.Track(inner.GetTableNetAsync(tableId, ct));
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inFlight.Track(inner.AuditTableAsync(tableId, ct));

    public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => Count(inner.BuyInAsync(request, ct));
    public ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default) =>
        inFlight.Track(CountedGroup(inner.BuyInGroupAsync(start, tier, amount, ct)));
    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => Count(inner.TopUpAsync(request, ct));
    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
        Count(inner.RevertTopUpAsync(original, refusalCode, ct));
    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => Count(inner.CashOutAsync(request, ct));

    private ValueTask<WalletResult> Count(ValueTask<WalletResult> op) => inFlight.Track(Counted(op));

    private async ValueTask<WalletResult> Counted(ValueTask<WalletResult> op)
    {
        try { return await op.ConfigureAwait(false); }
        finally { Interlocked.Increment(ref _operations); }
    }

    private async ValueTask<PrivateEntryRefusal?> CountedGroup(ValueTask<PrivateEntryRefusal?> op)
    {
        try { return await op.ConfigureAwait(false); }
        finally { Interlocked.Increment(ref _operations); }
    }
}

/// <summary>Escrow com a mesma conta de chamadas sem resposta (a devolução pelo escrow lê o escrow fora do laço).</summary>
internal sealed class CountingEscrow(IEscrowStore inner, InFlightCalls inFlight) : IEscrowStore
{
    public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => inFlight.Track(inner.GetAsync(tableId, seat, ct));
    public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inFlight.Track(inner.FindByUserAsync(userId, ct));
    public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inFlight.Track(inner.ListAsync(ct));
    public ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default) =>
        inFlight.Track(inner.PersistHandAsync(tableId, handNumber, stacks, ct));
    public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => inFlight.Track(inner.IsTableIdUsedAsync(tableId, ct));
}
