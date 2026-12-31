using Limiar.Persistence;
using Limiar.Server.Wallet;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Net.Http.Headers;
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
public static partial class ShopEndpoints
{
    public const string UserRateLimitPolicy = "user-api";

    /// <summary>
    /// 04 A4, por usuário (sub do JWT): rewards, shop e cosméticos, 30/min; lobby
    /// (<see cref="LobbyEndpoints.RateLimitPolicy"/>) no próprio balde. Sempre registradas: Program.cs.
    /// </summary>
    public static IServiceCollection AddUserRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.AddPolicy(UserRateLimitPolicy, http => PerUser(http, AdsEndpoints.RequestsPerMinutePerUser));
            o.AddPolicy(LobbyEndpoints.RateLimitPolicy, http => PerUser(http, LobbyEndpoints.RequestsPerMinutePerUser));
        });

    private static RateLimitPartition<string> PerUser(HttpContext http, int permitsPerMinute) =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.User.FindFirst("sub")?.Value ?? "",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });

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

        app.MapPost("/api/shop/purchase", async (HttpContext http, PurchaseRequest? req, PgShopStore shop, PgWalletService wallet, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
            if (req is not { Sku: { } sku } || !IsSku(sku) || !Guid.TryParse(req.IdempotencyKey, out var key))
                return Error(400, "INVALID_REQUEST", "Informe sku e idempotencyKey (uuid).");
            var start = wallet.BeginBalanceChange();
            var r = await shop.PurchaseAsync(user, sku, key, ct);
            // Já gravada: o saldo que a mesa mostra acompanha a compra (SEC-M4L2-05).
            if (r.Status == PurchaseStatus.Purchased) wallet.NotifyBalance(user, r.Balance, start);
            return r.Status switch
            {
                PurchaseStatus.Purchased => Results.Ok(new { balance = r.Balance }),
                PurchaseStatus.AlreadyOwned => Error(409, "ALREADY_OWNED", "Você já tem este item."),
                PurchaseStatus.InsufficientBalance => Error(402, "INSUFFICIENT_BALANCE", "Saldo insuficiente."),
                PurchaseStatus.UnknownItem => Error(404, "UNKNOWN_ITEM", "Item inexistente."),
                PurchaseStatus.KeyConflict => Error(409, "IDEMPOTENCY_CONFLICT", "Chave já usada para outro item."),
                _ => Error(401, "UNAUTHORIZED", "Conta não encontrada."),
            };
        }).RequireAuthorization().RequireRateLimiting(UserRateLimitPolicy).RequireUtf8Charset();

        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Limiar.Server.Shop");
        app.MapPost("/api/cosmetics/equip", async (HttpContext http, EquipRequest? req, PgShopStore shop, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
            if (req is not { Type: { Length: > 0 } type, Sku: { } sku } || !IsSku(sku))
                return Error(400, "INVALID_REQUEST", "Informe type e sku.");
            var status = await shop.EquipAsync(user, type, sku, ct);
            if (status == EquipStatus.Unavailable) LogEquipUnavailable(log); // 04 SEC-R141-02: erro de configuração
            return status switch
            {
                EquipStatus.Equipped => Results.NoContent(),
                EquipStatus.NotOwned => Error(403, "NOT_OWNED", "Você não tem este item."),
                EquipStatus.UnknownItem => Error(404, "UNKNOWN_ITEM", "Item inexistente."),
                EquipStatus.WrongType => Error(400, "INVALID_TYPE", "O tipo não corresponde ao item."),
                EquipStatus.NoAccount => Error(401, "UNAUTHORIZED", "Conta não encontrada."),
                _ => Error(503, "EQUIP_UNAVAILABLE", "Não foi possível equipar agora."),
            };
        }).RequireAuthorization().RequireRateLimiting(UserRateLimitPolicy).RequireUtf8Charset();

        return app;
    }

    /// <summary>
    /// <c>415</c> para todo <c>charset</c> que não seja <c>utf-8</c> (SEC-R146-01): sem isto o ASP.NET responde <c>500</c> e
    /// grava o texto do cliente no log. Envolve o delegate final do endpoint: roda depois da autenticação e do rate limit e
    /// antes de o corpo ser lido (um filtro de endpoint roda depois). Nada é logado.
    /// </summary>
    internal static RouteHandlerBuilder RequireUtf8Charset(this RouteHandlerBuilder route)
    {
        route.Finally(endpoint =>
        {
            var next = endpoint.RequestDelegate!;
            endpoint.RequestDelegate = http =>
            {
                if (TryAcceptCharset(http.Request)) return next(http);
                http.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType; // sem corpo, como o 415 do ASP.NET
                return Task.CompletedTask;
            };
        });
        return route;
    }

    /// <summary>
    /// Aceita quando todos os <c>charset</c> do <c>Content-Type</c> são <c>utf-8</c>, ou não há nenhum. Tira as aspas de
    /// <c>"utf-8"</c>, que o ASP.NET não tira (daria <c>500</c>). Cabeçalho que não se deixa ler segue adiante: o ASP.NET
    /// já o recusa sem tocar no corpo.
    /// </summary>
    private static bool TryAcceptCharset(HttpRequest request)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var media)) return true;
        var quoted = false;
        foreach (var p in media.Parameters.Where(p => p.Name.Equals("charset", StringComparison.OrdinalIgnoreCase)))
        {
            var value = HeaderUtilities.RemoveQuotes(p.Value);
            if (!value.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return false;
            if (value.Length == p.Value.Length) continue;
            p.Value = value;
            quoted = true;
        }
        if (quoted) request.ContentType = media.ToString();
        return true;
    }

    /// <summary>
    /// <c>[a-z0-9_]{1,40}</c>, a string inteira (03 §3.7, SEC-R141-01). Caractere a caractere: em regex, <c>$</c> aceitaria
    /// um <c>\n</c> no fim.
    /// </summary>
    internal static bool IsSku(string sku) =>
        sku.Length is > 0 and <= 40 && sku.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    // Sem userId, type ou sku: nada do jogador nem texto do cliente vai para o log.
    [LoggerMessage(EventId = 4501, EventName = "ShopEquipUnavailable", Level = LogLevel.Error,
        Message = "Equipar respondeu 503 EQUIP_UNAVAILABLE: o equipado padrão não pôde ser criado; confira os itens grátis padrão no catálogo")]
    private static partial void LogEquipUnavailable(ILogger logger);

    private static bool TryUser(HttpContext http, out Guid user) =>
        Guid.TryParse(http.User.FindFirst("sub")?.Value, out user);

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);
}
