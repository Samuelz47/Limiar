using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;

namespace Limiar.Server.Api;

/// <summary>
/// REST do lobby (03 §3.7, M4-T11): <c>GET /api/rooms</c>, <c>/api/me</c> e <c>/api/wallet</c>. Só leitura: a carteira
/// é lida pelo <see cref="IWalletService"/> (nunca escreve no ledger) e tudo é do usuário do JWT (<c>sub</c>).
/// Funciona com a carteira em memória (dev) e com o PostgreSQL.
/// </summary>
public static class LobbyEndpoints
{
    public const string RateLimitPolicy = "lobby-api";

    /// <summary>
    /// Por usuário, somando as três rotas (04 A4, SEC-M4L2-08, SEC-R141-03). O app faz 3 pedidos a cada volta ao lobby e
    /// mais 1 ao abrir a loja: 120 são 30 idas e voltas à loja em um minuto, uma a cada 2 s.
    /// </summary>
    public const int RequestsPerMinutePerUser = 120;

    public static IEndpointRouteBuilder MapLobbyEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var g = app.MapGroup("/api").RequireAuthorization().RequireRateLimiting(RateLimitPolicy);

        // playersOnline = assentos ocupados do tier (humanos + bots): 04 A2.1 não deixa revelar quem é bot.
        g.MapGet("/rooms", (EconomyConfig economy, TableRegistry tables) =>
            Results.Ok(economy.Rooms.Select(r => new
            {
                tier = r.Tier, ante = r.Ante, minBuyIn = r.MinBuyIn, maxBuyIn = r.MaxBuyIn,
                playersOnline = tables.CountSeated(r.Tier),
            })));

        g.MapGet("/me", async (HttpContext http, TableRegistry tables, CancellationToken ct) =>
        {
            if (UserId(http) is not { } user) return Unauthorized();
            // Sem PostgreSQL (dev em memória) não há loja; sub que não é uuid (tester_, /dev/token) não tem conta.
            var shop = http.RequestServices.GetService<PgShopStore>();
            var equipped = shop is not null && Guid.TryParse(user, out var account)
                ? await shop.GetEquippedAsync(account, ct)
                : new Dictionary<string, string>();
            var accounts = http.RequestServices.GetService<PgAccountStore>();
            var info = accounts is not null && Guid.TryParse(user, out account) ? await accounts.GetInfoAsync(account, ct) : null;
            var me = new Dictionary<string, object?>
            {
                ["userId"] = user,
                ["displayName"] = http.User.FindFirst("name")?.Value ?? "",
                ["equipped"] = equipped,
                ["seatedTableId"] = tables.TryGetSeat(user, out var seat) ? seat.TableId : null,
                ["links"] = new { google = info?.Google ?? false, apple = info?.Apple ?? false },
                ["deletion"] = info?.DeletionScheduledFor is { } due ? new { source = "web", scheduledFor = due.ToUnixTimeMilliseconds() } : null,
            };
            if (http.RequestServices.GetService<PgSocialStore>() is { } social)
            {
                var nick = Guid.TryParse(user, out account) ? await social.GetNicknameAsync(account, ct) : null;
                if (info != null && nick == null) return Unauthorized();
                me["nickname"] = nick?.Nickname;
                me["nicknameNextChangeAt"] = nick?.NextChangeAt;
            }
            return Results.Ok(me);
        });

        g.MapGet("/wallet", async (HttpContext http, IWalletService wallet, IEscrowStore escrow, CancellationToken ct) =>
        {
            if (UserId(http) is not { } user) return Unauthorized();
            var balance = await wallet.GetBalanceAsync(user, ct);
            var inPlay = (await escrow.FindByUserAsync(user, ct))?.Stack ?? 0;
            // Dívida de fichas (03 §3.9.2); 0 sem PostgreSQL ou sem conta.
            var purchases = http.RequestServices.GetService<PgPurchaseStore>();
            var chipDebt = purchases is not null && Guid.TryParse(user, out var account) ? await purchases.GetDebtAsync(account, ct) : 0;
            return Results.Ok(new { balance, inPlay, chipDebt });
        });

        return app;
    }

    private static string? UserId(HttpContext http) =>
        http.User.FindFirst("sub")?.Value is { Length: > 0 } s ? s : null;

    private static IResult Unauthorized() => Results.Json(
        new { error = new { code = "UNAUTHORIZED", message = "Conta não encontrada." } }, statusCode: StatusCodes.Status401Unauthorized);
}
