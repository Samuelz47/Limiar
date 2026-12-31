using System.Net;
using System.Threading;
using Limiar.Bots;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Server.Auth;
using Limiar.Server.Config;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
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
using Limiar.Contracts;

namespace Limiar.Server.Tests.Integration;

/// <summary>
/// O <c>Program</c> real (DI completa da M2-T6) em memória, com relógio virtual (<see cref="FakeClock"/>), RNG das
/// mesas semeado e os lotes de domínio gravados (<see cref="TeeSink"/>, a "verdade" para comparar com o fio). Os
/// clientes são <see cref="GameClient"/> sobre <see cref="HubConnection"/> reais (WebSocket do <c>TestServer</c>).
/// </summary>
internal sealed class AppHost : WebApplicationFactory<Program>
{
    public const string JwtKey = "e2e-test-key-e2e-test-key-e2e-test-key-0001";
    public const string DirectorySecret = "e2e-player-directory-secret-0123456789abc";

    private readonly ulong _seed;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _services;
    private readonly IPAddress? _remoteIp;
    private readonly List<GameClient> _clients = [];
    private long _hands;
    private int _pending;

    public AppHost(
        ulong seed = 1,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null,
        IPAddress? remoteIp = null)
    {
        _seed = seed;
        _settings = settings ?? new Dictionary<string, string?>();
        _services = services;
        _remoteIp = remoteIp;
    }

    public FakeClock Clock { get; } = new(TableHarness.StartMs);

    /// <summary>Todos os lotes de domínio de todas as mesas, na ordem.</summary>
    public TeeSink Sink { get; private set; } = null!;

    public TableRegistry Tables => Services.GetRequiredService<TableRegistry>();
    public Matchmaker Matchmaker => Services.GetRequiredService<Matchmaker>();
    public SignalRFrameDispatcher Dispatcher => Services.GetRequiredService<SignalRFrameDispatcher>();
    public SnapshotBuilder Snapshots => Services.GetRequiredService<SnapshotBuilder>();
    public ConnectionRegistry Connections => Services.GetRequiredService<ConnectionRegistry>();

    /// <summary>Comandos de clientes ainda sem ack.</summary>
    public int Pending => Volatile.Read(ref _pending);

    internal void BeginCommand() => Interlocked.Increment(ref _pending);
    internal void EndCommand() => Interlocked.Decrement(ref _pending);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("PlayerDirectory:Secret", DirectorySecret);
        builder.UseSetting("Matchmaking:ExcludeSameNetwork", "false");
        // O relógio do rate limit é o real e os clientes automáticos agem em microssegundos (HUB-03 testa o limite).
        builder.UseSetting("Hub:CommandsPerSecond", "100000");
        builder.UseSetting("Hub:UserCommandsPerSecond", "100000"); // idem para os limites por usuário (P-03; HubLimitsTests)
        builder.UseSetting("Hub:UserCommandBurst", "100000");
        builder.UseSetting("Hub:RebuysPerSecond", "100000");
        builder.UseSetting("Hub:RebuysPerMinute", "100000");
        builder.UseSetting("Hub:IdempotencyMaxPerUser", "1000000");
        builder.UseSetting("Hub:IdempotencyMaxTotal", "1000000");
        foreach (var (key, value) in _settings) builder.UseSetting(key, value);

        builder.ConfigureLogging(l => l.SetMinimumLevel(LogLevel.Warning));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IClock>(Clock);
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
            if (_remoteIp is not null)
                services.AddSingleton<IStartupFilter>(new RemoteIpFilter(_remoteIp));
            _services?.Invoke(services);
        });
    }

    /// <summary>Claim <c>name</c> de cada usuário. O padrão não é nome do gerador, como o dos tokens de dev e de tester.</summary>
    public Func<string, string> NameOf { get; set; } = userId => $"e2e-{userId}";

    public string Token(string userId) =>
        Services.GetRequiredService<ITokenIssuer>().Issue(userId, NameOf(userId)).AccessToken;

    /// <summary>Conexão real com <c>?access_token=…&amp;pv=1</c>, como o app (03 §3.1).</summary>
    public HubConnection BuildConnection(string userId, IReadOnlyDictionary<string, string>? headers = null, string? accessToken = null)
    {
        var server = Server;
        var url = new Uri(server.BaseAddress, $"{TableHub.Path}?access_token={accessToken ?? Token(userId)}&pv=1");
        return new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = async (ctx, ct) =>
                {
                    var ws = server.CreateWebSocketClient();
                    if (headers is not null)
                        ws.ConfigureRequest = r => { foreach (var (k, v) in headers) r.Headers[k] = v; };
                    return await ws.ConnectAsync(ctx.Uri, ct);
                };
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options)
            .Build();
    }

    /// <summary>Conecta um cliente que joga sozinho (<see cref="GameClient.AutoPlay"/>).</summary>
    public async Task<GameClient> ConnectAsync(string userId, bool autoPlay = true, string? accessToken = null)
    {
        var client = new GameClient(this, userId, BuildConnection(userId, accessToken: accessToken)) { AutoPlay = autoPlay };
        lock (_clients) _clients.Add(client);
        Connections.TryGet(userId, out var previous);
        await client.Connection.StartAsync();
        // O StartAsync do cliente termina no handshake, antes do OnConnectedAsync: sem esperar o registro, a conexão
        // anterior do usuário pode se registrar depois desta e substituí-la, e o comando em voo é cancelado (P-82).
        await WaitForAsync(() => Connections.TryGet(userId, out var current) && current != previous, $"registro de {userId}");
        return client;
    }

    public IReadOnlyList<GameClient> Clients
    {
        get { lock (_clients) return [.. _clients]; }
    }

    /// <summary>Mesa única do teste.</summary>
    public RegisteredTable Table => Assert.Single(Tables.Tables);

    /// <summary>
    /// Espera o sistema parar com o relógio virtual parado: nenhum comando em voo, nenhum <c>Resync</c> em curso,
    /// filas do Matchmaker e das mesas vazias, todo cliente do grupo de uma mesa com a versão atual dela
    /// (<see cref="ClientBehind"/>) e nenhum frame novo chegando aos clientes por algumas rodadas. Frames sem mesa
    /// (<c>ServerNotice</c>, <c>stateVersion</c> 0) não têm versão a esperar: use <see cref="WaitForAsync"/>.
    /// </summary>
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
            var busy = Pending > 0 || Clients.Any(c => c.Resyncing) || HumanMustAct() || ClientBehind();
            stable = !busy && count == last ? stable + 1 : 0;
            if (stable >= 3) return;
            last = count;
            await Task.Delay(15);
        }
        throw new TimeoutException($"Sistema não parou: pendentes={Pending}, humano devendo ação={HumanMustAct()}, cliente atrasado={ClientBehind()}; {Describe()}");
    }

    /// <summary>
    /// Espera (tempo real, sem avançar o relógio virtual) o que o <see cref="SettleAsync"/> não enxerga, porque ainda
    /// está no fio ou fora das filas.
    /// </summary>
    public async Task WaitForAsync(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!done())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException($"Não aconteceu: {what}; {Describe()}");
            await Task.Delay(5);
        }
    }

    /// <summary>
    /// Algum membro do grupo de uma mesa ainda não recebeu a versão atual dela (P-82): os frames saem da mesa para a
    /// fila da conexão e daí para o WebSocket, e sob carga um cliente fica para trás por mais que as rodadas estáveis
    /// do <see cref="SettleAsync"/>. Avançar o relógio nessa hora abre a mão seguinte com o cliente ainda na anterior.
    /// Conta o frame mais novo <b>recebido</b>, mesmo o que o cliente descartou (HUB-04), que o <c>Resync</c> cobre.
    /// </summary>
    private bool ClientBehind()
    {
        var clients = Clients;
        return AnyMemberBehind((user, version) =>
        {
            var client = clients.LastOrDefault(c => c.UserId == user); // a conexão nova substitui a anterior
            return client is { IsCurrent: true } && client.LastVersion < version
                && !client.Received.Any(e => GameClient.Version(e) >= version);
        });
    }

    /// <summary>
    /// Vale <paramref name="behind"/>(usuário, versão atual da mesa) para algum membro do grupo de uma mesa? Serve ao
    /// <see cref="GameClient"/> (acima) e ao gravador de frames (<c>Security.Capture</c>, P-332).
    /// </summary>
    public bool AnyMemberBehind(Func<string?, long, bool> behind)
    {
        foreach (var t in Tables.Tables)
        {
            var version = t.Actor.Current.StateVersion;
            foreach (var (playerId, _) in Dispatcher.MembersOf(t.TableId))
                if (behind(t.Seats.FirstOrDefault(s => s?.PlayerId == playerId)?.UserId, version))
                    return true;
        }
        return false;
    }

    /// <summary>Avança o relógio virtual de prazo em prazo até <paramref name="done"/> (ou falha após muitos passos).</summary>
    public async Task RunUntilAsync(Func<bool> done, int maxSteps = 400)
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

    /// <summary>Algum humano com cliente automático deve uma ação (o teste não pode deixar o prazo dele vencer).</summary>
    private bool HumanMustAct()
    {
        foreach (var t in Tables.Tables)
        {
            var state = t.Actor.Current.State;
            if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) continue;
            foreach (var seat in Seats(hand))
            {
                var user = t.Seats[seat]?.UserId;
                if (user is not null && Clients.Any(c => c.UserId == user && c.WillAct)) return true;
            }
        }
        return false;
    }

    /// <summary>Diagnóstico: estado das mesas e dos clientes.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        foreach (var t in Tables.Tables)
        {
            var cur = t.Actor.Current;
            var h = cur.State.Hand;
            var missing = h is null ? "" : string.Join(",", Seats(h));
            parts.Add($"mesa {t.TableId} v{cur.StateVersion} {cur.State.Phase} mão={h?.Phase} vez={h?.ToActSeat} turno={h?.TurnId} "
                + $"faltam=[{missing}] assentos=[{string.Join(",", t.Seats.Select(s => s is null ? "-" : s.UserId ?? "bot"))}]");
        }
        foreach (var c in Clients)
            parts.Add($"{c.UserId}: assento={c.Seat} v{c.LastVersion} recebidos={c.ReceivedCount} auto={c.AutoPlay} atual={c.IsCurrent} erros=[{string.Join(",", c.Errors)}] "
                + $"últimos=[{string.Join(",", c.Received.TakeLast(4).Select(GameClient.Type))}]");
        return string.Join(" | ", parts);
    }

    private static IEnumerable<int> Seats(HandState hand) => hand.Phase switch
    {
        HandPhase.ChoosingReveal => hand.ActionOrder.Where(s => hand.Players[s].ChosenSlot is null),
        HandPhase.Betting or HandPhase.HitOrStay when hand.ToActSeat is { } s => [s],
        _ => [],
    };

    public override async ValueTask DisposeAsync()
    {
        foreach (var c in Clients) await c.Connection.DisposeAsync();
        await base.DisposeAsync();
    }

    /// <summary>Simula o IP da conexão TCP (o do proxy, quando há proxy) antes de todo o pipeline do <c>Program</c>.</summary>
    private sealed class RemoteIpFilter(IPAddress ip) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress = ip;
                return nextMiddleware(ctx);
            });
            next(app);
        };
    }
}
