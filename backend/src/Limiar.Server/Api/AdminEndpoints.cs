using System.Net;
using System.Net.Sockets;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;

namespace Limiar.Server.Api;

/// <summary>
/// <c>/admin/*</c> (03 §9; 04 A6): só da rede interna. Origem externa recebe 404 (a rota "não existe" para quem
/// está fora). Sem autenticação por JWT: a barreira é a rede (o Caddy não publica <c>/admin</c>).
/// </summary>
public static class AdminEndpoints
{
    public const string DrainCode = "DRAINING";
    public const string DrainMessage = "Atualização em 5 min.";

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").AddEndpointFilter(async (ctx, next) =>
            IsInternal(ctx.HttpContext.Connection.RemoteIpAddress) ? await next(ctx) : Results.NotFound());

        // Deploy sem perder fichas: sem novos assentos, mesas encerram no próximo HandCleanup (cash-out de todos).
        admin.MapPost("/drain", async (Matchmaker matchmaker, ConnectionRegistry connections) =>
        {
            var tables = await matchmaker.DrainAsync();
            var notified = connections.BroadcastNotice(DrainCode, DrainMessage);
            return Results.Ok(new { draining = true, tables, notified });
        });
        return app;
    }

    /// <summary>Loopback, IPv4 privado (10/8, 172.16/12, 192.168/16, 169.254/16) ou IPv6 local (ULA, link-local). Desconhecido = externo.</summary>
    public static bool IsInternal(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
}
