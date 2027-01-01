using Limiar.Server.Social;
using System.Net;
using System.Text;
using Limiar.Server.Api;
using Limiar.Server.Auth;
using Limiar.Server.Config;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Purchases;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tables;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

// Comandos do PO sobre compras (03 §3.9.9): o mesmo binário, sem subir o servidor.
if (args is [PurchaseCommands.Name, ..]) return await PurchaseCommands.RunAsync(args[1..]);

var builder = WebApplication.CreateBuilder(args);

// /dev/token personifica qualquer usuário: exige a flag explícita E Development (SEC-T12-08). A flag fora de Development derruba a partida.
var devAuthEnabled = builder.Configuration.GetValue("DevAuth:Enabled", false);
if (devAuthEnabled && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException(
        $"DevAuth:Enabled=true só é permitido em Development (ambiente atual: {builder.Environment.EnvironmentName}). Desligue a flag: /dev/token personifica qualquer usuário.");

// Config de jogo: falha rápida no startup se ausente/inválida.
var configDir = builder.Configuration["Limiar:ConfigDir"] ?? Path.Combine(AppContext.BaseDirectory, "config");
builder.Services.AddSingleton(LimiarConfig.Load(configDir));
builder.Services.AddSingleton(sp => sp.GetRequiredService<LimiarConfig>().Economy);

builder.Services.AddSingleton(TimeProvider.System);
Limiar.Server.Push.PushRegistration.AddInvitePush(builder);
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.Section));
var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
var signingKey = jwt.SigningKey(); // falha rápida se a chave faltar/for curta
builder.Services.AddSingleton<ITokenIssuer, DevTokenIssuer>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = signingKey,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddRateLimitRejection(); // o 429 de todas as políticas de rate limit (P-138)
// Auth guest (M4-T3) + vida do JWT ≤ 30 d e tester_ só com Auth:TesterTokens:Enabled (SEC-T16-01).
builder.Services.AddGuestAuth(builder.Configuration, builder.Environment);

// IP remoto atrás do Caddy (exclusão por rede do matchmaking, 03 §4): só o proxy configurado é confiável.
builder.Services.Configure<ForwardedHeadersOptions>(o => ProxyTrust.Configure(o, builder.Configuration));

// ---- Mesas, projeção e conexões (D-023, M2-T6) ----
// Segredo do playerId público opaco (HMAC por mesa, 03 §3.5): falha rápida se ausente/curto, como o JWT.
var playerIdSecret = PlayerDirectorySecret.Read(builder.Configuration);
builder.Services.AddSingleton(new SeatNames(playerIdSecret)); // antes do AddLimiarMatchmaking, que usa TryAdd
builder.Services.AddSingleton<IPlayerDirectory>(sp => new OpaquePlayerDirectory(playerIdSecret, sp.GetRequiredService<SeatNames>()));
builder.Services.AddSingleton<IWalletBalanceReader, RegistryWalletBalanceReader>();
builder.Services.AddSingleton<Projector>();
builder.Services.AddSingleton<SignalRFrameDispatcher>();
builder.Services.AddSingleton<IFrameDispatcher>(sp => sp.GetRequiredService<SignalRFrameDispatcher>());
builder.Services.AddSingleton<ITableEventSink>(sp => new ProjectingEventSink(
    sp.GetRequiredService<Projector>(), sp.GetRequiredService<IFrameDispatcher>(), sp.GetRequiredService<ILogger<ProjectingEventSink>>()));
builder.Services.AddSingleton<IClock>(sp => new SystemClock(sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<SnapshotBuilder>();
builder.Services.AddSingleton<TableSubscriptions>();
builder.Services.AddSingleton<ITableSubscriptions>(sp => sp.GetRequiredService<TableSubscriptions>());
builder.Services.AddSingleton<IMatchmakingListener>(sp => sp.GetRequiredService<TableSubscriptions>());
builder.Services.AddPrivateTables(builder.Configuration, builder.Environment); // S1-T7b: antes de Postgres/Matchmaking, só com a chave ligada
builder.Services.AddLimiarPostgres(builder.Configuration); // M4-T2: carteira/escrow/ledger no PostgreSQL com ConnectionStrings:Limiar
builder.Services.AddLimiarInstanceLock(builder.Configuration); // SEC-M4L-03: uma api por banco; entra antes do crash recovery
builder.Services.AddAccounts(builder.Configuration); // M4-T33: exclusão de conta e limpeza diária; a leitura da partida vem depois das migrações
// Depois do sink e do listener: o AddLimiarMatchmaking usa TryAdd.
var excludeSameNetwork = builder.Configuration.GetValue("Matchmaking:ExcludeSameNetwork", true);
var tableWaitMs = builder.Configuration.GetValue("Matchmaking:TableWaitMs", new MatchmakingOptions().TableWaitMs); // P-08
builder.Services.AddLimiarMatchmaking(o => (o.ExcludeSameNetwork, o.TableWaitMs) = (excludeSameNetwork, tableWaitMs));
builder.Services.AddSingleton<ITableGateway, TableGateway>();
builder.Services.AddLimiarHub(builder.Configuration);
builder.Services.AddUserRateLimit(); builder.Services.AddShop(builder.Configuration); builder.Services.AddRewards(builder.Configuration); // M4-T5: login diário (só com ConnectionStrings:Limiar)
builder.Services.AddAds(builder.Configuration); // M4-T7: Rewarded + SSV (só com ConnectionStrings:Limiar)
builder.Services.AddPurchases(builder.Configuration); // M4-T39: compra de fichas (só com ConnectionStrings:Limiar)
builder.Services.AddSocial(builder.Configuration, configDir, builder.Environment);
builder.Services.AddSecurityJobs(builder.Configuration); // M4-T13: jobs de 04 A5 de hora em hora (só com ConnectionStrings:Limiar)

var app = builder.Build();
if (!app.Environment.IsKnown()) // P-694
    app.Logger.LogWarning(
        "AMBIENTE DESCONHECIDO '{Environment}' em ASPNETCORE_ENVIRONMENT: os nomes são Production, Staging e Development. O perfil de produção do banco " +
        "vale como em Production, salvo Persistence:EnforceProductionProfile=false; corrija o nome", app.Environment.EnvironmentName);

// Sem proxy configurado o middleware NÃO entra: com KnownProxies e KnownNetworks vazios ele confiaria em qualquer um.
if (ProxyTrust.HasTrustedProxies(app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value))
    app.UseForwardedHeaders();
app.UseSocialPrivacy();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapLimiarHub();
app.MapAuthEndpoints();
app.MapRewardsEndpoints(); app.MapShopEndpoints();
app.MapAdsEndpoints();
app.MapPurchaseEndpoints();
app.MapLobbyEndpoints();
app.MapAccountEndpoints();
app.MapSocialEndpoints();
app.MapAdminEndpoints();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Token de dev: só existe em Development COM DevAuth:Enabled (fora disso a rota não é mapeada -> 404).
if (app.Environment.IsDevelopment() && devAuthEnabled)
{
    app.MapPost("/dev/token", (DevTokenRequest? req, ITokenIssuer issuer) =>
    {
        var userId = string.IsNullOrWhiteSpace(req?.UserId) ? Guid.NewGuid().ToString("N") : req.UserId.Trim();
        var name = string.IsNullOrWhiteSpace(req?.DisplayName) ? $"dev-{userId[..Math.Min(6, userId.Length)]}" : req.DisplayName.Trim();
        return Results.Ok(issuer.Issue(userId, name));
    });
}

app.Run();
return 0;

internal sealed record DevTokenRequest(string? UserId, string? DisplayName);

/// <summary>Segredo do <see cref="OpaquePlayerDirectory"/> (<c>PlayerDirectory:Secret</c>). Nunca no código nem em <c>appsettings.json</c>.</summary>
internal static class PlayerDirectorySecret
{
    public const string Key = "PlayerDirectory:Secret";
    public const int MinBytes = 32;

    public static byte[] Read(IConfiguration configuration)
    {
        var bytes = Encoding.UTF8.GetBytes(configuration[Key] ?? "");
        if (bytes.Length < MinBytes)
            throw new InvalidOperationException($"{Key} ausente ou menor que {MinBytes} bytes. Defina PlayerDirectory__Secret no ambiente.");
        return bytes;
    }
}

/// <summary>
/// <c>X-Forwarded-For</c>/<c>X-Forwarded-Proto</c> só do proxy conhecido (Caddy, 03 §1). Os padrões do ASP.NET
/// (loopback) são apagados: sem <c>ForwardedHeaders:KnownProxies</c> (IPs) nem <c>ForwardedHeaders:KnownNetworks</c>
/// (CIDR), nenhum cabeçalho é aceito e o IP remoto é o da conexão TCP. Aceitar qualquer <c>X-Forwarded-For</c>
/// deixaria o cliente escolher o próprio IP e furar a exclusão por rede do matchmaking.
/// <para>
/// Atenção: o <c>ForwardedHeadersMiddleware</c> com as duas listas vazias confia em <b>qualquer</b> remetente; por isso
/// o <c>Program</c> só o registra quando <see cref="HasTrustedProxies"/>.
/// </para>
/// </summary>
internal static class ProxyTrust
{
    public static void Configure(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1; // só o salto do Caddy
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
#pragma warning disable ASPDEPR005 // lista antiga (obsoleta), ainda lida pelo middleware: tem 127.0.0.0/8 por padrão
        options.KnownNetworks.Clear();
#pragma warning restore ASPDEPR005
        foreach (var proxy in configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        foreach (var network in configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }

    public static bool HasTrustedProxies(ForwardedHeadersOptions options)
    {
#pragma warning disable ASPDEPR005 // lista antiga (obsoleta), ainda lida pelo middleware
        return options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0 || options.KnownNetworks.Count > 0;
#pragma warning restore ASPDEPR005
    }
}

public partial class Program;
