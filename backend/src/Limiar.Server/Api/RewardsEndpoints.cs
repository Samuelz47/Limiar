using System.Globalization;
using Limiar.Persistence;
using Limiar.Server.Rewards;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Limiar.Server.Api;

/// <summary>Se as rotas <c>/api/rewards/*</c> existem neste processo (há <c>ConnectionStrings:Limiar</c>).</summary>
public sealed record RewardsState(bool Enabled);

/// <summary>
/// REST de recompensas (03 §3.7): <c>GET /api/rewards/status</c> e <c>POST /api/rewards/daily-login/claim</c>
/// (M4-T5, 02 §3.2). O usuário é o <c>sub</c> do JWT. Sem PostgreSQL (dev/testes em memória) as rotas não existem.
/// </summary>
public static class RewardsEndpoints
{
    public static IServiceCollection AddRewards(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        var cs = configuration.GetConnectionString(PersistenceConnection.Name);
        if (string.IsNullOrWhiteSpace(cs))
        {
            services.AddSingleton(new RewardsState(false));
            return services;
        }
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddSingleton(sp => new PgRewardsStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<DailyLoginService>();
        services.AddSingleton(new RewardsState(true));
        return services;
    }

    public static IEndpointRouteBuilder MapRewardsEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.ServiceProvider.GetRequiredService<RewardsState>().Enabled) return app;

        var g = app.MapGroup("/api/rewards").RequireAuthorization().RequireRateLimiting(ShopEndpoints.UserRateLimitPolicy);

        g.MapGet("/status", async (HttpContext http, DailyLoginService svc, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Unauthorized();
            var s = await svc.GetStatusAsync(user, ct);
            return Results.Ok(new
            {
                dailyLogin = new { claimedToday = s.ClaimedToday, streakDay = s.StreakDay, nextAmount = s.NextAmount },
                // nextAvailableAt (M4-T7, D-063): null = pode abrir sessão agora; senão epoch ms (intervalo ou meia-noite UTC).
                ads = new { usedToday = s.AdsUsedToday, max = s.AdsMax, amount = s.AdsAmount,
                    nextAvailableAt = s.AdsNextAvailableAt?.ToUnixTimeMilliseconds() },
                nextResetUtc = s.NextResetUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                balance = s.Balance,
            });
        });

        g.MapPost("/daily-login/claim", async (HttpContext http, DailyLoginService svc, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Unauthorized();
            var r = await svc.ClaimAsync(user, ct);
            if (r.NoAccount) return Unauthorized();
            return r.Claimed
                ? Results.Ok(new { amount = r.Amount, streakDay = r.StreakDay, balance = r.Balance })
                : Results.Json(new { error = new { code = "ALREADY_CLAIMED", message = "Recompensa de hoje já resgatada." } },
                    statusCode: StatusCodes.Status409Conflict);
        });

        return app;
    }

    private static bool TryUser(HttpContext http, out Guid user) =>
        Guid.TryParse(http.User.FindFirst("sub")?.Value, out user);

    private static IResult Unauthorized() => Results.Json(
        new { error = new { code = "UNAUTHORIZED", message = "Conta não encontrada." } }, statusCode: StatusCodes.Status401Unauthorized);
}

internal static class PersistenceConnection
{
    public const string Name = "Limiar";
}
