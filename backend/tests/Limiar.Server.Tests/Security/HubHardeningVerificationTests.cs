using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Limiar.Server.Tests.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do PR #40 (<c>fix/hub-hardening</c>, P-02): provas extras de SEC-T12-04 e SEC-T12-07 além dos
/// testes do próprio PR, e a evidência da decisão sobre <c>IHubFilter</c> para erro de binding do JSON
/// (<c>docs/reviews/fix-hub-hardening-security-review.md</c>, SEC-H40-01..03).
/// </summary>
public sealed class HubHardeningVerificationTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // ------------------------------------------------------------------ SEC-T12-04

    /// <summary>
    /// O teste do PR cobre só <c>LeaveTable</c>. Aqui: payload nulo em <b>todos</b> os 9 métodos do hub. Com o relógio
    /// parado, só 10 chegam à validação; o resto é <c>RATE_LIMITED</c> e o 3º excesso fecha a conexão. Nenhuma
    /// categoria de log (inclusive as do ASP.NET/SignalR) grava em Information+ além do único 4102.
    /// </summary>
    [Fact]
    public async Task SEC_T12_04_null_payload_on_every_hub_method_consumes_the_rate_limit()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", handlers: h => h.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; });
        await c.StartAsync();
        var logsBefore = host.Logs.Entries.Count;

        string[] methods =
        [
            "JoinMatchmaking", "CancelMatchmaking", "LeaveTable", "Rebuy", "ChooseReveal", "PlaceBet", "HitOrStay",
        ];
        var invalid = new List<string>();
        var limited = 0;
        var dropped = 0;
        for (var i = 0; i < 90; i++)
        {
            var m = i % 9;
            try
            {
                if (m < 7)
                {
                    var ack = await c.InvokeAsync<CommandAck>(methods[m], (object?)null);
                    Assert.Equal(ErrorCodes.RateLimited, ack.Error?.Code);
                }
                else if (m == 7)
                {
                    var ack = await c.InvokeAsync<CommandAck<JsonElement?>>("Resync", (object?)null);
                    Assert.Equal(ErrorCodes.RateLimited, ack.Error?.Code);
                }
                else
                {
                    var ack = await c.InvokeAsync<CommandAck<JsonElement?>>("SyncClock", (object?)null);
                    Assert.Equal(ErrorCodes.RateLimited, ack.Error?.Code);
                }
                limited++;
            }
            catch (HubException) { invalid.Add(m < 7 ? methods[m] : m == 7 ? "Resync" : "SyncClock"); }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { dropped++; }
        }

        // Os 10 tokens do segundo foram para os 9 métodos + o 1º de novo: todos passaram pelo Guard antes da validação.
        Assert.Equal(10, invalid.Count);
        Assert.Equal(9, invalid.Distinct().Count());
        Assert.InRange(limited, 2, 3);
        await closed.Task.WaitAsync(Wait);
        Assert.Equal(HubConnectionState.Disconnected, c.State);
        Assert.Equal(90 - invalid.Count - limited, dropped);
        Assert.Equal(0, host.Gateway.EffectCalls);

        var logs = host.Logs.Entries.Skip(logsBefore).ToList();
        // Categoria do hub: 4105 só em Debug; em Information+ só o único 4102 (parte do SEC-T12-04 fechada).
        var hubLoud = logs.Where(e => e.Category == typeof(TableHub).FullName && e.Level >= LogLevel.Information).ToList();
        Assert.Equal(HubLog.RateLimitDisconnectId.Id, Assert.Single(hubLoud).EventId.Id);
        // SEC-H40-01: o SignalR continua emitindo 1 Error por HubException na própria categoria (limitado pelo Guard,
        // ≤ 10/s por conexão). Este host captura tudo em Debug; em produção o appsettings põe a categoria em Critical
        // (SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above, com a config real).
        var dispatcherErrors = logs.Where(e => e.Category == DispatcherCategory && e.Level == LogLevel.Error).ToList();
        Assert.Equal(invalid.Count, dispatcherErrors.Count);
        Assert.All(dispatcherErrors, e => Assert.Equal("FailedInvokingHubMethod", e.EventId.Name));
    }

    /// <summary>
    /// SEC-H40-01 (P-14): comando inválido não gera linha em Warning+ em <b>nenhuma</b> categoria, com a configuração
    /// de log de produção. Usa o <c>Program</c> e o <c>appsettings.json</c> reais (ambiente Production) e um provedor
    /// de captura <b>sem</b> regra própria, então ele recebe só o que os filtros de produção deixam passar. O
    /// <c>HubTestHost</c> não serve aqui: ele força Debug para o provedor de captura e ignora a configuração.
    /// Cobre <c>commandId</c> vazio, payload nulo, <c>tableId</c> vazio e os dois métodos sem <c>commandId</c>.
    /// </summary>
    [Fact]
    public async Task SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above()
    {
        await using var app = ProductionLoggingApp.Create();
        var c = await app.ConnectAsync("u1");
        var logsBefore = app.Logs.Entries.Count;

        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.Empty, "tbl_A")));
        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>("PlaceBet", (object?)null));
        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), " ")));
        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck<JsonElement?>>("Resync", (object?)null));
        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck<JsonElement?>>("SyncClock", (object?)null));

        Assert.Equal(HubConnectionState.Connected, c.State);
        Assert.DoesNotContain(app.Logs.Entries.Skip(logsBefore), e => e.Level >= LogLevel.Warning);
        // SEC-H40-04: o mesmo filtro de produção segura o "Request starting …?access_token=" do Hosting em Warning.
        Assert.DoesNotContain(app.Logs.Entries, e => e.Message.Contains("access_token", StringComparison.Ordinal));
    }

    /// <summary>
    /// SEC-H40-01, o outro lado: silenciar a categoria do dispatcher não pode esconder erro <b>real</b>. Uma exceção
    /// que não é <see cref="HubException"/> (aqui, o gateway quebrado) sai 1 vez em Error (4107) na categoria do
    /// <see cref="HubExceptionLogFilter"/>, com a exceção, sem o payload do cliente; o cliente recebe o erro
    /// genérico do SignalR. Uma <see cref="HubException"/> (comando inválido) não passa pelo 4107.
    /// </summary>
    [Fact]
    public async Task SEC_H40_01_unexpected_hub_error_is_logged_once_in_the_Limiar_category()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        host.Gateway.NextResult = () => throw new InvalidOperationException("gateway quebrado");
        var c = await host.ConnectAsync("u1");
        const string marker = "marcador-do-cliente";

        var ex = await Assert.ThrowsAsync<HubException>(() =>
            c.InvokeAsync<CommandAck>("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), marker, 200)));
        Assert.DoesNotContain("gateway quebrado", ex.Message); // 04 A2.3: erro genérico
        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>("PlaceBet", (object?)null));

        var unexpected = Assert.Single(host.Logs.Entries, e => e.EventId.Id == 4107);
        Assert.Equal(typeof(HubExceptionLogFilter).FullName, unexpected.Category);
        Assert.Equal(LogLevel.Error, unexpected.Level);
        Assert.Contains("JoinMatchmaking", unexpected.Message);
        Assert.Contains(nameof(InvalidOperationException), unexpected.Message);
        Assert.DoesNotContain(marker, unexpected.Message);
        Assert.DoesNotContain(host.Logs.Entries, e => e.EventId.Id == 4108);
    }

    /// <summary>
    /// SEC-H40-01, ganchos de ciclo de vida: o filtro grava 1 Error (4108) na categoria <c>Limiar.*</c> e deixa a exceção
    /// seguir. Ela não passa pela categoria silenciada: o <c>HubConnectionHandler</c> do SignalR grava a própria linha
    /// (<c>ErrorDispatchingHubEvent</c>), então em produção saem 2 (SEC-H46-01). <see cref="HubException"/>
    /// no <c>OnConnectedAsync</c> é recusa esperada: sem log.
    /// </summary>
    [Fact]
    public async Task SEC_H40_01_lifetime_hook_errors_are_logged_once_and_rethrown()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        var filter = new HubExceptionLogFilter(factory.CreateLogger<HubExceptionLogFilter>());
        var context = new HubLifetimeContext(new FakeCallerContext("c1", "u1"), new ServiceCollection().BuildServiceProvider(), null!);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            filter.OnConnectedAsync(context, _ => throw new InvalidOperationException("x")));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            filter.OnDisconnectedAsync(context, null, (_, _) => throw new TimeoutException("y")));
        await Assert.ThrowsAsync<HubException>(() =>
            filter.OnConnectedAsync(context, _ => throw new HubException("Não autenticado.")));

        Assert.Collection(logs.Entries,
            e => Assert.Equal((4108, LogLevel.Error, true), (e.EventId.Id, e.Level, e.Message.Contains("OnConnectedAsync"))),
            e => Assert.Equal((4108, LogLevel.Error, true), (e.EventId.Id, e.Level, e.Message.Contains("OnDisconnectedAsync"))));
    }

    /// <summary>
    /// SEC-H40-02 (P-14; pré-existente desde a M2-T5): o limite de 4 KB por mensagem (<c>LimiarHubOptions</c>, 03
    /// changelog M2-T5) ia para <c>HubOptions&lt;TableHub&gt;</c> sem <c>UserHasSetValues</c>, e o
    /// <c>HubConnectionHandler</c> usava o global (32 KB). Agora vai no global: 8 KB fecham a conexão sem chegar ao hub.
    /// </summary>
    [Fact]
    public async Task SEC_H40_02_message_above_4_KB_closes_the_connection()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", handlers: h => h.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; });
        await c.StartAsync();

        try { await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), new string('x', 8000))); }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { }

        await closed.Task.WaitAsync(Wait);
        Assert.DoesNotContain(host.Logs.Entries, e => e.EventId.Id == HubLog.TableMismatchId.Id); // não chegou ao hub
    }

    /// <summary>SEC-H40-02, a borda: uma mensagem pouco abaixo de 4 KB ainda é aceita e chega ao hub.</summary>
    [Fact]
    public async Task SEC_H40_02_message_just_below_4_KB_is_accepted()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        var ack = await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), new string('x', 3500)));

        Assert.Equal(ErrorCodes.NotSeated, ack.Error?.Code); // chegou ao hub: mesa errada
        Assert.Equal(HubConnectionState.Connected, c.State);
        Assert.Single(host.Logs.Entries, e => e.EventId.Id == HubLog.TableMismatchId.Id);
    }

    /// <summary>
    /// A opção que o SignalR usa: o <see cref="HubOptions"/> global com 4096 e o <see cref="HubExceptionLogFilter"/>,
    /// e nada configurado no <c>HubOptions&lt;TableHub&gt;</c> (que, sem <c>UserHasSetValues</c>, é ignorado).
    /// </summary>
    [Fact]
    public async Task SEC_H40_02_limit_and_filter_live_in_the_global_hub_options()
    {
        await using var host = await HubTestHost.StartAsync(o => o.MaximumReceiveMessageSize = 2048);
        var global = host.Services.GetRequiredService<IOptions<HubOptions>>().Value;
        var hub = host.Services.GetRequiredService<IOptions<HubOptions<TableHub>>>().Value;
        Assert.Equal(2048, global.MaximumReceiveMessageSize); // vem do LimiarHubOptions (seção Hub)
        Assert.Null(hub.MaximumReceiveMessageSize);
        // SEC-H46-03: o filtro também está no global. O SignalR guarda o tipo num HubFilterFactory interno.
        var filters = (System.Collections.IEnumerable?)typeof(HubOptions)
            .GetProperty("HubFilters", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(global);
        Assert.Contains(filters!.Cast<object>(), f => f is HubExceptionLogFilter
            || f.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Any(x => typeof(HubExceptionLogFilter).Equals(x.GetValue(f))));
        Assert.Equal(4096, new LimiarHubOptions().MaximumReceiveMessageSize); // o padrão de 03 (changelog M2-T5)
    }

    private const string DispatcherCategory = "Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher";

    /// <summary>
    /// O teste do PR cobre <c>LeaveTable</c> com 3 KB. Aqui: o outro caminho do 4101 (<c>Resync</c>) com um
    /// <c>tableId</c> <b>curto</b> mas com CR/LF (injeção de linha forjada), e as bordas de <see cref="HubLog.ClientValue"/>.
    /// </summary>
    [Fact]
    public async Task SEC_T12_04_short_tableId_with_control_chars_is_hashed_in_the_Resync_security_log()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1", "tbl_A");
        var c = await host.ConnectAsync("u1");
        const string forged = "tbl_A\r\nwarn: Segurança: u2 logou";

        var ack = await c.InvokeAsync<CommandAck<JsonElement?>>("Resync", new ResyncCommand(forged));
        Assert.Equal(ErrorCodes.NotSeated, ack.Error!.Code);

        var log = Assert.Single(host.Logs.Entries, e => e.EventId.Id == HubLog.TableMismatchId.Id);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.DoesNotContain("\r", log.Message);
        Assert.DoesNotContain("\n", log.Message);
        Assert.DoesNotContain("u2 logou", log.Message);
        Assert.Contains(HubLog.ClientValue(forged), log.Message);
        Assert.Contains("tbl_A", log.Message); // a mesa real do assento continua legível

        var max = new string('a', HubLog.MaxClientValueLength);
        Assert.Equal(max, HubLog.ClientValue(max));
        Assert.StartsWith("sha256:", HubLog.ClientValue(max + "a"));
        Assert.EndsWith($"(len={HubLog.MaxClientValueLength + 1})", HubLog.ClientValue(max + "a"));
        Assert.StartsWith("sha256:", HubLog.ClientValue("tbl_á")); // não-ASCII
        Assert.StartsWith("sha256:", HubLog.ClientValue("{UserId}")); // placeholder de template
        Assert.Equal("(null)", HubLog.ClientValue(null));
        Assert.Matches("^sha256:[0-9a-f]{16}\\(len=\\d+\\)$", HubLog.ClientValue(new string('x', 4000)));
    }

    // ------------------------------------------------------------------ SEC-T12-07

    /// <summary>
    /// Caminho de produção (<see cref="ConnectionRegistry.Register(HubCallerContext)"/> → <c>ForHub</c>): o prazo duro
    /// usa o <see cref="TimeProvider"/> do registro e aborta a conexão velha com o envio travado (TCP sem ACK) em 5 s,
    /// sem depender do keep-alive do SignalR (30 s).
    /// </summary>
    [Fact]
    public async Task SEC_T12_07_production_wiring_aborts_a_stuck_replaced_connection_after_5_s()
    {
        var time = new TimerTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        var hub = new StuckHubContext();
        var registry = new ConnectionRegistry(hub, time, NullLogger<ConnectionRegistry>.Instance);
        var oldCtx = new FakeCallerContext("c-old", "u1");
        var old = registry.Register(oldCtx);
        Assert.True(old.TryEnqueue(JsonSerializer.SerializeToElement(new { type = "X", stateVersion = 1 })));
        await hub.FirstSend.Task.WaitAsync(Wait); // envio travado

        registry.Register(new FakeCallerContext("c-new", "u1"));

        Assert.True(old.IsReplaced);
        Assert.False(registry.IsCurrent("u1", "c-old"));
        Assert.True(registry.IsCurrent("u1", "c-new"));
        time.Advance(TimeSpan.FromMilliseconds(4999));
        Assert.Equal(0, oldCtx.Aborts);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, oldCtx.Aborts);
        Assert.Equal(0, time.ActiveTimers);
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(1, oldCtx.Aborts);
    }

    /// <summary>Substituída depois de estourar a fila: <c>IsReplaced</c> vale, aborta uma vez só e não arma timer.</summary>
    [Fact]
    public async Task SEC_T12_07_replace_after_overflow_is_marked_replaced_aborts_once_and_arms_no_timer()
    {
        var time = new TimerTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborts = 0;
        var c = new ClientConnection("c1", "u1", _ => gate.Task, () => Interlocked.Increment(ref aborts),
            NullLogger.Instance, capacity: 1, time: time);
        var envelope = JsonSerializer.SerializeToElement(new { type = "X", stateVersion = 1 });
        var n = 0;
        while (c.TryEnqueue(envelope)) Assert.True(++n < 10);
        Assert.Equal(1, aborts);

        c.Replace(envelope);

        Assert.True(c.IsReplaced);
        Assert.Equal(0, time.ActiveTimers);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, aborts);
        gate.SetResult();
        await c.Completion.WaitAsync(Wait);
        Assert.Equal(1, aborts);
    }

    // ------------------------------------------------------------------ IHubFilter × erro de binding (SEC-H40-03)

    /// <summary>
    /// Payload que falha no binding do SignalR (campo extra, tipo errado, enum numérico, método inexistente):
    /// <list type="bullet">
    /// <item>não chega ao método do hub nem a um <see cref="IHubFilter"/> registrado — um filtro <b>não</b> resolveria;</item>
    /// <item>não consome o rate limit de comandos (os 10 tokens ficam intactos), mas conta na camada de protocolo
    /// (<see cref="NonCommandMessageGuard"/>, D-136): 30 por minuto, e a 31ª fecha a conexão;</item>
    /// <item>não toca o gateway e não grava log em Information+ (só Debug do SignalR); fechar a conexão não
    /// grava nada em Warning+;</item>
    /// <item>o erro devolvido é genérico (sem nome de campo nem detalhe do JSON, 04 A2.3).</item>
    /// </list>
    /// </summary>
    [Fact]
    public async Task SEC_H40_03_binding_failures_never_reach_the_hub_and_too_many_in_a_minute_close_the_connection()
    {
        var filter = new CountingFilter();
        await using var host = await FilteredHost.StartAsync(filter);
        host.Gateway.Seat("u1");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = await host.ConnectAsync("u1");
        c.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        var logsBefore = host.Logs.Entries.Count;

        object[] payloads =
        [
            new { commandId = Guid.NewGuid(), tableId = "tbl_A", seat = 3 }, // campo extra (04 A1 regra 4/5)
            new { commandId = "não-é-guid", tableId = "tbl_A" }, // tipo errado
            new { commandId = Guid.NewGuid(), tableId = 42 }, // número no lugar de string
        ];
        var messages = new HashSet<string>();
        for (var i = 0; i < 24; i++) // com os pings do cliente, ainda abaixo de 30
        {
            var ex = await Assert.ThrowsAsync<HubException>(() =>
                c.InvokeAsync<CommandAck>(i % 4 == 3 ? "MetodoQueNaoExiste" : "LeaveTable", payloads[i % 3]));
            messages.Add(ex.Message);
        }
        // Enum por número (PlaceBet.action = 4): mesma via.
        await Assert.ThrowsAsync<HubException>(() => c.InvokeAsync<CommandAck>("PlaceBet",
            new { commandId = Guid.NewGuid(), tableId = "tbl_A", handId = Guid.NewGuid(), turnId = 1, action = 4, amount = 10 }));

        Assert.Equal(HubConnectionState.Connected, c.State);
        Assert.Equal(0, filter.Invocations);
        Assert.Equal(0, host.Gateway.EffectCalls);
        Assert.All(messages, m =>
        {
            Assert.DoesNotContain("seat", m, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("commandId", m, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Json", m, StringComparison.OrdinalIgnoreCase);
        });
        Assert.DoesNotContain(host.Logs.Entries.Skip(logsBefore), e => e.Level >= LogLevel.Information);

        // O limitador não foi tocado: ainda há 10 comandos no mesmo segundo (relógio parado), e o 11º é recusado.
        for (var i = 0; i < 10; i++)
        {
            var ok = await c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(0));
            Assert.True(ok.Ok);
        }
        var limited = await c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(0));
        Assert.Equal(ErrorCodes.RateLimited, limited.Error?.Code);
        Assert.Equal(11, filter.Invocations); // o filtro só vê o que passou do binding

        // Passou de 30 na mesma janela: a conexão fecha, sem ack e sem log do volume do cliente.
        var logsBeforeExcess = host.Logs.Entries.Count;
        for (var i = 0; i < 6 && !closed.Task.IsCompleted; i++)
            await Assert.ThrowsAnyAsync<Exception>(() => c.InvokeAsync<CommandAck>("MetodoQueNaoExiste", payloads[0]));
        await closed.Task.WaitAsync(Wait);
        Assert.Equal(0, host.Gateway.EffectCalls);
        Assert.DoesNotContain(host.Logs.Entries.Skip(logsBeforeExcess), e => e.Level >= LogLevel.Warning);
    }

    // ------------------------------------------------------------------ apoio

    private sealed class CountingFilter : IHubFilter
    {
        private int _invocations;
        public int Invocations => Volatile.Read(ref _invocations);

        public ValueTask<object?> InvokeMethodAsync(
            HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
        {
            Interlocked.Increment(ref _invocations);
            return next(invocationContext);
        }
    }

    /// <summary>Igual ao <see cref="HubTestHost"/>, com um <see cref="IHubFilter"/> no <see cref="TableHub"/>.</summary>
    private sealed class FilteredHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly List<HubConnection> _connections = [];

        private FilteredHost(WebApplication app, FakeTableGateway gateway, CapturingLoggerProvider logs)
        {
            _app = app;
            Gateway = gateway;
            Logs = logs;
        }

        public FakeTableGateway Gateway { get; }
        public CapturingLoggerProvider Logs { get; }

        public static async Task<FilteredHost> StartAsync(IHubFilter filter)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            var logs = new CapturingLoggerProvider();
            builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Debug);
            builder.Logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Debug);

            var gateway = new FakeTableGateway();
            builder.Services.AddSingleton<TimeProvider>(new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000)));
            builder.Services.AddSingleton<ITableGateway>(gateway);
            var jwt = new JwtOptions { Key = HubTestHost.JwtKey };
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
                        ClockSkew = TimeSpan.FromMinutes(5),
                    };
                });
            builder.Services.AddAuthorization();
            builder.Services.AddLimiarHub(builder.Configuration);
            // Filtro global, como o HubExceptionLogFilter do AddLimiarHub (o HubOptions<TableHub> sem UserHasSetValues é ignorado).
            builder.Services.Configure<HubOptions>(o => o.AddFilter(filter));

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapLimiarHub();
            await app.StartAsync();
            return new FilteredHost(app, gateway, logs);
        }

        public async Task<HubConnection> ConnectAsync(string userId)
        {
            var server = _app.GetTestServer();
            var token = new DevTokenIssuer(Options.Create(new JwtOptions { Key = HubTestHost.JwtKey }), TimeProvider.System)
                .Issue(userId, $"dev-{userId}").AccessToken;
            var url = new Uri(server.BaseAddress, $"{TableHub.Path}?access_token={token}&pv=1");
            var connection = new HubConnectionBuilder()
                .WithUrl(url, o =>
                {
                    o.Transports = HttpTransportType.WebSockets;
                    o.SkipNegotiation = true;
                    o.WebSocketFactory = async (ctx, ct) => await server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct);
                })
                .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options)
                .Build();
            _connections.Add(connection);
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

    /// <summary>
    /// O <c>Program</c> real em Production, com o <c>appsettings.json</c> do servidor e um provedor de captura sujeito
    /// às regras de log dele (sem regra própria). Conexão por WebSocket com <c>?access_token=…&amp;pv=1</c>.
    /// </summary>
    private sealed class ProductionLoggingApp : IAsyncDisposable
    {
        private const string JwtKey = "prod-log-test-key-prod-log-test-key-0001";
        private readonly WebApplicationFactory<Program> _factory;
        private readonly List<HubConnection> _connections = [];

        private ProductionLoggingApp(WebApplicationFactory<Program> factory, CapturingLoggerProvider logs)
        {
            _factory = factory;
            Logs = logs;
        }

        public CapturingLoggerProvider Logs { get; }

        public static ProductionLoggingApp Create()
        {
            var logs = new CapturingLoggerProvider();
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Production");
                b.UseSetting("Jwt:Key", JwtKey);
                b.UseSetting("PlayerDirectory:Secret", "prod-log-test-player-directory-secret-0001");
                // M4-T3: Production exige o banco do auth guest (o pool só conecta no 1º uso) e o pepper.
                b.UseSetting("ConnectionStrings:Limiar", "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused");
                b.UseSetting("Persistence:RecoverEscrowOnStartup", "false"); // banco fictício: sem crash recovery (M4-T2)
                b.UseSetting("Persistence:EnforceProductionProfile", "false"); // nem perfil de produção (P-97), que conectaria
                b.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
                b.ConfigureLogging(l => l.AddProvider(logs));
            });
            return new ProductionLoggingApp(factory, logs);
        }

        public async Task<HubConnection> ConnectAsync(string userId)
        {
            var server = _factory.Server;
            var token = new DevTokenIssuer(Options.Create(new JwtOptions { Key = JwtKey }), TimeProvider.System)
                .Issue(userId, $"dev-{userId}").AccessToken;
            var url = new Uri(server.BaseAddress, $"{TableHub.Path}?access_token={token}&pv=1");
            var connection = new HubConnectionBuilder()
                .WithUrl(url, o =>
                {
                    o.Transports = HttpTransportType.WebSockets;
                    o.SkipNegotiation = true;
                    o.WebSocketFactory = async (ctx, ct) => await server.CreateWebSocketClient().ConnectAsync(ctx.Uri, ct);
                })
                .AddJsonProtocol(o => o.PayloadSerializerOptions = ContractJson.Options)
                .Build();
            _connections.Add(connection);
            await connection.StartAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var c in _connections) await c.DisposeAsync();
            await _factory.DisposeAsync();
        }
    }

    /// <summary><see cref="HubCallerContext"/> mínimo: id, usuário e contagem de <c>Abort</c>.</summary>
    private sealed class FakeCallerContext(string connectionId, string userId) : HubCallerContext
    {
        private int _aborts;
        public int Aborts => Volatile.Read(ref _aborts);

        public override string ConnectionId { get; } = connectionId;
        public override string? UserIdentifier { get; } = userId;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Interlocked.Increment(ref _aborts);
    }

    /// <summary>Hub cujo envio nunca termina (socket sem ACK).</summary>
    private sealed class StuckHubContext : IHubContext<TableHub>
    {
        public TaskCompletionSource FirstSend { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IHubClients Clients => new StuckClients(FirstSend);
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class StuckClients(TaskCompletionSource firstSend) : IHubClients
    {
        public IClientProxy Client(string connectionId) => new Proxy(firstSend);
        public IClientProxy All => throw new NotSupportedException();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
        public IClientProxy Group(string groupName) => throw new NotSupportedException();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
        public IClientProxy User(string userId) => throw new NotSupportedException();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();

        private sealed class Proxy(TaskCompletionSource firstSend) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                firstSend.TrySetResult();
                return new TaskCompletionSource().Task; // nunca termina
            }
        }
    }
}
