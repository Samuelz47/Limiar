using System.Text.Json;
using System.Text.Json.Serialization;
using Limiar.Contracts;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Hubs;

/// <summary>
/// Opções JSON do protocolo do hub: as do contrato (<see cref="ContractJson"/>) + validação estrita de entrada
/// (04 A1, regra 4): propriedade desconhecida → erro (<see cref="JsonUnmappedMemberHandling.Disallow"/>); campo
/// obrigatório ausente, <c>null</c> em campo não anulável e número em string → erro (herdado do contrato);
/// enum só por nome (<c>"raise"</c>), nunca por número.
/// </summary>
public static class HubJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(ContractJson.Options)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        for (var i = options.Converters.Count - 1; i >= 0; i--)
        {
            if (options.Converters[i] is JsonStringEnumConverter) options.Converters.RemoveAt(i);
        }
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>Registro do <see cref="TableHub"/>. A M2-T6 chama <see cref="AddLimiarHub"/> e <see cref="MapLimiarHub"/> no <c>Program</c>.</summary>
public static class HubServiceCollectionExtensions
{
    /// <summary>
    /// Registra SignalR (JSON estrito de <see cref="HubJson"/>, keep-alive 10 s / timeout 30 s de 03 §3.1, mensagem
    /// ≤ 4 KB no <see cref="HubOptions"/> global, sem erros detalhados, <see cref="HubExceptionLogFilter"/>), <see cref="LimiarHubOptions"/> (seção <c>Hub</c>), o cache de idempotência,
    /// <c>Context.UserIdentifier</c> = claim <c>sub</c> e a leitura do JWT de <c>?access_token=</c> na rota do hub.
    /// <b>Não</b> registra <see cref="ITableGateway"/>: quem integra (M2-T6) registra a implementação real.
    /// Registra (com <c>TryAdd</c>) o <see cref="ConnectionRegistry"/> e um <see cref="ITableSubscriptions"/> vazio;
    /// o <c>Program</c> registra antes o <see cref="TableSubscriptions"/> real.
    /// Requer <c>AddAuthentication().AddJwtBearer()</c> (já no <c>Program</c>).
    /// </summary>
    public static IServiceCollection AddLimiarHub(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var optionsBuilder = services.AddOptions<LimiarHubOptions>();
        if (configuration is not null) optionsBuilder.Bind(configuration.GetSection(LimiarHubOptions.Section));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CommandIdempotencyCache>();
        services.TryAddSingleton<HubLimits>();
        services.TryAddSingleton<Auth.AccountGate>();
        services.TryAddSingleton<ConnectionRegistry>();
        services.TryAddSingleton<ITableSubscriptions>(NoTableSubscriptions.Instance);
        services.AddSingleton<IUserIdProvider, SubClaimUserIdProvider>();

        services.AddSignalR(o =>
            {
                o.EnableDetailedErrors = false;
                o.KeepAliveInterval = TimeSpan.FromSeconds(10);
                o.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
                o.MaximumParallelInvocationsPerClient = 1;
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions = HubJson.Options);
        // SEC-H40-03: o protocolo JSON do SignalR sai do registro e volta embrulhado por quem conta o que não chega ao hub.
        services.RemoveAll<IHubProtocol>();
        services.AddSingleton<IHubProtocol>(sp => new NonCommandMessageGuard(
            ActivatorUtilities.CreateInstance<JsonHubProtocol>(sp),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IOptions<LimiarHubOptions>>()));
        // SEC-H40-02: no HubOptions GLOBAL. Um Configure em HubOptions<TableHub> não marca UserHasSetValues, e aí o
        // SignalR ignora o HubOptions<TableHub> inteiro (limite efetivo era o padrão de 32 KB). Só há um hub.
        services.AddOptions<HubOptions>()
            .Configure<IOptions<LimiarHubOptions>>((hub, limiar) => hub.MaximumReceiveMessageSize = limiar.Value.MaximumReceiveMessageSize);
        // SEC-H40-01: erro inesperado do hub vai para Limiar.Server.Hubs (o dispatcher do SignalR fica em Critical no appsettings).
        services.TryAddSingleton<HubExceptionLogFilter>();
        services.Configure<HubOptions>(o => o.AddFilter<HubExceptionLogFilter>());

        // 03 §3.1: o app conecta com ?access_token=<JWT> (WebSocket não manda header no browser/Flutter web).
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
        {
            o.Events ??= new JwtBearerEvents();
            var previous = o.Events.OnMessageReceived;
            o.Events.OnMessageReceived = async ctx =>
            {
                await previous(ctx);
                if (string.IsNullOrEmpty(ctx.Token)
                    && ctx.HttpContext.Request.Path.StartsWithSegments(TableHub.Path)
                    && ctx.Request.Query["access_token"].ToString() is { Length: > 0 } token)
                {
                    ctx.Token = token;
                }
            };
        });

        return services;
    }

    /// <summary>Mapeia o hub em <see cref="TableHub.Path"/> (03 §3.1). Autenticação obrigatória (atributo no hub).</summary>
    public static HubEndpointConventionBuilder MapLimiarHub(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        // 04 A6 item 7: só WebSocket também na API (não depende do Caddy). Sem LongPolling/SSE (token na query em vários requests).
        // 04 A4 (SEC-M4L-04, P-85): a conexão fecha no `exp` do JWT; o app reconecta com um token novo (que exige refresh),
        // então conta banida ou com os refresh revogados não segue jogando pelo WebSocket aberto.
        // P-03 a: conexões por minuto, por usuário e por IP, antes do WebSocket (429).
        var hub = endpoints.MapHub<TableHub>(TableHub.Path, o =>
        {
            o.Transports = HttpTransportType.WebSockets;
            o.CloseOnAuthenticationExpiration = true;
        });
        hub.Add(HubConnectGate.Wrap);
        return hub;
    }

    private sealed class SubClaimUserIdProvider : IUserIdProvider
    {
        public string? GetUserId(HubConnectionContext connection) =>
            connection.User?.FindFirst(HubClaims.UserId)?.Value;
    }
}
