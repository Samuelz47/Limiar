using Limiar.Persistence;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Limiar.Server.Api;

/// <summary>Se as rotas da loja existem neste processo (há <c>ConnectionStrings:Limiar</c>).</summary>
public sealed record ShopState(bool Enabled);

public sealed record PurchaseRequest(string? Sku, string? IdempotencyKey);

public sealed record EquipRequest(string? Type, string? Sku);

/// <summary>
/// REST da loja (03 §3.7, M4-T9, 02 §4): <c>GET /api/shop/catalog</c>, <c>POST /api/shop/purchase</c> e
/// <c>POST /api/cosmetics/equip</c>. Preço, posse e saldo são do servidor; o cliente só envia o sku e a chave. Sem
/// PostgreSQL (dev/testes em memória) as rotas não existem.
/// </summary>
public static class ShopEndpoints
{
    public const string UserRateLimitPolicy = "user-api";

    /// <summary>04 A4: rewards, shop e cosméticos, 30/min por usuário (sub do JWT). Sempre registrada: Program.cs.</summary>
    public static IServiceCollection AddUserRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(o => o.AddPolicy(UserRateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.User.FindFirst("sub")?.Value ?? "",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = AdsEndpoints.RequestsPerMinutePerUser,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            })));

    public static IServiceCollection AddShop(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        var cs = configuration.GetConnectionString(PersistenceConnection.Name);
        if (string.IsNullOrWhiteSpace(cs))
        {
            services.AddSingleton(new ShopState(false));
            return services;
        }
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddSingleton(sp => new PgShopStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton(new ShopState(true));
        return services;
    }

    public static IEndpointRouteBuilder MapShopEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.ServiceProvider.GetRequiredService<ShopState>().Enabled) return app;

        app.MapGet("/api/shop/catalog", async (HttpContext http, PgShopStore shop, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
            if (await shop.GetCatalogAsync(user, ct) is not { } items) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
            return Results.Ok(items.Select(i => new { sku = i.Sku, type = i.Type, name = i.Name, rarity = i.Rarity, price = i.Price, owned = i.Owned }));
        }).RequireAuthorization().RequireRateLimiting(UserRateLimitPolicy);

        app.MapPost("/api/shop/purchase", async (HttpContext http, PurchaseRequest? req, PgShopStore shop, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
            if (req is not { Sku: { Length: > 0 and <= 40 } sku } || !Guid.TryParse(req.IdempotencyKey, out var key))
                return Error(400, "INVALID_REQUEST", "Informe sku e idempotencyKey (uuid).");
            var r = await shop.PurchaseAsync(user, sku, key, ct);
            return r.Status switch
            {
                PurchaseStatus.Purchased => Results.Ok(new { balance = r.Balance }),
                PurchaseStatus.AlreadyOwned => Error(409, "ALREADY_OWNED", "Você já tem este item."),
                PurchaseStatus.InsufficientBalance => Error(402, "INSUFFICIENT_BALANCE", "Saldo insuficiente."),
                PurchaseStatus.UnknownItem => Error(404, "UNKNOWN_ITEM", "Item inexistente."),
                PurchaseStatus.KeyConflict => Error(409, "IDEMPOTENCY_CONFLICT", "Chave já usada para outro item."),
                _ => Error(401, "UNAUTHORIZED", "Conta não encontrada."),
            };
        }).RequireAuthorization().RequireRateLimiting(UserRateLimitPolicy);

        app.MapPost("/api/cosmetics/equip", async (HttpContext http, EquipRequest? req, PgShopStore shop, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
            if (req is not { Type: { Length: > 0 } type, Sku: { Length: > 0 and <= 40 } sku })
                return Error(400, "INVALID_REQUEST", "Informe type e sku.");
            return await shop.EquipAsync(user, type, sku, ct) switch
            {
                EquipStatus.Equipped => Results.NoContent(),
                EquipStatus.NotOwned => Error(403, "NOT_OWNED", "Você não tem este item."),
                EquipStatus.UnknownItem => Error(404, "UNKNOWN_ITEM", "Item inexistente."),
                EquipStatus.WrongType => Error(400, "INVALID_TYPE", "O tipo não corresponde ao item."),
                EquipStatus.NoAccount => Error(401, "UNAUTHORIZED", "Conta não encontrada."),
                _ => Error(503, "EQUIP_UNAVAILABLE", "Não foi possível equipar agora."),
            };
        }).RequireAuthorization().RequireRateLimiting(UserRateLimitPolicy);

        return app;
    }

    private static bool TryUser(HttpContext http, out Guid user) =>
        Guid.TryParse(http.User.FindFirst("sub")?.Value, out user);

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);
}
