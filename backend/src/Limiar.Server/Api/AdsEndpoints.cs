using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Limiar.Persistence;
using Limiar.Server.Ads;
using Limiar.Server.Config;
using Limiar.Server.Matchmaking;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Limiar.Server.Api;

/// <summary>
/// Configuração do AdMob (<c>Ads:AdMob</c>). Nada aqui é segredo: as chaves do SSV são públicas. Os blocos aceitos
/// (<c>AdUnitIds</c>) são lidos pela <see cref="AdUnitAllowlist"/>, que falha fechada.
/// </summary>
public sealed class AdMobOptions
{
    public const string Section = "Ads:AdMob";

    /// <summary>De onde vêm as chaves públicas do SSV (padrão: o endereço do Google).</summary>
    public string KeysUrl { get; set; } = GoogleAdMobKeySource.DefaultUrl;
}

/// <summary>Se as rotas <c>/api/ads/*</c> existem neste processo (há <c>ConnectionStrings:Limiar</c>).</summary>
public sealed record AdsState(bool Enabled);

/// <summary>
/// Rewarded Ads (03 §3.7, 02 §3.3–3.4, M4-T7): <c>POST /api/ads/session</c> (JWT; 30/min por usuário) e
/// <c>GET /api/ads/admob/ssv</c> (anônimo, chamado pelo Google). O SSV verifica a assinatura ECDSA <b>antes</b> de qualquer
/// acesso ao banco (04 A4); assinatura inválida → <c>400</c> (não é o Google), chaves indisponíveis → <c>503</c> (o Google
/// repete), assinatura válida → sempre <c>200</c>, com recusas logadas. O valor creditado é o do <c>economy.json</c>; o
/// <c>reward_amount</c> do AdMob é ignorado. Sem PostgreSQL as rotas não existem.
/// </summary>
public static partial class AdsEndpoints
{
    public const string RateLimitPolicy = "ads-user";
    public const int RequestsPerMinutePerUser = 30;
    public static readonly TimeSpan NonceTtl = TimeSpan.FromMinutes(30);

    public static IServiceCollection AddAds(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var cs = configuration.GetConnectionString(PersistenceConnection.Name);
        if (string.IsNullOrWhiteSpace(cs))
        {
            services.AddSingleton(new AdsState(false));
            return services;
        }

        var options = configuration.GetSection(AdMobOptions.Section).Get<AdMobOptions>() ?? new AdMobOptions();
        services.AddSingleton(options);
        services.AddSingleton(sp => AdUnitAllowlist.From(configuration, sp.GetRequiredService<IHostEnvironment>()));
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddSingleton(sp => new PgAdsStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IAdMobKeySource>(_ => new GoogleAdMobKeySource(GoogleAdMobKeySource.CreateClient(), new Uri(options.KeysUrl)));
        services.AddSingleton<AdMobKeyCache>();
        services.AddSingleton<SsvVerifier>();
        services.AddSingleton(new AdsState(true));

        // 04 A4: rewards e shop 30/min por usuário (o sub do JWT; o RateLimiter roda depois da autenticação).
        services.AddRateLimiter(o => o.AddPolicy(RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.User.FindFirst("sub")?.Value ?? "",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = RequestsPerMinutePerUser,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            })));
        return services;
    }

    public static IEndpointRouteBuilder MapAdsEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.ServiceProvider.GetRequiredService<AdsState>().Enabled) return app;
        var adUnits = app.ServiceProvider.GetRequiredService<AdUnitAllowlist>();
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AdsEndpoints));
        if (!adUnits.Restricted) AdsLog.AdUnitsNotConfigured(log);
        else if (!adUnits.Configured) AdsLog.AdUnitsMissing(log);
        if (adUnits.Invalid > 0) AdsLog.AdUnitsInvalid(log, adUnits.Invalid, adUnits.Count);

        app.MapPost("/api/ads/session", CreateSessionAsync).RequireAuthorization().RequireRateLimiting(RateLimitPolicy);
        app.MapGet("/api/ads/admob/ssv", SsvAsync).AllowAnonymous();
        return app;
    }

    public static AdLimits Limits(EconomyConfig economy)
    {
        ArgumentNullException.ThrowIfNull(economy);
        return new AdLimits(economy.Ads.MaxPerDay, economy.Ads.RewardAmount, TimeSpan.FromSeconds(economy.Ads.MinIntervalSeconds), NonceTtl);
    }

    /// <summary>Teto da espera pelo Matchmaker na devolução do escrow órfão (P-417); passou dele, a resposta é a de sentado.</summary>
    private static readonly TimeSpan OrphanWait = TimeSpan.FromSeconds(10);

    private static async Task<IResult> CreateSessionAsync(
        HttpContext http, PgAdsStore store, TableRegistry tables, Matchmaker matchmaker, EconomyConfig economy, TimeProvider time,
        ILoggerFactory loggers, CancellationToken ct)
    {
        var sub = http.User.FindFirst("sub")?.Value;
        if (!Guid.TryParse(sub, out var user)) return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
        // Sentado na memória (assento reservado antes do buy-in gravar o escrow) também conta: 02 §3.3, nunca durante a mesa.
        if (tables.TryGetSeat(sub!, out _)) return Error(409, "SEATED", "Saia da mesa para assistir a um anúncio.");

        var now = time.GetUtcNow();
        var r = await store.CreateSessionAsync(user, now, Limits(economy), ct);
        // P-417: o escrow pode ser de uma mesa de outro processo, que não existe mais. O Matchmaker o devolve (P-402) e a
        // sessão é tentada uma vez mais, também quando outro pedido do mesmo usuário já o tinha devolvido. O escrow de uma mesa
        // deste processo não é tocado, então a segunda tentativa recusa de novo.
        if (r.Status == AdSessionStatus.Seated && await ReturnOrphanAsync(matchmaker, user, loggers, ct))
            r = await store.CreateSessionAsync(user, now, Limits(economy), ct);
        switch (r.Status)
        {
            case AdSessionStatus.Created:
                return Results.Ok(new { nonce = r.Nonce, slot = r.Slot, expiresAt = r.ExpiresAt.ToUnixTimeMilliseconds() });
            case AdSessionStatus.Seated:
                return Error(409, "SEATED", "Saia da mesa para assistir a um anúncio.");
            case AdSessionStatus.DailyLimit:
                return Error(409, "DAILY_LIMIT", "Você já assistiu aos anúncios de hoje.", r.NextAvailableAt);
            case AdSessionStatus.Cooldown:
                http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling((r.NextAvailableAt!.Value - now).TotalSeconds))
                    .ToString(CultureInfo.InvariantCulture);
                return Error(429, "COOLDOWN", "Aguarde um pouco antes do próximo anúncio.", r.NextAvailableAt);
            default:
                return Error(401, "UNAUTHORIZED", "Conta não encontrada.");
        }
    }

    /// <summary>Pede a devolução ao Matchmaker; <c>false</c> só se ele não respondeu.</summary>
    private static async Task<bool> ReturnOrphanAsync(Matchmaker matchmaker, Guid user, ILoggerFactory loggers, CancellationToken ct)
    {
        try
        {
            await matchmaker.ReturnOrphanEscrowAsync(user.ToString("D")).WaitAsync(OrphanWait, ct);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or ObjectDisposedException)
        {
            AdsLog.OrphanNotReturned(loggers.CreateLogger(typeof(AdsEndpoints)), user, ex.GetType().Name);
            return false;
        }
    }

    private static async Task<IResult> SsvAsync(
        HttpContext http, SsvVerifier verifier, PgAdsStore store, AdUnitAllowlist adUnits, EconomyConfig economy, TimeProvider time,
        ILoggerFactory loggers, IServiceProvider services, CancellationToken ct)
    {
        var log = loggers.CreateLogger(typeof(AdsEndpoints));
        var signals = services.GetService<SsvSignalCollector>();

        // 1. Assinatura (sem banco).
        var v = await verifier.VerifyAsync(http.Request.QueryString.Value, ct);
        if (v.Verdict != SsvVerdict.Valid)
        {
            SsvVerifier.TrySplit(http.Request.QueryString.Value, out _, out _, out var keyId);
            AdsLog.SsvRejected(log, v.Verdict, keyId);
            signals?.Rejected(v.Verdict); // 04 A5 "SSV inválido": só memória; o job grava depois (P-112, D-081)
            return v.Verdict == SsvVerdict.KeysUnavailable
                ? Error(503, "KEYS_UNAVAILABLE", "Tente de novo.")
                : Error(400, "INVALID_SIGNATURE", "Assinatura inválida.");
        }

        // Assinatura válida: daqui em diante sempre 200, para o Google não repetir (03 §3.7).
        var cb = v.Callback!;
        var prefix = cb.CustomData.Length > 6 ? cb.CustomData[..6] : cb.CustomData;
        IResult Refuse(string outcome)
        {
            AdsLog.SsvRefused(log, outcome, Clip(cb.TransactionId), Clip(cb.UserId), Clip(prefix), Clip(cb.AdUnit));
            signals?.Refused(Clip(cb.UserId), outcome);
            return Results.Ok();
        }

        if (!adUnits.Allows(cb.AdUnit)) return Refuse("AD_UNIT");
        if (!TransactionIdFormat().IsMatch(cb.TransactionId)) return Refuse("BAD_TRANSACTION_ID");
        if (!Guid.TryParse(cb.UserId, out var user)) return Refuse("BAD_USER_ID");
        if (!NonceFormat().IsMatch(cb.CustomData)) return Refuse("BAD_NONCE");

        // 2–5. Inédito, nonce do usuário e válido, slot livre, crédito pelo ledger (uma transação).
        var wallet = services.GetService<PgWalletService>();
        var start = wallet?.BeginBalanceChange() ?? 0;
        var r = await store.CreditAsync(new AdCreditClaim(cb.TransactionId, user, cb.CustomData), time.GetUtcNow(), Limits(economy), ct);
        switch (r.Status)
        {
            case AdCreditStatus.Credited:
                wallet?.NotifyBalance(user, r.Balance, start); // cache de exibição da mesa (SEC-M4L-08)
                AdsLog.Credited(log, r.Amount, r.Slot, cb.TransactionId, user);
                return Results.Ok();
            case AdCreditStatus.Duplicate:
                AdsLog.Duplicate(log, cb.TransactionId);
                return Results.Ok();
            default:
                return Refuse(r.Status.ToString());
        }
    }

    /// <summary>Texto do callback para log e sinal: até 64 caracteres, só do conjunto esperado (o resto vira <c>?</c>).</summary>
    private static string Clip(string s) => UnexpectedChars().Replace(s.Length > 64 ? s[..64] : s, "?");

    [GeneratedRegex("[^A-Za-z0-9._/~-]")]
    private static partial Regex UnexpectedChars();

    /// <summary>O <c>transaction_id</c> vira chave do ledger (<c>ad:</c> + ≤ 64) e <c>ref_id</c> (64): formato fechado.</summary>
    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex TransactionIdFormat();

    [GeneratedRegex("^n_[A-Za-z0-9_-]{1,30}$")]
    private static partial Regex NonceFormat();

    private static IResult Error(int status, string code, string message, DateTimeOffset? nextAvailableAt = null) =>
        Results.Json(nextAvailableAt is { } next
            ? new { error = new { code, message }, nextAvailableAt = next.ToUnixTimeMilliseconds() }
            : (object)new { error = new { code, message } }, statusCode: status);
}
