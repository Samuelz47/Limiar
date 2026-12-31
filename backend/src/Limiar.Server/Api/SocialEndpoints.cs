using Limiar.Persistence;
using Limiar.Server.Social;
using static Limiar.Server.Api.AuthEndpoints;

namespace Limiar.Server.Api;

/// <summary>03 §3.10. Ids só no JSON estrito, nunca no caminho, nem em mensagens de erro.</summary>
internal static class SocialEndpoints
{
    private sealed record SetNickname(string? Nickname, bool RulesAccepted = false);
    private sealed record Send(string Code);
    private sealed record PrivateResponse;

    public static void UseSocialPrivacy(this WebApplication app)
    {
        if (app.Services.GetService<PgSocialStore>() == null) return;
        app.Use((http, next) =>
        {
            if (http.GetEndpoint()?.Metadata.GetMetadata<PrivateResponse>() != null
                || string.Equals(http.Request.Path.Value?.TrimEnd('/'), "/api/me", StringComparison.OrdinalIgnoreCase))
                http.Response.Headers.CacheControl = "no-store";
            return next(http);
        });
    }

    public static void MapSocialEndpoints(this IEndpointRouteBuilder app)
    {
        if (app.ServiceProvider.GetService<PgSocialStore>() == null) return;
        var api = app.MapGroup("/api").RequireAuthorization().RequireRateLimiting(SocialRegistration.Policy)
            .WithMetadata(new PrivateResponse());

        api.MapPut("/me/nickname", async (HttpContext http, PgSocialStore store, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Unauthorized();
            if (await ReadAsync<SetNickname>(http, ct) is not { } req) return InvalidRequest();
            if (req.Nickname != null && !NicknamePolicy.Valid(req.Nickname))
                return ErrorResult(400, "NICKNAME_INVALID", "Formato de nick inválido.");
            var (status, info) = await store.SetNicknameAsync(user, req.Nickname, req.RulesAccepted, ct);
            return status switch
            {
                SocialStatus.Ok => Results.Ok(info),
                SocialStatus.NicknameNotAllowed => ErrorResult(409, "NICKNAME_NOT_ALLOWED", "Escolha outro nick."),
                SocialStatus.RulesRequired => ErrorResult(409, "RULES_REQUIRED", "Aceite as regras de conduta."),
                SocialStatus.Suspended => Suspended(),
                SocialStatus.NicknameLocked => Results.Json(new
                {
                    error = new { code = "NICKNAME_LOCKED", message = "Seu nick foi removido pela moderação." },
                    nextChangeAt = info!.NextChangeAt,
                }, statusCode: 403),
                SocialStatus.NicknameCooldown => Results.Json(new
                {
                    error = new { code = "NICKNAME_COOLDOWN", message = "Aguarde para trocar de nick." },
                    nextChangeAt = info!.NextChangeAt,
                }, statusCode: 429),
                _ => Unauthorized(),
            };
        }).RequireUtf8Charset();

        RoomEndpoints.Map(api);

        var group = api.MapGroup("/friends");
        group.MapGet("", async (HttpContext http, PgSocialStore store, CancellationToken ct) =>
            TryUser(http, out var user) && await store.ListAsync(user, ct) is { } list ? Results.Ok(list) : Unauthorized());

        group.MapPost("/code/rotate", async (HttpContext http, PgSocialStore store, CancellationToken ct) =>
        {
            if (http.Request.ContentLength > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding")) return InvalidRequest();
            return TryUser(http, out var user) && await store.RotateAsync(user, ct) is { } code ? Results.Ok(new { code }) : Unauthorized();
        }).RequireUtf8Charset();

        group.MapPost("/requests", async (HttpContext http, PgSocialStore store, CancellationToken ct) =>
        {
            if (!TryUser(http, out var user)) return Unauthorized();
            if (await ReadAsync<Send>(http, ct) is not { } req) return InvalidRequest();
            return Result(Code(req.Code) is { } code ? await store.RequestAsync(user, code, ct) : SocialStatus.InvalidCode);
        }).WithMetadata(new SendFriendRequest()).RequireUtf8Charset();

        ActionRoute("/requests/accept", SocialAction.Accept);
        ActionRoute("/requests/decline", SocialAction.Decline);
        ActionRoute("/requests/cancel", SocialAction.Cancel);
        ActionRoute("/remove", SocialAction.Remove);
        ActionRoute("/blocks", SocialAction.Block);
        ActionRoute("/blocks/remove", SocialAction.Unblock);
        ActionRoute("/reports", SocialAction.Report);

        void ActionRoute(string path, SocialAction action)
        {
            group.MapPost(path, async (HttpContext http, PgSocialStore store, CancellationToken ct) =>
            {
                if (!TryUser(http, out var user)) return Unauthorized();
                var body = await ReadAsync<Dictionary<string, string?>>(http, ct);
                if (body == null) return InvalidRequest();
                string? reason = null;
                if (action is SocialAction.Report or SocialAction.Block)
                {
                    if (body.Remove(action == SocialAction.Block ? "report" : "reason", out reason))
                    {
                        if (reason is not ("offensive_name" or "harassment" or "other")) return InvalidRequest();
                    }
                    else if (action == SocialAction.Report) return InvalidRequest();
                }
                if (body.Count != 1) return InvalidRequest();
                var (field, value) = body.Single();
                var kind = (field, action) switch
                {
                    ("requestId", SocialAction.Accept or SocialAction.Decline or SocialAction.Cancel or SocialAction.Report or SocialAction.Block) => RelationKind.Request,
                    ("friendId", SocialAction.Remove or SocialAction.Report or SocialAction.Block) => RelationKind.Friend,
                    ("blockId", SocialAction.Unblock or SocialAction.Report) => RelationKind.Block,
                    ("memberId", SocialAction.Block or SocialAction.Report) => RelationKind.Member,
                    _ => (RelationKind?)null,
                };
                if (!kind.HasValue || !Guid.TryParseExact(value, "D", out var id)) return InvalidRequest();
                return Result(await store.ChangeAsync(user, action, kind.Value, id, reason, ct));
            }).RequireUtf8Charset();
        }
    }

    internal static string? Code(string raw)
    {
        Span<char> code = stackalloc char[10];
        int n = 0;
        foreach (var c in raw)
        {
            if (c is ' ' or '-') continue;
            if (!char.IsAsciiLetterOrDigit(c) || n == code.Length) return null;
            var symbol = char.ToUpperInvariant(c) switch { 'O' => '0', 'I' or 'L' => '1', var x => x };
            if (!PgSocialStore.Alphabet.Contains(symbol)) return null;
            code[n++] = symbol;
        }
        return n == code.Length ? new string(code) : null;
    }

    internal static IResult Unauthorized() => ErrorResult(401, "UNAUTHORIZED", "Conta não encontrada.");

    internal static IResult Suspended() => ErrorResult(403, "SOCIAL_SUSPENDED", "Seu acesso a Amigos está suspenso.");

    internal static IResult Result(SocialStatus status) => status switch
    {
        SocialStatus.Ok => Results.NoContent(),
        SocialStatus.Friends => Results.Ok(new { status = "friends" }),
        SocialStatus.Pending => Results.Json(new { status = "pending" }, statusCode: 202),
        SocialStatus.NotFound => ErrorResult(404, "NOT_FOUND", "Relação não encontrada."),
        SocialStatus.InvalidCode => ErrorResult(404, "FRIEND_CODE_INVALID", "Código inválido."),
        SocialStatus.Self => ErrorResult(409, "SELF", "Este código é seu."),
        SocialStatus.AlreadyFriends => ErrorResult(409, "ALREADY_FRIENDS", "Vocês já são amigos."),
        SocialStatus.BlockedByYou => ErrorResult(409, "BLOCKED_BY_YOU", "Você bloqueou essa pessoa."),
        SocialStatus.Full => ErrorResult(409, "FRIENDS_FULL", "Você atingiu o limite."),
        SocialStatus.Suspended => Suspended(),
        SocialStatus.NicknameRequired => ErrorResult(409, "NICKNAME_REQUIRED", "Escolha seu nick primeiro."),
        _ => Unauthorized(),
    };
}
