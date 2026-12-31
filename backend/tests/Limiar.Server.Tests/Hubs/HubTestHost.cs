using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Tests.Hubs;

/// <summary>
/// Host em memória só com o hub (D-023: o <c>Program</c> é da M2-T6): JWT igual ao do <c>Program</c>,
/// <see cref="HubServiceCollectionExtensions.AddLimiarHub"/>, gateway fake, relógio manual e logs capturados.
/// Os clientes são <see cref="HubConnection"/> reais por WebSocket sobre o <see cref="TestServer"/>.
/// </summary>
internal sealed class HubTestHost : IAsyncDisposable
{
    public const string JwtKey = "hub-test-key-hub-test-key-hub-test-key-0001";

    private readonly WebApplication _app;
    private readonly List<HubConnection> _connections = [];

    private HubTestHost(WebApplication app, FakeTableGateway gateway, ManualTimeProvider time, CapturingLoggerProvider logs)
    {
        _app = app;
        Gateway = gateway;
        Time = time;
        Logs = logs;
    }

    public FakeTableGateway Gateway { get; }
    public ManualTimeProvider Time { get; }
    public CapturingLoggerProvider Logs { get; }
    public TestServer Server => _app.GetTestServer();
    public IServiceProvider Services => _app.Services;

    public static async Task<HubTestHost> StartAsync(Action<LimiarHubOptions>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        var logs = new CapturingLoggerProvider();
        builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Debug);
        // O appsettings do servidor filtra em Information; a captura vê tudo (inclusive os Debug do hub).
        builder.Logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Debug);

        var time = new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        var gateway = new FakeTableGateway();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.AddSingleton<ITableGateway>(gateway);
        builder.Services.Configure<JwtOptions>(o => o.Key = JwtKey);
        builder.Services.AddSingleton<ITokenIssuer, DevTokenIssuer>();

        var jwt = new JwtOptions { Key = JwtKey };
        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = jwt.SigningKey(),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    // O relógio manual do host fica parado: o token é validado pelo relógio real.
                    ClockSkew = TimeSpan.FromMinutes(5),
                };
                JwtHardening.Apply(o, testerTokensEnabled: false, TimeProvider.System);
            });
        builder.Services.AddAuthorization();
        builder.Services.AddLimiarHub(builder.Configuration);
        if (configure is not null) builder.Services.Configure(configure);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapLimiarHub();
        await app.StartAsync();
        return new HubTestHost(app, gateway, time, logs);
    }

    public string Token(string userId) =>
        new DevTokenIssuer(Options.Create(new JwtOptions { Key = JwtKey }), TimeProvider.System)
            .Issue(userId, $"dev-{userId}").AccessToken;

    /// <summary>Cria (sem iniciar) uma conexão WebSocket com <c>?access_token=…&amp;pv=…</c>, como o app (03 §3.1).</summary>
    public HubConnection Build(string userId, int pv = 1, Action<HubConnection>? handlers = null, string? token = null)
    {
        var url = new Uri(Server.BaseAddress, $"{TableHub.Path}?access_token={token ?? Token(userId)}&pv={pv}");
        var connection = new HubConnectionBuilder()
            .WithUrl(url, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketFactory = async (ctx, ct) => await Server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct);
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options) // como o app: enums por nome
            .Build();
        handlers?.Invoke(connection);
        _connections.Add(connection);
        return connection;
    }

    public async Task<HubConnection> ConnectAsync(string userId, int pv = 1)
    {
        var connection = Build(userId, pv);
        await connection.StartAsync();
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _connections) await c.DisposeAsync();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>Relógio parado; só anda com <see cref="Advance"/>. Timers usam o relógio real (não usados pelo hub).</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

internal sealed record LogEntry(string Category, LogLevel Level, EventId EventId, string Message);

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

    public void Dispose() { }

    private sealed class Logger(string category, ConcurrentQueue<LogEntry> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue(new LogEntry(category, logLevel, eventId, formatter(state, exception)));
    }
}
