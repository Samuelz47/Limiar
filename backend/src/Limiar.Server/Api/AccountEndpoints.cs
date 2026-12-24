using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Persistence;

namespace Limiar.Server.Api;

/// <summary>
/// Excluir a conta (03 §3.8.6, M4-T33): <c>POST /api/me/delete</c> e <c>POST /api/me/delete/cancel</c>, só com
/// <c>ConnectionStrings:Limiar</c>. O refresh no corpo prova que é a sessão viva, e não só um access copiado da URL do WebSocket.
/// </summary>
public static class AccountEndpoints
{
    public const string Confirmation = "EXCLUIR";

    /// <summary>Por quanto tempo a conta excluída ainda pode estar nas nossas cópias de segurança (03 §3.8.6).</summary>
    public static readonly TimeSpan BackupRetention = TimeSpan.FromDays(30);

    internal sealed record DeleteRequest(string RefreshToken, string Confirm);

    /// <summary>
    /// Serviços da exclusão e da limpeza. Depois do <c>AddLimiarPostgres</c>: a leitura das contas bloqueadas na partida precisa do
    /// esquema já migrado. Sem o crash recovery (só nos testes com banco fictício) nada roda, como a trava de instância.
    /// </summary>
    public static IServiceCollection AddAccounts(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(PersistenceOptions.ConnectionStringName))) return services;

        var retention = configuration.GetSection(AccountRetentionOptions.Section).Get<AccountRetentionOptions>() ?? new AccountRetentionOptions();
        retention.Validate();
        services.AddSingleton(retention);
        services.AddSingleton<AccountGateService>();
        services.AddSingleton<AccountDeletionService>();
        services.AddSingleton<AccountRetentionService>();
        var persistence = configuration.GetSection(PersistenceOptions.Section).Get<PersistenceOptions>() ?? new PersistenceOptions();
        if (!persistence.RecoverEscrowOnStartup) return services;
        services.AddHostedService(sp => sp.GetRequiredService<AccountGateService>());
        services.AddHostedService(sp => sp.GetRequiredService<AccountDeletionService>());
        services.AddHostedService(sp => sp.GetRequiredService<AccountRetentionService>());
        return services;
    }

    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.ServiceProvider.GetRequiredService<GuestAuthState>().Enabled) return app;
        var g = app.MapGroup("/api/me/delete").RequireAuthorization().RequireRateLimiting(ShopEndpoints.UserRateLimitPolicy);

        g.MapPost("", async (HttpContext http, AccountDeletionService deletions, TimeProvider time, CancellationToken ct) =>
        {
            if (await AuthEndpoints.ReadAsync<DeleteRequest>(http, ct) is not { Confirm: Confirmation } req) return AuthEndpoints.InvalidRequest();
            if (!AuthEndpoints.TryUser(http, out var user) || GuestAuthService.HashOf(req.RefreshToken) is not { } key
                || await deletions.RequestAsync(user, key, ct) is not { } done) return AuthEndpoints.InvalidRefresh();
            return done
                ? Results.Ok(new { status = "deleted", backupUntil = (long?)(time.GetUtcNow() + BackupRetention).ToUnixTimeMilliseconds() })
                : Results.Json(new { status = "deleting", backupUntil = (long?)null }, statusCode: StatusCodes.Status202Accepted);
        });

        g.MapPost("/cancel", async (HttpContext http, PgAccountStore accounts, CancellationToken ct) =>
            AuthEndpoints.TryUser(http, out var user) && await accounts.CancelDeletionAsync(user, ct)
                ? Results.Ok(new { status = "active" })
                : AuthEndpoints.ErrorResult(StatusCodes.Status409Conflict, "NOTHING_SCHEDULED", "Não há exclusão a cancelar."));

        return app;
    }
}
