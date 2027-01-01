using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Bots;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Persistence;
using Limiar.Server.Api;
using Limiar.Server.Config;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Push;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Social;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Auth;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Tests.Tables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.PrivateMatch;

/// <summary>
/// Host ponta a ponta real da partida privada (S1-T7a + S1-T7b + S1-T7d):
/// <see cref="Program"/> real em <c>Staging</c> com PostgreSQL 17 real (<c>limiar_app</c>),
/// <see cref="Matchmaker"/> real (<see cref="IPrivateTables"/>), <see cref="WaitingRooms"/> real,
/// <see cref="PgPrivateEntryGate"/> real (<see cref="IPrivateEntryGate"/>), <see cref="PgWalletService"/> real,
/// <see cref="PersistenceWorker"/> + <see cref="HandHistorySink"/> reais, <see cref="EscrowRecoveryService"/> real
/// e SignalR <see cref="TableHub"/> + HTTP reais. Zero fakes de <see cref="IPrivateTables"/> ou <see cref="IPrivateEntryGate"/>.
/// </summary>
internal sealed class PrivateMatchHost : WebApplicationFactory<Program>
{
    public const string RoomPath = "/api/rooms/private";

    private readonly PgDatabase _db;
    private readonly ulong _seed;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly IPAddress _initialRemoteIp;
    private readonly RemoteIpFilter _ipFilter;
    private readonly List<PrivateGameClient> _clients = [];
    private long _hands;
    private int _pending;

    public PrivateMatchHost(
        PgDatabase db,
        ulong seed = 7001,
        IReadOnlyDictionary<string, string?>? settings = null,
        IPAddress? remoteIp = null,
        DateTimeOffset? startUtc = null)
    {
        _db = db;
        _seed = seed;
        _settings = settings ?? new Dictionary<string, string?>();
        _initialRemoteIp = remoteIp ?? IPAddress.Loopback;
        _ipFilter = new RemoteIpFilter(_initialRemoteIp);
        var now = startUtc ?? DateTimeOffset.UtcNow;
        Time = new TimerTimeProvider(now);
        Clock = new FakeClock(now.ToUnixTimeMilliseconds());
    }

    public IPAddress RemoteIp { get => _ipFilter.Current; set => _ipFilter.Current = value; }

    public PgDatabase Db => _db;
    public FakeClock Clock { get; }
    public TimerTimeProvider Time { get; }
    public TeeSink Sink { get; private set; } = null!;

    public TableRegistry Tables => Services.GetRequiredService<TableRegistry>();
    public Matchmaker Matchmaker => Services.GetRequiredService<Matchmaker>();
    public WaitingRooms WaitingRooms => Services.GetRequiredService<WaitingRooms>();
    public SignalRFrameDispatcher Dispatcher => Services.GetRequiredService<SignalRFrameDispatcher>();
    public ConnectionRegistry Connections => Services.GetRequiredService<ConnectionRegistry>();
    public PersistenceWorker PersistenceWorker => Services.GetRequiredService<PersistenceWorker>();
    public LedgerService Ledger => Services.GetRequiredService<LedgerService>();

    public int Pending => Volatile.Read(ref _pending);
    internal void BeginCommand() => Interlocked.Increment(ref _pending);
    internal void EndCommand() => Interlocked.Decrement(ref _pending);

    public IReadOnlyList<PrivateGameClient> Clients
    {
        get { lock (_clients) return [.. _clients]; }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Staging");
        builder.UseSetting("Jwt:Key", AuthApp.JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", "e2e-private-player-directory-secret-012345");
        builder.UseSetting("ConnectionStrings:Limiar", _db.AppConnectionString);
        builder.UseSetting("Persistence:RecoverEscrowOnStartup", "true");
        builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
        builder.UseSetting("Auth:MaxGuestsPerIp", "10000");
        builder.UseSetting("Auth:RequestsPerMinutePerIp", "10000");
        builder.UseSetting("Matchmaking:ExcludeSameNetwork", "false");

        builder.UseSetting("Social:Enabled", "true");
        builder.UseSetting("Social:Rooms:Enabled", "true");
        builder.UseSetting("Social:PrivateTables:Enabled", "true");
        builder.UseSetting("Social:PrivateTables:MaxBotReplacements", "2");
        builder.UseSetting("Social:PrivateTables:DailyLossLimit", "1200");
        builder.UseSetting("Social:RequestsPerMinute", "10000");
        builder.UseSetting("Social:SendsPerMinute", "10000");
        builder.UseSetting("Social:SendsPerIpPerMinute", "10000");
        builder.UseSetting("Social:Rooms:CodesPerMinute", "10000");
        builder.UseSetting("Social:Rooms:CodesPerIpPerMinute", "10000");
        builder.UseSetting("Social:Rooms:PushWritesPerMinute", "10000");

        // Limiares explícitos de ensaio (nunca valores de produção).
        builder.UseSetting("SecurityJobs:Enabled", "true");
        builder.UseSetting("SecurityJobs:Private:Pair24hChips", "1000");
        builder.UseSetting("SecurityJobs:Private:Pair7dChips", "3000");
        builder.UseSetting("SecurityJobs:Private:AllInCount24h", "3");
        builder.UseSetting("SecurityJobs:Private:AllInChips24h", "500");
        builder.UseSetting("SecurityJobs:Private:Split24hChips", "1500");
        builder.UseSetting("SecurityJobs:Private:Chain24hChips", "800");
        builder.UseSetting("SecurityJobs:Private:BotBridge24hChips", "600");
        builder.UseSetting("SecurityJobs:Private:BotGain24hChips", "2000");
        builder.UseSetting("SecurityJobs:Private:BotGain7dChips", "5000");
        builder.UseSetting("SecurityJobs:Private:PurchaseLossChips", "1000");
        builder.UseSetting("SecurityJobs:Private:PurchaseLossShare", "0.5");
        builder.UseSetting("SecurityJobs:Private:BankDailyLossAlert", "1500");

        builder.UseSetting("Hub:CommandsPerSecond", "100000");
        builder.UseSetting("Hub:UserCommandsPerSecond", "100000");
        builder.UseSetting("Hub:UserCommandBurst", "100000");
        builder.UseSetting("Hub:RebuysPerSecond", "100000");
        builder.UseSetting("Hub:RebuysPerMinute", "100000");
        builder.UseSetting("Hub:IdempotencyMaxPerUser", "1000000");
        builder.UseSetting("Hub:IdempotencyMaxTotal", "1000000");

        foreach (var (key, value) in _settings)
            builder.UseSetting(key, value);

        builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton<IClock>(Clock);
            services.AddSingleton<IInvitePush>(new NoOpPush());
            services.AddSingleton<IStartupFilter>(_ipFilter);
            services.AddSingleton(sp =>
            {
                var config = sp.GetRequiredService<LimiarConfig>();
                Sink = new TeeSink(sp.GetRequiredService<ITableEventSink>());
                return new TableActorServices(
                    Clock,
                    new SeededRandomSource(_seed),
                    new SeededRandomSource(_seed ^ 0x5EED),
                    new BotPolicy(config.Bots),
                    [.. Enumerable.Range(0, 32).Select(i => (byte)i)],
                    Sink,
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger("Limiar.Tables"),
                    () => new Guid((int)_seed, 7, 7, BitConverter.GetBytes(Interlocked.Increment(ref _hands))));
            });
        });
    }

    // ------------------------------------------------------------ jogadores (HTTP + SignalR)

    public async Task<Phone> CreatePlayerAsync(string nick, bool savedAccount = true, long balance = 2_000, string? device = null, string provider = "google")
    {
        var fullDevice = device is null ? null : device.Length >= 16 ? device : $"e2e-device-{device}-0000000000";
        var phone = await this.GuestAsync(fullDevice);
        await OkAsync(phone, "/api/me/nickname", new { nickname = nick, rulesAccepted = true }, method: HttpMethod.Put);
        if (savedAccount)
            await LinkStoreAsync(phone, provider);
        await _db.SetBalanceAsync(phone.UserId, balance);
        return phone;
    }

    public Task LinkStoreAsync(Phone phone, string provider = "google") =>
        _db.ExecAsync($"INSERT INTO auth_identities (user_id, provider, provider_subject) VALUES ('{phone.UserId}', '{provider}', '{Guid.NewGuid():N}')");

    public async Task<Guid> MakeFriendsAsync(Phone a, Phone b)
    {
        var code = (await GetAsync(b, "/api/friends")).GetProperty("code").GetString();
        await OkAsync(a, "/api/friends/requests", new { code }, "202");
        var reqId = (await GetAsync(b, "/api/friends")).GetProperty("incoming")[0].GetProperty("requestId").GetGuid();
        await OkAsync(b, "/api/friends/requests/accept", new { requestId = reqId });
        await using var cmd = _db.DataSource.CreateCommand($"""
            SELECT id::text FROM friendships
             WHERE first_user = least('{a.UserId}'::uuid, '{b.UserId}'::uuid)
               AND second_user = greatest('{a.UserId}'::uuid, '{b.UserId}'::uuid)
            """);
        return Guid.Parse((string)(await cmd.ExecuteScalarAsync())!);
    }

    public async Task<PrivateGameClient> ConnectHubAsync(Phone phone, bool autoPlay = true)
    {
        var server = Server;
        var url = new Uri(server.BaseAddress, $"{TableHub.Path}?access_token={phone.Access}&pv=1");
        var conn = new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = async (ctx, ct) => await server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct);
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options)
            .Build();

        var client = new PrivateGameClient(this, phone.UserId, conn) { AutoPlay = autoPlay };
        lock (_clients) _clients.Add(client);
        Connections.TryGet(phone.UserId, out var previous);
        await conn.StartAsync();
        await WaitForAsync(() => Connections.TryGet(phone.UserId, out var current) && current != previous, $"registro Hub de {phone.UserId}");
        return client;
    }

    // ------------------------------------------------------------ HTTP salas & admin

    public async Task<(string Code, JsonElement Body, string Text)> CallAsync(Phone phone, string path, object? body = null, HttpMethod? method = null)
    {
        using var req = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", phone.Access);
        using var res = await CreateClient().SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        var json = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        return ((res.StatusCode, json).Code(), json, text);
    }

    public async Task<JsonElement> OkAsync(Phone phone, string path, object? body = null, string expected = "200", HttpMethod? method = null)
    {
        var r = await CallAsync(phone, path, body, method);
        Assert.Equal(expected, r.Code);
        return r.Body;
    }

    public Task<JsonElement> GetAsync(Phone phone, string path, string expected = "200") =>
        OkAsync(phone, path, null, expected, HttpMethod.Get);

    public Task<JsonElement> CreateRoomAsync(Phone host, bool fillWithBots) =>
        OkAsync(host, RoomPath, new { fillWithBots }, "201");

    public async Task<string> CreateLinkAsync(Phone host) =>
        (await OkAsync(host, RoomPath + "/link")).GetProperty("code").GetString()!;

    public Task<JsonElement> JoinRoomAsync(Phone guest, string code, string expected = "200") =>
        OkAsync(guest, RoomPath + "/join", new { code, confirmBlocked = false }, expected);

    public Task<JsonElement> CurrentRoomAsync(Phone p, string expected = "200") =>
        GetAsync(p, RoomPath + "/current", expected);

    public Task<JsonElement> StartRoundAsync(Phone host, int version, string expected = "200") =>
        OkAsync(host, RoomPath + "/start", new { version }, expected);

    public Task<JsonElement> ConfirmRoundAsync(Phone member, Guid startId, string expected = "200") =>
        OkAsync(member, RoomPath + "/start/confirm", new { startId }, expected);

    public async Task<HttpResponseMessage> AdminPostAsync(string path) =>
        await CreateClient().PostAsync(path, null);

    public async Task<IntegritySnapshot> AdminIntegrityAsync()
    {
        var res = await CreateClient().GetAsync("/admin/integrity");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var snap = await res.Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(snap);
        return snap!;
    }

    // ------------------------------------------------------------ relógio virtual e convergência

    public async Task SettleAsync()
    {
        var stable = 0;
        long last = -1;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await Matchmaker.SyncAsync();
            foreach (var t in Tables.Tables)
            {
                try { await t.Actor.InvokeAsync(_ => 0); }
                catch (ObjectDisposedException) { }
            }
            var count = Clients.Sum(c => c.ReceivedCount);
            var busy = Pending > 0 || HumanMustAct() || ClientBehind();
            stable = !busy && count == last ? stable + 1 : 0;
            if (stable >= 3) return;
            last = count;
            await Task.Delay(12);
        }
        throw new TimeoutException($"Sistema não estabilizou: pendentes={Pending}, humano={HumanMustAct()}, atrasado={ClientBehind()}");
    }

    public async Task WaitForAsync(Func<bool> done, string what, int timeoutSeconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!done())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timeout aguardando: {what}");
            await Task.Delay(10);
        }
    }

    public async Task WaitForAsync(Func<Task<bool>> done, string what, int timeoutSeconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!await done())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timeout aguardando: {what}");
            await Task.Delay(10);
        }
    }

    public async Task RunUntilAsync(Func<bool> done, int maxSteps = 500)
    {
        for (var step = 0; step < maxSteps; step++)
        {
            await SettleAsync();
            if (done()) return;
            var due = Clock.NextDueMs ?? throw new InvalidOperationException("Nada agendado e a condição não foi atingida.");
            Clock.AdvanceTo(due);
        }
        throw new InvalidOperationException($"Condição não atingida em {maxSteps} passos.");
    }

    private bool ClientBehind()
    {
        var clients = Clients;
        foreach (var t in Tables.Tables)
        {
            var version = t.Actor.Current.StateVersion;
            foreach (var (playerId, _) in Dispatcher.MembersOf(t.TableId))
            {
                var user = t.Seats.FirstOrDefault(s => s?.PlayerId == playerId)?.UserId;
                var client = clients.LastOrDefault(c => c.UserId == user);
                if (client is { IsCurrent: true } && client.LastVersion < version
                    && !client.Received.Any(e => PrivateGameClient.Version(e) >= version))
                    return true;
            }
        }
        return false;
    }

    private bool HumanMustAct()
    {
        foreach (var t in Tables.Tables)
        {
            var state = t.Actor.Current.State;
            if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) continue;
            foreach (var seat in PendingSeats(hand))
            {
                var user = t.Seats[seat]?.UserId;
                if (user is not null && Clients.Any(c => c.UserId == user && c.WillAct))
                    return true;
            }
        }
        return false;
    }

    private static IEnumerable<int> PendingSeats(HandState hand) => hand.Phase switch
    {
        HandPhase.ChoosingReveal => hand.ActionOrder.Where(s => hand.Players[s].ChosenSlot is null),
        HandPhase.Betting or HandPhase.HitOrStay when hand.ToActSeat is { } s => [s],
        _ => [],
    };

    public override async ValueTask DisposeAsync()
    {
        foreach (var c in Clients)
            await c.Connection.DisposeAsync();
        await base.DisposeAsync();
    }

    private sealed class NoOpPush : IInvitePush
    {
        public bool Enabled => true;
        public long Dropped => 0;
        public long Failures(PushPlatform platform, PushFailure code) => 0;
        public Task<PushResult> EnqueueAsync(PushDevice device, Guid inviteId, string collapseKey, DateTimeOffset expiresAt,
            Func<CancellationToken, Task<string?>> text) => Task.FromResult(PushResult.Accepted);
    }

    private sealed class RemoteIpFilter(IPAddress ip) : IStartupFilter
    {
        public IPAddress Current { get; set; } = ip;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress = Current;
                return nextMiddleware(ctx);
            });
            next(app);
        };
    }
}

/// <summary>Cliente SignalR real para os cenários ponta a ponta da partida privada.</summary>
internal sealed class PrivateGameClient
{
    private readonly PrivateMatchHost _host;
    private readonly Lock _gate = new();
    private readonly List<JsonElement> _received = [];
    private readonly HashSet<long> _actedTurns = [];
    private readonly HashSet<Guid> _chosenHands = [];
    private readonly List<string> _errors = [];
    private readonly TaskCompletionSource<Exception?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private JsonElement? _lastSnapshot;
    private (Guid HandId, JsonElement Turn)? _held;
    private long _last = -1;

    public PrivateGameClient(PrivateMatchHost host, string userId, HubConnection connection)
    {
        _host = host;
        UserId = userId;
        Connection = connection;
        connection.On<JsonElement>(TableHub.ClientEventMethod, OnEvent);
        connection.Closed += ex =>
        {
            _closed.TrySetResult(ex);
            return Task.CompletedTask;
        };
    }

    public string UserId { get; }
    public HubConnection Connection { get; }
    public bool AutoPlay { get; set; }
    public bool AllInWhenPossible { get; set; }
    public bool Hold { get; set; }
    public bool WillAct => AutoPlay && !Hold && IsCurrent;
    public bool IsCurrent => !_closed.Task.IsCompleted;

    public int? Seat { get; private set; }
    public string? TableId { get; private set; }
    public JsonElement? LastSnapshot { get { lock (_gate) return _lastSnapshot; } }
    public int ReceivedCount { get { lock (_gate) return _received.Count; } }
    public IReadOnlyList<JsonElement> Received { get { lock (_gate) return [.. _received]; } }
    public IReadOnlyList<string> Errors { get { lock (_gate) return [.. _errors]; } }
    public long LastVersion { get { lock (_gate) return _last; } }

    public Task<CommandAck> JoinPublicAsync(string tier = "rookie", long buyIn = 200) =>
        Connection.InvokeAsync<CommandAck>("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), tier, buyIn));

    public Task<CommandAck> LeaveTableAsync(string? tableId = null) =>
        Connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), tableId ?? TableId!));

    public Task<CommandAck> RebuyAsync(long amount, string? tableId = null) =>
        Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), tableId ?? TableId!, amount));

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

    public void ResetForNewMatch()
    {
        lock (_gate)
        {
            _last = -1;
            _actedTurns.Clear();
            _chosenHands.Clear();
            _lastSnapshot = null;
            _held = null;
            TableId = null;
            Seat = null;
        }
    }

    private void OnEvent(JsonElement raw)
    {
        var e = raw.Clone();
        lock (_gate)
        {
            _received.Add(e);
            var type = Type(e);
            if (type is EventTypes.SessionReplaced or EventTypes.ClientOutdated or EventTypes.ServerNotice)
                return;

            if (type == EventTypes.TableSnapshot)
            {
                var snapTable = e.GetProperty("tableId").GetString();
                if (snapTable != TableId)
                {
                    _last = -1;
                    _actedTurns.Clear();
                    _chosenHands.Clear();
                }
                var v = Version(e);
                if (v < _last) return;
                _last = v;
                _lastSnapshot = e;
                var p = e.GetProperty("payload");
                TableId = snapTable;
                Seat = p.GetProperty("yourSeat").GetInt32();
                if (AutoPlay) ActOnSnapshot(e);
                return;
            }

            if (e.TryGetProperty("tableId", out var tid) && tid.GetString() != TableId)
                return;
            var ver = Version(e);
            if (ver <= _last) return;
            _last = ver;

            if (type == EventTypes.CardsDealt && AutoPlay
                && e.GetProperty("payload").GetProperty("yourCards").ValueKind == JsonValueKind.Array)
            {
                Choose(HandId(e));
            }
            else if (type == EventTypes.TurnStarted && AutoPlay)
            {
                ActOnTurn(HandId(e), e.GetProperty("payload"));
            }
        }
    }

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

        if (legal.TryGetProperty("canHit", out _))
        {
            Send("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), TableId!, handId, turnId, Limiar.Contracts.HitDecision.Stay));
            return;
        }

        Limiar.Contracts.BetAction action;
        long? amount = null;
        var allIn = legal.TryGetProperty("allInAmount", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : (long?)null;
        if (AllInWhenPossible && allIn is > 0)
        {
            action = BetAction.AllIn;
        }
        else if (legal.GetProperty("canCheck").GetBoolean())
        {
            action = BetAction.Check;
        }
        else
        {
            var call = legal.GetProperty("callAmount").GetInt64();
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
