using System.Globalization;
using System.Text.Json;
using System.Threading.RateLimiting;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Config;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Purchases;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Limiar.Server.Api;

/// <summary>Se as rotas da compra existem neste processo (há <c>ConnectionStrings:Limiar</c>).</summary>
public sealed record PurchasesState(bool Enabled);

/// <summary>
/// Compra de fichas com dinheiro real (03 §3.9, M4-T39). O app manda SKU, idade liberada ou não e a prova da loja; conta, fichas e valor
/// são sempre do servidor. As duas rotas de aviso são anônimas: só passam depois de provar que é a loja, antes de qualquer banco.
/// </summary>
public static partial class PurchaseEndpoints
{
    public const string ConfirmRateLimitPolicy = "purchase-confirm";
    public const int ConfirmsPerMinute = 10;
    private const int MaxBodyBytes = 4 * 1024, MaxNotificationBytes = 64 * 1024, MaxNotifications = 8;
    private static readonly TimeSpan OrphanWait = TimeSpan.FromSeconds(10), BodyTimeout = TimeSpan.FromSeconds(5);

    internal sealed record IntentRequest(string Store, string Sku, bool AgeCleared);

    public static IServiceCollection AddPurchases(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var google = configuration.GetSection(GooglePurchaseOptions.Section).Get<GooglePurchaseOptions>() ?? new GooglePurchaseOptions();
        var apple = configuration.GetSection(ApplePurchaseOptions.Section).Get<ApplePurchaseOptions>() ?? new ApplePurchaseOptions();
        google.Validate();
        apple.Validate();
        services.AddRateLimiter(o => o.AddPolicy(ConfirmRateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
            http.User.FindFirst("sub")?.Value ?? "",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = ConfirmsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
        var cs = configuration.GetConnectionString(PersistenceConnection.Name);
        if (string.IsNullOrWhiteSpace(cs))
        {
            services.AddSingleton(new PurchasesState(false));
            return services;
        }
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddPurchaseCore(google, apple);
        services.AddSingleton(configuration.GetSection(PurchaseSweepOptions.Section).Get<PurchaseSweepOptions>() ?? new PurchaseSweepOptions());
        services.AddSingleton<PurchaseSweepService>();
        services.AddHostedService(sp => sp.GetRequiredService<PurchaseSweepService>());
        services.AddSingleton(new PurchasesState(true));
        return services;
    }

    /// <summary>O que a api e os comandos do PO usam igual.</summary>
    internal static void AddPurchaseCore(this IServiceCollection services, GooglePurchaseOptions google, ApplePurchaseOptions apple, bool writesAlerts = true)
    {
        services.AddSingleton(google);
        services.AddSingleton(apple);
        services.TryAddSingleton(_ => new StoreHttp());
        services.TryAddSingleton(_ => AppleJws.AppleRootG3());
        services.TryAddSingleton(sp => new PgSecurityJobStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton(sp => new PgPurchaseStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<TransferSuspect>();
        if (google.Configured)
        {
            services.AddSingleton<IStorePurchaseClient, GooglePurchaseClient>();
            services.AddSingleton<GooglePushVerifier>();
        }
        if (apple.Configured)
        {
            services.AddSingleton<ApplePurchaseClient>();
            services.AddSingleton<IStorePurchaseClient>(sp => sp.GetRequiredService<ApplePurchaseClient>());
        }
        services.AddSingleton(sp => new PurchaseService(sp.GetRequiredService<PgPurchaseStore>(), sp.GetServices<IStorePurchaseClient>(),
            sp.GetRequiredService<EconomyConfig>(), sp.GetRequiredService<TransferSuspect>(), sp.GetRequiredService<PgSecurityJobStore>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<PurchaseService>>(), sp.GetService<PgWalletService>()) { WritesAlerts = writesAlerts });
    }

    public static IEndpointRouteBuilder MapPurchaseEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.ServiceProvider.GetRequiredService<PurchasesState>().Enabled) return app;
        var g = app.MapGroup("/api/purchases").RequireAuthorization().AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        g.MapGet("/offers", OffersAsync).RequireRateLimiting(ShopEndpoints.UserRateLimitPolicy);
        g.MapPost("/intents", OpenAsync).RequireRateLimiting(ShopEndpoints.UserRateLimitPolicy);
        g.MapPost("/confirm", ConfirmAsync).RequireRateLimiting(ConfirmRateLimitPolicy);

        var (google, apple) = (new SemaphoreSlim(MaxNotifications, MaxNotifications), new SemaphoreSlim(MaxNotifications, MaxNotifications));
        app.MapPost("/api/stores/google/notifications", (HttpContext http, PurchaseService purchases, CancellationToken ct) =>
            NoticeAsync<GooglePushVerifier>(http, google, (verifier, body) => GoogleAsync(http, verifier, body, purchases, ct), ct)).AllowAnonymous();
        app.MapPost("/api/stores/apple/notifications", (HttpContext http, PurchaseService purchases, CancellationToken ct) =>
            NoticeAsync<ApplePurchaseClient>(http, apple, (client, body) => AppleAsync(client, body, purchases, ct), ct)).AllowAnonymous();
        return app;
    }

    // ------------------------------------------------------------------ app

    private static async Task<IResult> OffersAsync(HttpContext http, PgPurchaseStore store, PurchaseService purchases, EconomyConfig economy, TableRegistry tables, TimeProvider time, CancellationToken ct)
    {
        if (!TryDevices(http, out var user, out var session, out var signup)) return Unauthorized();
        var p = await store.PreviewAsync(user, session, signup, time.GetUtcNow(), purchases.Limits, ct);
        var reason = !p.Sales || !(purchases.IsConfigured(StorePurchase.Google) || purchases.IsConfigured(StorePurchase.Apple)) ? "PURCHASES_DISABLED"
            : p.Seated || tables.TryGetSeat(user.ToString("D"), out _) ? "SEATED"
            : p.Gates.Debt > 0 ? "CHIP_DEBT" : p.Gates.Suspended ? "PURCHASES_SUSPENDED" : p.Gates.Limited ? "PURCHASE_LIMIT" : null;
        return Results.Ok(new
        {
            available = reason is null,
            reason,
            nextAvailableAt = reason == "PURCHASE_LIMIT" ? p.Gates.NextAvailableAt?.ToUnixTimeMilliseconds() : null,
            chipDebt = p.Gates.Debt,
            packs = economy.ChipStore.Packs.Select(k => new { sku = k.Sku, chips = k.Chips }),
            pending = p.Pending.Select(k => new { sku = k.Sku, chips = k.Chips }),
        });
    }

    private static async Task<IResult> OpenAsync(HttpContext http, PgPurchaseStore store, PurchaseService purchases, TableRegistry tables, Matchmaker matchmaker, TimeProvider time, CancellationToken ct)
    {
        if (!TryDevices(http, out var user, out var session, out var signup)) return Unauthorized();
        if (await AuthEndpoints.ReadAsync<IntentRequest>(http, ct, MaxBodyBytes) is not { Store: StorePurchase.Google or StorePurchase.Apple } req) return AuthEndpoints.InvalidRequest();
        if (!purchases.Limits.Packs.TryGetValue(req.Sku, out var chips)) return Error(404, "UNKNOWN_ITEM", "Pacote desconhecido.");
        if (!purchases.IsConfigured(req.Store) || !(await store.GetSettingsAsync(ct)).Sales) return Disabled();
        // Só "liberada ou não" chega aqui; nada disto é gravado além da própria abertura (02 §8.3).
        if (!req.AgeCleared) return Error(403, "AGE_NOT_CONFIRMED", "Não foi possível confirmar sua idade pela loja. A compra fica indisponível.");
        if (tables.TryGetSeat(user.ToString("D"), out _)) return Seated();

        var now = time.GetUtcNow();
        var r = await store.OpenAsync(user, session, signup, req.Store, req.Sku, now, purchases.Limits, ct);
        if (r.Status == OpenStatus.Seated && await ReturnOrphanAsync(matchmaker, user, ct)) // escrow de um processo morto, como no anúncio (P-417)
            r = await store.OpenAsync(user, session, signup, req.Store, req.Sku, now, purchases.Limits, ct);
        switch (r.Status)
        {
            case OpenStatus.Opened:
                return Results.Ok(new { intentId = r.IntentId.ToString("D"), sku = req.Sku, chips, expiresAt = r.ExpiresAt.ToUnixTimeMilliseconds() });
            case OpenStatus.Disabled: return Disabled();
            case OpenStatus.Seated: return Seated();
            case OpenStatus.Debt:
                return Results.Json(new { error = new { code = "CHIP_DEBT", message = "Há fichas a devolver de um reembolso." }, chipDebt = r.Debt }, statusCode: 409);
            case OpenStatus.Suspended:
                return Error(403, "PURCHASES_SUSPENDED", "Compras novas suspensas depois de reembolsos repetidos. Fale com o suporte.");
            case OpenStatus.Limit:
                if (r.NextAvailableAt is { } next)
                    http.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling((next - now).TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Results.Json(new
                {
                    error = new { code = "PURCHASE_LIMIT", message = "Limite de compras da primeira semana." },
                    nextAvailableAt = r.NextAvailableAt?.ToUnixTimeMilliseconds(),
                }, statusCode: 429);
            default: return Unauthorized();
        }
    }

    private static async Task<IResult> ConfirmAsync(HttpContext http, PgPurchaseStore purchaseStore, PurchaseService purchases, CancellationToken ct)
    {
        if (!TryDevices(http, out var user, out _, out _)) return Unauthorized();
        if (await AuthEndpoints.ReadAsync<JsonDocument>(http, ct, MaxBodyBytes) is not { } body) return AuthEndpoints.InvalidRequest();
        string? store, proof;
        using (body)
        {
            var root = body.RootElement;
            store = root.Text("store");
            var field = store switch { StorePurchase.Google => "purchaseToken", StorePurchase.Apple => "transactionId", _ => null };
            proof = field is null || root.EnumerateObject().Count() != 2 ? null : root.Text(field);
        }
        if (store is null || proof is null) return AuthEndpoints.InvalidRequest();
        if (!purchases.IsConfigured(store)) return Unavailable();
        if (!purchases.Client(store)!.IsProof(proof)) return AuthEndpoints.InvalidRequest();

        var r = await purchases.ProcessAsync(store, proof, false, ct, presenter: user);
        if (r.Verdict == StoreVerdict.Invalid)
        {
            purchases.CountForged(store, "recibos");
            return Error(400, "INVALID_RECEIPT", "A loja não reconhece esta compra.");
        }
        if (r is not { Verdict: StoreVerdict.Found, Result: { } p }) return Unavailable();
        // De outra conta: quem pediu não fica sabendo qual, nem quanto (IAP-11).
        var finish = await MayFinishAsync(purchaseStore, store, p, user, ct);
        if (p.UserId is { } owner && owner != user) return Results.Ok(new { status = "other_account", finish });
        return p.Outcome switch
        {
            ChipPurchaseOutcome.Credited => Results.Ok(new { status = "credited", chips = p.Chips, debtPaid = p.DebtPaid, balance = p.Balance, finish }),
            ChipPurchaseOutcome.AlreadyCredited when p.UserId is not null => Results.Ok(new { status = "already_credited", chips = p.Chips, balance = p.Balance, finish }),
            ChipPurchaseOutcome.AlreadyCredited => Results.Ok(new { status = "other_account", finish }), // a conta dela foi excluída
            ChipPurchaseOutcome.Pending => Results.Ok(new { status = "pending", finish = false }),
            ChipPurchaseOutcome.Refunded => Results.Ok(new { status = "refunded", finish = finish || store == StorePurchase.Google }),
            _ => Results.Ok(new { status = "rejected", finish }),
        };
    }

    /// <summary>
    /// O app pode finalizar a transação? Google: só a entregue, porque não consumir é o que devolve o dinheiro. Apple: todo estado final,
    /// porque a transação aberta impede comprar o mesmo pacote; a recusa que pode ser erro nosso fica de fora (03 §3.9.6, D-216).
    /// </summary>
    private static async Task<bool> MayFinishAsync(PgPurchaseStore purchases, string store, ChipPurchaseResult p, Guid asker, CancellationToken ct) => p.Outcome switch
    {
        ChipPurchaseOutcome.Credited or ChipPurchaseOutcome.AlreadyCredited => true,
        ChipPurchaseOutcome.Refunded => store == StorePurchase.Apple, // também a de SKU desconhecido, que não é gravada: o dinheiro já voltou
        ChipPurchaseOutcome.Rejected => store == StorePurchase.Apple && p.Id is { } id && await purchases.IsRefusalFinalAsync(id, asker, ct),
        _ => false,
    };

    // ------------------------------------------------------------------ avisos das lojas

    /// <summary>
    /// O corpo é lido <b>antes</b> da vaga, com prazo: quem manda devagar gasta só a própria conexão, nunca a vaga de um aviso de verdade
    /// (SEC-R246-02). Cada loja tem as suas vagas.
    /// </summary>
    private static async Task<IResult> NoticeAsync<TReader>(HttpContext http, SemaphoreSlim gate, Func<TReader, JsonDocument?, Task<IResult>> handle, CancellationToken ct) where TReader : class
    {
        if (http.RequestServices.GetService<TReader>() is not { } reader) return Results.NotFound();
        JsonDocument? body;
        try { body = await BodyAsync(http, ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.StatusCode(503); }
        using (body)
        {
            if (!await gate.WaitAsync(0, ct)) return Results.StatusCode(503);
            try { return await handle(reader, body); }
            finally { gate.Release(); }
        }
    }

    private static async Task<IResult> GoogleAsync(HttpContext http, GooglePushVerifier verifier, JsonDocument? body, PurchaseService purchases, CancellationToken ct)
    {
        switch (await verifier.VerifyAsync(http.Request.Headers.Authorization.ToString(), ct))
        {
            case StoreVerdict.Unavailable: return Results.StatusCode(503);
            case StoreVerdict.Invalid: return Forged(purchases, StorePurchase.Google);
        }
        if (body is null) return Results.NoContent(); // autêntico e ilegível: repetir não ajuda
        JsonDocument data;
        try { data = JsonDocument.Parse(Convert.FromBase64String(body.RootElement.Object("message").Text("data") ?? "")); }
        catch (Exception ex) when (ex is FormatException or JsonException) { return Results.NoContent(); }
        using (data)
        {
            var n = data.RootElement;
            if (n.Text("packageName") != http.RequestServices.GetRequiredService<GooglePurchaseOptions>().PackageName) return Results.NoContent();
            var product = n.Object("oneTimeProductNotification");
            var voided = n.Object("voidedPurchaseNotification");
            var token = product.Number("notificationType") is 1 or 2 ? product.Text("purchaseToken")
                : voided.Number("productType") is 2 ? voided.Text("purchaseToken") : null;
            return token is null ? Results.NoContent() : await ApplyAsync(purchases, StorePurchase.Google, token, voided.ValueKind == JsonValueKind.Object, ct);
        }
    }

    private static async Task<IResult> AppleAsync(ApplePurchaseClient apple, JsonDocument? body, PurchaseService purchases, CancellationToken ct)
    {
        if (apple.ReadNotification(body?.RootElement.Text("signedPayload")) is not { } n) return Forged(purchases, StorePurchase.Apple);
        // CONSUMPTION_REQUEST não é respondido (02 §8.9). O que interessa manda consultar; o aviso em si não move ficha.
        return n is { Type: "ONE_TIME_CHARGE" or "REFUND" or "REFUND_REVERSED", TransactionId: { } id }
            ? await ApplyAsync(purchases, StorePurchase.Apple, id, n.Type == "REFUND", ct) : Results.NoContent();
    }

    /// <summary><c>503</c> faz a loja repetir: sem resposta dela, ou aviso de reembolso que a consulta ainda não confirma.</summary>
    private static async Task<IResult> ApplyAsync(PurchaseService purchases, string store, string proof, bool refund, CancellationToken ct)
    {
        var r = await purchases.ProcessAsync(store, proof, false, ct);
        if (r.Verdict == StoreVerdict.Invalid) return Results.NoContent(); // teste com o sandbox desligado, ou transação que sumiu
        if (r.Verdict == StoreVerdict.Unavailable) return Results.StatusCode(503);
        return refund && r.Result!.Outcome is ChipPurchaseOutcome.Credited or ChipPurchaseOutcome.AlreadyCredited ? Results.StatusCode(503) : Results.NoContent();
    }

    private static IResult Forged(PurchaseService purchases, string store)
    {
        purchases.CountForged(store, "avisos");
        return Results.StatusCode(401);
    }

    /// <summary><c>null</c>: grande demais ou não é JSON. Estourou o prazo: <see cref="OperationCanceledException"/>.</summary>
    private static async Task<JsonDocument?> BodyAsync(HttpContext http, CancellationToken ct)
    {
        if (http.Request.ContentLength > MaxNotificationBytes) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(BodyTimeout);
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        try
        {
            while (await http.Request.Body.ReadAsync(buffer, limit.Token) is > 0 and var n)
            {
                if (bytes.Length + n > MaxNotificationBytes) return null;
                bytes.Write(buffer, 0, n);
            }
            return JsonDocument.Parse(bytes.GetBuffer().AsMemory(0, (int)bytes.Length).ToArray());
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    // ------------------------------------------------------------------ internos

    /// <summary>Conta e os dois aparelhos do JWT (03 §3.8.5). Token de tester não tem conta nem aparelho.</summary>
    private static bool TryDevices(HttpContext http, out Guid user, out byte[] session, out byte[] signup)
    {
        (session, signup) = ([], []);
        if (!AuthEndpoints.TryUser(http, out user)) return false;
        try
        {
            var device = http.User.FindFirst(HubClaims.DeviceHash)?.Value;
            var first = http.User.FindFirst(HubClaims.SignupDeviceHash)?.Value;
            if ((device ?? first) is null) return false;
            (session, signup) = (Convert.FromHexString((device ?? first)!), Convert.FromHexString((first ?? device)!));
            return true;
        }
        catch (FormatException) { return false; }
    }

    private static async Task<bool> ReturnOrphanAsync(Matchmaker matchmaker, Guid user, CancellationToken ct)
    {
        try
        {
            await matchmaker.ReturnOrphanEscrowAsync(user.ToString("D")).WaitAsync(OrphanWait, ct);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or ObjectDisposedException) { return false; }
    }

    private static IResult Unauthorized() => Error(401, "UNAUTHORIZED", "Conta não encontrada.");
    private static IResult Seated() => Error(409, "SEATED", "Saia da mesa para comprar fichas.");
    private static IResult Disabled() => Error(409, "PURCHASES_DISABLED", "A compra de fichas está indisponível no momento.");
    private static IResult Unavailable() => Error(503, "PROVIDER_UNAVAILABLE", "A loja não respondeu. Sua compra não se perde: tente de novo.");
    private static IResult Error(int status, string code, string message) => AuthEndpoints.ErrorResult(status, code, message);
}
