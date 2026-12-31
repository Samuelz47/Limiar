using Limiar.Server.Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Auth;

/// <summary>
/// Segunda barreira na validação do JWT (SEC-T16-01, P-25; 03 §3.7):
/// <list type="bullet">
/// <item>Vida: <c>nbf</c> e <c>exp</c> obrigatórios e <c>exp − nbf ≤ 30 dias</c>. Um token assinado à mão com vida de
/// anos é recusado mesmo com a chave certa. O <see cref="TokenValidationParameters.LifetimeValidator"/> substitui a
/// checagem padrão, então a janela <c>[nbf − skew, exp + skew]</c> é refeita aqui.</item>
/// <item>Tester: <c>sub</c> com prefixo <c>tester_</c> (M3-T16) só passa com <c>Auth:TesterTokens:Enabled</c>, e a
/// flag ligada fora de Staging/Development derruba a partida. Se a produção receber o <c>Jwt__Key</c> do staging por
/// engano, os tokens de tester continuam sem valer lá.</item>
/// </list>
/// Barra também o JWT ainda válido de conta suspensa ou excluída (<see cref="AccountGate"/>).
/// Os access tokens do guest (15 min) não são afetados.
/// </summary>
public static class JwtHardening
{
    public const string TesterFlag = "Auth:TesterTokens:Enabled";
    public const string TesterPrefix = "tester_";
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(30);

    /// <summary>Lê a flag e recusa a partida se ela estiver ligada fora de Staging/Development.</summary>
    public static bool ReadTesterFlag(IConfiguration configuration, IHostEnvironment environment)
    {
        var enabled = configuration.GetValue(TesterFlag, false);
        if (enabled && !(environment.IsStaging() || environment.IsDevelopment()))
            throw new InvalidOperationException(
                $"{TesterFlag}=true só é permitido em Staging ou Development (ambiente atual: {environment.EnvironmentName}). "
                + "Desligue a flag: tokens de tester não valem em produção.");
        return enabled;
    }

    public static void Apply(JwtBearerOptions options, bool testerTokensEnabled, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        var p = options.TokenValidationParameters;
        // Alinha Identity.Name ao identificador que o SignalR e o Limiar leem do JWT.
        p.NameClaimType = HubClaims.UserId;
        p.RequireExpirationTime = true;
        p.ValidateLifetime = true;
        p.LifetimeValidator = (notBefore, expires, _, parameters) =>
            IsLifetimeValid(notBefore, expires, time.GetUtcNow().UtcDateTime, parameters.ClockSkew);

        var previous = options.Events?.OnTokenValidated;
        options.Events ??= new JwtBearerEvents();
        options.Events.OnTokenValidated = async ctx =>
        {
            if (previous is not null) await previous(ctx);
            if (!testerTokensEnabled && IsTesterSubject(ctx.Principal?.FindFirst("sub")?.Value))
                ctx.Fail("tester token disabled");
            // 03 §3.8.6 e P-566 (a): conta suspensa, saindo ou excluída; o JWT dela ainda não venceu.
            if (ctx.HttpContext.RequestServices.GetService<AccountGate>()?.IsBlocked(ctx.Principal?.FindFirst("sub")?.Value) == true)
                ctx.Fail("account blocked");
        };
    }

    public static bool IsTesterSubject(string? sub) =>
        sub is not null && sub.StartsWith(TesterPrefix, StringComparison.Ordinal);

    public static bool IsLifetimeValid(DateTime? notBefore, DateTime? expires, DateTime nowUtc, TimeSpan skew)
    {
        if (notBefore is not { } nbf || expires is not { } exp) return false;
        nbf = nbf.ToUniversalTime();
        exp = exp.ToUniversalTime();
        if (exp <= nbf || exp - nbf > MaxLifetime) return false;
        return nowUtc >= nbf - skew && nowUtc < exp + skew;
    }
}
