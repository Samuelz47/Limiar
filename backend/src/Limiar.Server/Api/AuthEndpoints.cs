using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Limiar.Server.Api;

/// <summary>Se as rotas <c>/api/auth/*</c> existem neste processo (há <c>ConnectionStrings:Limiar</c>).</summary>
public sealed record GuestAuthState(bool Enabled);

/// <summary>
/// Auth guest (03 §3.7, 04 A4, D-053): <c>POST /api/auth/guest</c>, <c>POST /api/auth/refresh</c> e
/// <c>POST /api/auth/link/{google|apple}</c> (501). Tudo sob o rate limit <see cref="RateLimitPolicy"/> (10/min/IP).
/// <para>
/// Sem <c>ConnectionStrings:Limiar</c>: em Production a partida falha (o auth guest é o único acesso lá); em
/// Staging/Development as rotas não existem (404) e o acesso continua o token de tester (M3-T16) ou o <c>/dev/token</c>.
/// </para>
/// </summary>
public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";
    public const int MaxBodyBytes = 1024;

    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private static readonly Regex DeviceIdPattern = new("^[\\x21-\\x7E]{8,128}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex AppVersionPattern = new("^[0-9A-Za-z.+-]{1,32}\\z", RegexOptions.CultureInvariant);

    internal sealed record GuestRequest(string DeviceId, string Platform, string AppVersion);

    internal sealed record RefreshRequest(string RefreshToken);

    /// <summary>
    /// Registra o auth guest e o endurecimento do JWT (SEC-T16-01). Chamar depois do <c>AddJwtBearer</c> e do
    /// <c>EconomyConfig</c>. Devolve se as rotas de auth vão existir.
    /// </summary>
    public static bool AddGuestAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        // P-25: vida do JWT ≤ 30 d e tester_ só com a flag (a flag fora de Staging/Development derruba a partida).
        var testerTokens = JwtHardening.ReadTesterFlag(configuration, environment);
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<TimeProvider>((o, time) => JwtHardening.Apply(o, testerTokens, time));

        var section = configuration.GetSection(GuestAuthOptions.Section);
        var options = section.Get<GuestAuthOptions>() ?? new GuestAuthOptions();
        services.Configure<GuestAuthOptions>(section);

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (ctx, ct) => new ValueTask(
                Error(ctx.HttpContext.Response, StatusCodes.Status429TooManyRequests, "RATE_LIMITED", "Muitas tentativas. Tente mais tarde.", ct));
            o.AddPolicy(RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
                GuestAuthService.IpKeys(http.Connection.RemoteIpAddress).Ip,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, options.RequestsPerMinutePerIp),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });

        var connectionString = configuration.GetConnectionString(GuestAuthOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            if (environment.IsProduction())
                throw new InvalidOperationException(
                    $"ConnectionStrings:{GuestAuthOptions.ConnectionStringName} é obrigatória em Production (auth guest, M4-T3). Defina ConnectionStrings__{GuestAuthOptions.ConnectionStringName} no ambiente.");
            services.AddSingleton(new GuestAuthState(false));
            return false;
        }

        options.PepperBytes(); // falha rápida se o pepper faltar/for curto
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(connectionString));
        services.TryAddSingleton<IAuthStore>(sp => new PgAuthStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<GuestAuthService>();
        services.AddSingleton(new GuestAuthState(true));
        return true;
    }

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.ServiceProvider.GetRequiredService<GuestAuthState>().Enabled) return app;

        var auth = app.MapGroup("/api/auth").RequireRateLimiting(RateLimitPolicy)
            .AddEndpointFilter(async (ctx, next) =>
            {
                ctx.HttpContext.Response.Headers.CacheControl = "no-store"; // a resposta carrega tokens
                return await next(ctx);
            });

        auth.MapPost("/guest", async (HttpContext http, GuestAuthService service, CancellationToken ct) =>
        {
            var req = await ReadAsync<GuestRequest>(http, ct);
            if (req is null || !DeviceIdPattern.IsMatch(req.DeviceId) || req.Platform is not ("android" or "ios")
                || !AppVersionPattern.IsMatch(req.AppVersion))
                return InvalidRequest();

            var result = await service.CreateGuestAsync(req.DeviceId, http.Connection.RemoteIpAddress, ct);
            return result.Outcome == AuthOutcome.Ok
                ? Results.Ok(result.Tokens)
                : ErrorResult(StatusCodes.Status429TooManyRequests, "GUEST_LIMIT", "Limite de contas novas nesta rede. Tente amanhã.");
        }).AllowAnonymous();

        auth.MapPost("/refresh", async (HttpContext http, GuestAuthService service, CancellationToken ct) =>
        {
            var req = await ReadAsync<RefreshRequest>(http, ct);
            if (req is null) return InvalidRequest();

            var result = await service.RefreshAsync(req.RefreshToken, ct);
            return result.Outcome switch
            {
                AuthOutcome.Ok => Results.Ok(result.Tokens),
                AuthOutcome.Banned => ErrorResult(StatusCodes.Status403Forbidden, "ACCOUNT_BANNED", "Conta suspensa."),
                _ => ErrorResult(StatusCodes.Status401Unauthorized, "INVALID_REFRESH", "Sessão expirada."),
            };
        }).AllowAnonymous();

        // Account Linking fica reservado (03 §3.7): 501 na v1.0, só para quem já tem conta.
        auth.MapPost("/link/{provider}", (string provider) => provider is "google" or "apple"
                ? ErrorResult(StatusCodes.Status501NotImplemented, "NOT_IMPLEMENTED", "Indisponível nesta versão.")
                : Results.NotFound())
            .RequireAuthorization();

        return app;
    }

    /// <summary>JSON estrito (04 A1, regra 4): campo extra, faltando, nulo ou de tipo errado → <c>null</c> (400).</summary>
    private static async Task<T?> ReadAsync<T>(HttpContext http, CancellationToken ct) where T : class
    {
        if (http.Request.ContentLength is > MaxBodyBytes || !http.Request.HasJsonContentType()) return null;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBodyBytes;
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, StrictJson, ct);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static IResult InvalidRequest() => ErrorResult(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Pedido inválido.");

    private static IResult ErrorResult(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);

    private static Task Error(HttpResponse response, int status, string code, string message, CancellationToken ct)
    {
        response.StatusCode = status;
        return response.WriteAsJsonAsync(new { error = new { code, message } }, ct);
    }
}
