using System.Net;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;

namespace Limiar.Server.Api;

/// <summary>
/// <c>/admin/*</c> (03 §7; 04 A6): só de dentro do próprio container (loopback). Qualquer outra origem recebe 404 (a rota "não existe" para
/// quem está fora). Sem autenticação por JWT: a barreira é a origem, e a borda também não publica <c>/admin</c>.
/// </summary>
public static class AdminEndpoints
{
    public const string DrainCode = "DRAINING";
    public const string DrainMessage = "Atualização em 5 min.";

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").AddEndpointFilter(async (ctx, next) =>
            IsLocal(ctx.HttpContext.Connection.RemoteIpAddress) ? await next(ctx) : Results.NotFound());

        // Deploy sem perder fichas: sem novos assentos, mesas encerram no próximo HandCleanup (cash-out de todos).
        admin.MapPost("/drain", async (Matchmaker matchmaker, ConnectionRegistry connections) =>
        {
            var tables = await matchmaker.DrainAsync();
            var notified = connections.BroadcastNotice(DrainCode, DrainMessage);
            return Results.Ok(new { draining = true, tables, notified });
        });

        // Contadores da reação à INV-02 fora do processo (04 A7.4, P-150): só números, nenhum dado de jogador.
        admin.MapGet("/integrity", (Matchmaker matchmaker, TableRegistry tables) => Results.Ok(IntegritySnapshot.Read(matchmaker, tables)));

        // Parada e retomada das partidas privadas (03 §3.12.7, C11): só loopback, sem tocar mesas públicas.
        admin.MapPost("/private-tables/stop", async (IPrivateTables privateTables) =>
        {
            var tables = await privateTables.StopAsync();
            return Results.Ok(new { stopped = true, tables });
        });
        admin.MapPost("/private-tables/resume", (IPrivateTables privateTables) =>
        {
            privateTables.Resume();
            return Results.Ok(new { stopped = false });
        });
        return app;
    }

    /// <summary>
    /// Só loopback (<c>127.0.0.1</c>, <c>::1</c>, também mapeado em IPv6; P-690). Nem a rede do Docker entra: um container vizinho na rede da
    /// borda não drena o servidor. Desconhecido = externo.
    /// </summary>
    public static bool IsLocal(IPAddress? ip) =>
        ip is not null && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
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
    long LongHeldSeats,
    int PrivateTables = 0,
    bool PrivateTablesStopped = false)
{
    public static IntegritySnapshot Read(Matchmaker m, TableRegistry tables) => new(
        tables.Tables.Sum(t => t.Actor.ConservationViolations),
        m.LedgerViolations, m.CashOutRefusals, m.SuspendedTables, m.CashOutReplays,
        m.UncertainRebuys, m.UncertainBuyIns, m.QuarantinedSeats, m.RetainedSeats, m.IsDraining,
        m.ConservationViolations, m.StartedAtMs, m.LongHeldSeats,
        m.Status.Tables, m.Status.Stopped);
}
