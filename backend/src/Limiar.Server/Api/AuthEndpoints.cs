using System.Text.Json;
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
/// Auth guest (03 §3.7, 04 A4, D-050): <c>POST /api/auth/guest</c> e <c>POST /api/auth/refresh</c>; e a conta salva na loja (03
/// §3.8.3): <c>/api/auth/store/{google|apple}</c>, <c>/api/auth/link/{google|apple}</c> e <c>/api/auth/switch</c>. Tudo sob o rate
/// limit <see cref="RateLimitPolicy"/> (10/min/IP).
/// <para>
/// Sem <c>ConnectionStrings:Limiar</c>: em Production a partida falha (o auth guest é o único acesso lá); em
/// Staging/Development as rotas não existem (404) e o acesso continua o token de tester (M3-T16) ou o <c>/dev/token</c>.
/// </para>
/// </summary>
public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";
    public const int MaxBodyBytes = 1024;

    /// <summary>A prova da Apple não cabe em 1 KB (03 §3.8.3).</summary>
    public const int MaxProofBodyBytes = 4096;

    private static readonly Regex DeviceIdPattern = new("^[\\x21-\\x7E]{8,128}\\z", RegexOptions.CultureInvariant);
    private static readonly Regex AppVersionPattern = new("^[0-9A-Za-z.+-]{1,32}\\z", RegexOptions.CultureInvariant);

    internal sealed record GuestRequest(string DeviceId, string Platform, string AppVersion);

    internal sealed record RefreshRequest(string RefreshToken);

    internal sealed record StoreRequest(string DeviceId, string Platform, string AppVersion, JsonElement Proof);

    internal sealed record LinkRequest(string RefreshToken, JsonElement Proof);

    internal sealed record SwitchRequest(string Ticket, string RefreshToken);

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
        services.AddStoreAccounts(configuration);
        services.AddSingleton(new GuestAuthState(true));
        return true;
    }

    /// <summary>As lojas com configuração (03 §3.8.10). Uma loja sem configuração não tem verificador e a rota dela responde <c>501</c>.</summary>
    private static void AddStoreAccounts(this IServiceCollection services, IConfiguration configuration)
    {
        var google = configuration.GetSection(GoogleGamesOptions.Section).Get<GoogleGamesOptions>() ?? new GoogleGamesOptions();
        google.Validate();
        var apple = configuration.GetSection(AppleGamesOptions.Section).Get<AppleGamesOptions>() ?? new AppleGamesOptions();
        services.TryAddSingleton(sp => new PgAccountStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton(_ => new StoreHttp());
        services.TryAddSingleton(_ => AppleTrust.DigiCert());
        services.AddSingleton(google);
        services.AddSingleton(apple);
        services.AddSingleton<ProofLedger>();
        services.AddSingleton<SwitchTickets>();
        if (google.Configured) services.AddSingleton<IStoreProofVerifier, GooglePlayGamesVerifier>();
        if (apple.Configured) services.AddSingleton<IStoreProofVerifier, GameCenterVerifier>();
        services.AddSingleton<StoreAccountService>();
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
            if (req is null || !IsClient(req.DeviceId, req.AppVersion) || req.Platform is not ("android" or "ios")) return InvalidRequest();

            var result = await service.CreateGuestAsync(req.DeviceId, http.Connection.RemoteIpAddress, ct);
            return result.Outcome == AuthOutcome.Ok
                ? Results.Ok(result.Tokens)
                : GuestLimit();
        }).AllowAnonymous();

        auth.MapPost("/refresh", async (HttpContext http, GuestAuthService service, CancellationToken ct) =>
        {
            var req = await ReadAsync<RefreshRequest>(http, ct);
            if (req is null) return InvalidRequest();

            var result = await service.RefreshAsync(req.RefreshToken, ct);
            return result.Outcome switch
            {
                AuthOutcome.Ok => Results.Ok(result.Tokens),
                AuthOutcome.Banned => Banned(),
                _ => InvalidRefresh(),
            };
        }).AllowAnonymous();

        auth.MapPost("/store/{provider}", async (string provider, HttpContext http, StoreAccountService stores, CancellationToken ct) =>
        {
            if (ProviderRefusal(provider, stores) is { } refused) return refused;
            var req = await ReadAsync<StoreRequest>(http, ct, MaxProofBodyBytes);
            if (req is null || !IsClient(req.DeviceId, req.AppVersion) || req.Platform != (provider == "google" ? "android" : "ios"))
                return InvalidRequest();
            var r = await stores.SignInAsync(provider, req.DeviceId, http.Connection.RemoteIpAddress, req.Proof, ct);
            return r.Tokens is { } t
                ? Results.Ok(new { t.UserId, t.AccessToken, t.AccessExpiresAt, t.RefreshToken, r.Created })
                : StoreError(r.Outcome);
        }).AllowAnonymous();

        auth.MapPost("/link/{provider}", async (string provider, HttpContext http, StoreAccountService stores, CancellationToken ct) =>
        {
            if (ProviderRefusal(provider, stores) is { } refused) return refused;
            if (await ReadAsync<LinkRequest>(http, ct, MaxProofBodyBytes) is not { } req) return InvalidRequest();
            if (!TryUser(http, out var user)) return InvalidRefresh(); // token de tester: não há conta
            var r = await stores.LinkAsync(provider, user, req.RefreshToken, req.Proof, ct);
            if (r.Outcome == StoreOutcome.Ok) return Results.Ok(new { linked = true });
            if (r.Conflict is not { } c) return StoreError(r.Outcome);
            return Results.Json(new
            {
                error = new { code = "LINK_CONFLICT", message = "Este perfil já tem uma conta salva." },
                saved = new { displayName = c.SavedName, balance = c.SavedBalance, createdAt = c.SavedCreatedAt.ToUnixTimeMilliseconds() },
                current = new { displayName = c.CurrentName, balance = c.CurrentBalance, linked = c.CurrentLinked },
                ticket = r.Ticket,
                ticketExpiresAt = r.TicketExpiresAt.ToUnixTimeMilliseconds(),
            }, statusCode: StatusCodes.Status409Conflict);
        }).RequireAuthorization();

        auth.MapPost("/switch", async (HttpContext http, StoreAccountService stores, CancellationToken ct) =>
        {
            if (await ReadAsync<SwitchRequest>(http, ct) is not { } req) return InvalidRequest();
            if (!TryUser(http, out var user)) return InvalidRefresh();
            var r = await stores.SwitchAsync(user, req.Ticket, req.RefreshToken, ct);
            return r.Tokens is { } t ? Results.Ok(t) : StoreError(r.Outcome);
        }).RequireAuthorization();

        return app;
    }

    /// <summary>Outro provedor: <c>404</c>. Loja sem configuração neste servidor: <c>501</c>.</summary>
    private static IResult? ProviderRefusal(string provider, StoreAccountService stores) =>
        provider is not ("google" or "apple") ? Results.NotFound()
        : stores.IsConfigured(provider) ? null
        : ErrorResult(StatusCodes.Status501NotImplemented, "NOT_IMPLEMENTED", "Indisponível nesta versão.");

    private static bool IsClient(string deviceId, string appVersion) => DeviceIdPattern.IsMatch(deviceId) && AppVersionPattern.IsMatch(appVersion);

    internal static bool TryUser(HttpContext http, out Guid user) => Guid.TryParse(http.User.FindFirst("sub")?.Value, out user);

    /// <summary>03 §3.8.9. Prova recusada tem texto único: o motivo vai só para o log, sem dado do jogador.</summary>
    private static IResult StoreError(StoreOutcome outcome) => outcome switch
    {
        StoreOutcome.Malformed => InvalidRequest(),
        StoreOutcome.InvalidRefresh => InvalidRefresh(),
        StoreOutcome.InvalidProof => ErrorResult(StatusCodes.Status401Unauthorized, "INVALID_PROOF", "Não foi possível confirmar o perfil da loja."),
        StoreOutcome.ProofUsed => ErrorResult(StatusCodes.Status401Unauthorized, "PROOF_USED", "Confirme o perfil da loja de novo."),
        StoreOutcome.InvalidTicket => ErrorResult(StatusCodes.Status401Unauthorized, "INVALID_TICKET", "A troca de conta venceu. Tente de novo."),
        StoreOutcome.Unavailable => ErrorResult(StatusCodes.Status503ServiceUnavailable, "PROVIDER_UNAVAILABLE", "A loja não respondeu. Tente mais tarde."),
        StoreOutcome.Banned => Banned(),
        StoreOutcome.Deleting => ErrorResult(StatusCodes.Status409Conflict, "ACCOUNT_DELETING", "A conta está sendo excluída."),
        StoreOutcome.GuestLimit => GuestLimit(),
        StoreOutcome.AlreadyLinked => ErrorResult(StatusCodes.Status409Conflict, "ALREADY_LINKED", "Esta conta já está salva em outro perfil."),
        StoreOutcome.Seated => ErrorResult(StatusCodes.Status409Conflict, "SEATED", "Saia da mesa antes de trocar de conta."),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private static IResult GuestLimit() =>
        ErrorResult(StatusCodes.Status429TooManyRequests, "GUEST_LIMIT", "Limite de contas novas nesta rede. Tente amanhã.");

    private static IResult Banned() => ErrorResult(StatusCodes.Status403Forbidden, "ACCOUNT_BANNED", "Conta suspensa.");

    internal static IResult InvalidRefresh() => ErrorResult(StatusCodes.Status401Unauthorized, "INVALID_REFRESH", "Sessão expirada.");

    /// <summary>JSON estrito (04 A1, regra 4): campo extra, faltando, nulo ou de tipo errado → <c>null</c> (400).</summary>
    internal static async Task<T?> ReadAsync<T>(HttpContext http, CancellationToken ct, int maxBytes = MaxBodyBytes) where T : class
    {
        if (http.Request.ContentLength is { } length && length > maxBytes || !http.Request.HasJsonContentType()) return null;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxBytes;
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, StrictJson.Options, ct);
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return null;
        }
    }

    internal static IResult InvalidRequest() => ErrorResult(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Pedido inválido.");

    internal static IResult ErrorResult(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);

    private static Task Error(HttpResponse response, int status, string code, string message, CancellationToken ct)
    {
        response.StatusCode = status;
        return response.WriteAsJsonAsync(new { error = new { code, message } }, ct);
    }
}
