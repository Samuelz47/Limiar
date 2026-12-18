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
    public static IEndpointRouteBuilder MapLobbyEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var g = app.MapGroup("/api").RequireAuthorization();

        // playersOnline = assentos ocupados do tier (humanos + bots): 04 A2.1 não deixa revelar quem é bot.
        g.MapGet("/rooms", (EconomyConfig economy, TableRegistry tables) =>
            Results.Ok(economy.Rooms.Select(r => new
            {
                tier = r.Tier, ante = r.Ante, minBuyIn = r.MinBuyIn, maxBuyIn = r.MaxBuyIn,
                playersOnline = tables.CountSeated(r.Tier),
            })));

        g.MapGet("/me", (HttpContext http, TableRegistry tables) =>
        {
            if (UserId(http) is not { } user) return Unauthorized();
            return Results.Ok(new
            {
                userId = user,
                displayName = http.User.FindFirst("name")?.Value ?? "",
                equipped = new { }, // cosméticos equipados: M4-T9/T10 (P-110)
                seatedTableId = tables.TryGetSeat(user, out var seat) ? seat.TableId : null,
            });
        });

        g.MapGet("/wallet", async (HttpContext http, IWalletService wallet, IEscrowStore escrow, CancellationToken ct) =>
        {
            if (UserId(http) is not { } user) return Unauthorized();
            var balance = await wallet.GetBalanceAsync(user, ct);
            var inPlay = (await escrow.FindByUserAsync(user, ct))?.Stack ?? 0;
            return Results.Ok(new { balance, inPlay });
        });

        return app;
    }

    private static string? UserId(HttpContext http) =>
        http.User.FindFirst("sub")?.Value is { Length: > 0 } s ? s : null;

    private static IResult Unauthorized() => Results.Json(
        new { error = new { code = "UNAUTHORIZED", message = "Conta não encontrada." } }, statusCode: StatusCodes.Status401Unauthorized);
}
