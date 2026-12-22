using System.Globalization;
using System.Security.Claims;
using Limiar.Contracts;
using Limiar.Server.Matchmaking;

namespace Limiar.Server.Hubs;

/// <summary>
/// Limite de conexões por minuto, por usuário e por IP (P-03 a, SEC-T12-03), na rota do hub: depois da autenticação e
/// <b>antes</b> do WebSocket. Recusa: HTTP <c>429</c> com <c>RATE_LIMITED</c>; nada chega ao hub, à mesa nem ao snapshot.
/// <para>
/// Tem de ser antes do handshake: o app zera o backoff quando a conexão abre, então abrir e derrubar no
/// <c>OnConnectedAsync</c> o faria reconectar em laço, sem espera. O <c>429</c> é falha de conexão para ele, e o backoff de
/// <c>03</c> §3.1 (0, 1, 2, 5, 10 s) segue crescendo.
/// </para>
/// O usuário vem antes do IP: quem estourou o próprio limite não gasta o do IP, que outros jogadores compartilham. O IP é o
/// <c>RemoteIpAddress</c> já resolvido pelo <c>ForwardedHeaders</c>; nenhum cabeçalho é lido aqui. O <c>negotiate</c> (o app
/// não usa) tem baldes próprios, com os mesmos números, para não valer por duas conexões.
/// </summary>
internal static class HubConnectGate
{
    public static void Wrap(EndpointBuilder endpoint)
    {
        if (endpoint.RequestDelegate is not { } next) return;
        endpoint.RequestDelegate = context => InvokeAsync(context, next);
    }

    private static Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var negotiate = context.Request.Path.Value?.EndsWith("/negotiate", StringComparison.OrdinalIgnoreCase) == true;
        // Abrir o WebSocket é GET (HTTP/1.1) ou CONNECT (HTTP/2). O POST da rota só fala com uma conexão que já existe.
        var opens = negotiate || HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsConnect(context.Request.Method);
        if (!opens || context.User.FindFirstValue(HubClaims.UserId) is not { Length: > 0 } userId)
            return next(context); // sem identidade: o [Authorize] do hub já respondeu 401

        var limits = context.RequestServices.GetRequiredService<HubLimits>();
        var prefix = negotiate ? "n|" : "c|";
        var scope = "usuário";
        var verdict = limits.ConnectsPerUser.TryAcquire(prefix + userId);
        if (verdict.Allowed && NetworkPrefix.HostOf(context.Connection.RemoteIpAddress) is { } host)
        {
            scope = "IP";
            verdict = limits.ConnectsPerIp.TryAcquire(prefix + host);
        }
        return verdict.Allowed ? next(context) : RefuseAsync(context, userId, scope, verdict);
    }

    private static Task RefuseAsync(HttpContext context, string userId, string scope, RateVerdict verdict)
    {
        if (verdict.ShouldLog)
            HubLog.ConnectRateLimited(context.RequestServices.GetRequiredService<ILogger<TableHub>>(), userId, scope);
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter =
            Math.Max(1, (long)Math.Ceiling(verdict.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return context.Response.WriteAsJsonAsync(
            new { error = HubAcks.Error(ErrorCodes.RateLimited) }, ContractJson.Options, context.RequestAborted);
    }
}
