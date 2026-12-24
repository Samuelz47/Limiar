using System.Net;
using System.Net.Sockets;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;

namespace Limiar.Server.Api;

/// <summary>
/// <c>/admin/*</c> (03 §7; 04 A6): só da rede interna. Origem externa recebe 404 (a rota "não existe" para quem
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

        // Contadores da reação à INV-02 fora do processo (04 A7.4, P-150): só números, nenhum dado de jogador.
        admin.MapGet("/integrity", (Matchmaker matchmaker, TableRegistry tables) => Results.Ok(IntegritySnapshot.Read(matchmaker, tables)));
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

/// <summary>
/// Resposta de <c>GET /admin/integrity</c> (03 §7; 04 A7.4): os contadores da reação à INV-02, lidos sem lock
/// (<c>Volatile</c>). Só números (sem mesa, usuário, carta ou token). "Sempre 0": diferente de 0 é bug crítico e já saiu
/// como 4401/4402 no log; os outros são observação. Os contadores acumulam desde o boot do processo
/// (<see cref="BootedAtMs"/>).
/// </summary>
/// <param name="ConservationViolationsActiveTables">
/// Gatilho 1: soma de <c>TableActor.ConservationViolations</c> das mesas ainda ativas. Uma mesa suspensa some quando o
/// último assento sai, então este número cai junto; é observação. O total desde o boot é <see cref="ConservationViolations"/>.
/// </param>
/// <param name="ConservationViolations">Gatilho 1 acumulado desde o boot no Matchmaker (sempre 0; não cai quando a mesa fecha; P-192).</param>
/// <param name="BootedAtMs">
/// Quando o processo da api subiu (epoch ms UTC, relógio do servidor; o nascimento do Matchmaker). Muda a cada reinício: o
/// monitor zera a base dos contadores quando ela muda (SEC-R127-01, P-204).
/// </param>
/// <param name="LongHeldSeats">
/// Assentos que passaram 5 min em quarentena ou retidos, desde o boot (SEC-M4L2-07). O monitor alerta quando sobe.
/// </param>
public sealed record IntegritySnapshot(
    long ConservationViolationsActiveTables,
    long LedgerViolations,
    long CashOutRefusals,
    long SuspendedTables,
    long CashOutReplays,
    long UncertainRebuys,
    long UncertainBuyIns,
    int QuarantinedSeats,
    int RetainedSeats,
    bool Draining,
    long ConservationViolations,
    long BootedAtMs,
    long LongHeldSeats)
{
    public static IntegritySnapshot Read(Matchmaker m, TableRegistry tables) => new(
        tables.Tables.Sum(t => t.Actor.ConservationViolations),
        m.LedgerViolations, m.CashOutRefusals, m.SuspendedTables, m.CashOutReplays,
        m.UncertainRebuys, m.UncertainBuyIns, m.QuarantinedSeats, m.RetainedSeats, m.IsDraining,
        m.ConservationViolations, m.StartedAtMs, m.LongHeldSeats);
}
