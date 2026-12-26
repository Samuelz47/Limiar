namespace Limiar.Server.Api;

/// <summary>
/// A resposta <c>429 RATE_LIMITED</c> do REST (04 A4), a mesma para todas as políticas e num lugar só (P-138). Cada área só
/// registra a própria política com <c>AddPolicy</c>, sem <c>OnRejected</c>: ele trocaria a resposta de todas.
/// </summary>
public static class RateLimitRejection
{
    public static IServiceCollection AddRateLimitRejection(this IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (ctx, ct) => new ValueTask(ctx.HttpContext.Response.WriteAsJsonAsync(
                new { error = new { code = "RATE_LIMITED", message = "Muitas tentativas. Tente mais tarde." } }, ct));
        });
}
