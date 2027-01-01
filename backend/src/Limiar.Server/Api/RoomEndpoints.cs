using System.Security.Cryptography;
using Limiar.Persistence;
using Limiar.Server.Hubs;
using Limiar.Server.Social;
using Npgsql;
using static Limiar.Server.Api.AuthEndpoints;

namespace Limiar.Server.Api;

/// <summary>03 §3.11.2: sala de espera, convites, silêncio e aparelhos. Só existe com <c>Social:Rooms:Enabled</c>. Ids só no corpo.</summary>
internal static class RoomEndpoints
{
    private const int MaxTokenBodyBytes = 8192;

    private sealed record Options(bool FillWithBots);
    private sealed record StartRequest(int Version);
    private sealed record StartIdRequest(Guid StartId);
    private sealed record CodeRequest(string Code);
    private sealed record Join(string Code, bool ConfirmBlocked = false);
    private sealed record Kick(Guid MemberId);
    private sealed record Invite(Guid FriendId);
    private sealed record Accept(Guid InviteId, bool ConfirmBlocked = false);
    private sealed record Decline(Guid InviteId);
    private sealed record Mute(Guid FriendId, bool Muted);
    private sealed record Preferences(bool InvitesEnabled, bool ShowNickname);
    private sealed record Device(string Platform, string Environment, string Token);
    private sealed record RemoveToken(string Token);

    public static void Map(RouteGroupBuilder api)
    {
        if (((IEndpointRouteBuilder)api).ServiceProvider.GetService<WaitingRooms>() == null) return;

        var room = api.MapGroup("/rooms/private");
        room.MapPost("", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<Options>(http, ct, async (me, req) =>
            {
                var (status, view) = await rooms.CreateAsync(me, req.FillWithBots, ct);
                return Reply(status, () => Results.Json(view, statusCode: StatusCodes.Status201Created));
            })).RequireUtf8Charset();
        room.MapGet("/current", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With(http, async me => Reply(await rooms.CurrentAsync(me, ct))));
        room.MapPost("/options", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<Options>(http, ct, async (me, req) => Reply(await rooms.SetOptionsAsync(me, req.FillWithBots, ct)))).RequireUtf8Charset();
        room.MapPost("/leave", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            WithoutBody(http, async me => Reply(await rooms.LeaveAsync(me, ct), Results.NoContent))).RequireUtf8Charset();
        room.MapPost("/link", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            WithoutBody(http, async me => Reply(await rooms.CreateLinkAsync(me, ct)))).RequireUtf8Charset();
        room.MapPost("/link/cancel", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            WithoutBody(http, async me => Reply((await rooms.CancelLinkAsync(me, ct)).Status, Results.NoContent))).RequireUtf8Charset();
        room.MapPost("/preview", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<CodeRequest>(http, ct, async (me, req) => Reply(await rooms.PreviewAsync(me, CodeOf(req.Code), ct))))
            .WithMetadata(new TryRoomCode()).RequireUtf8Charset();
        room.MapPost("/join", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<Join>(http, ct, async (me, req) => Reply(await rooms.JoinAsync(me, CodeOf(req.Code), req.ConfirmBlocked, ct))))
            .WithMetadata(new TryRoomCode()).RequireUtf8Charset();
        room.MapPost("/kick", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<Kick>(http, ct, async (me, req) => Reply((await rooms.KickAsync(me, req.MemberId, ct)).Status, Results.NoContent)))
            .RequireUtf8Charset();
        room.MapPost("/start", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<StartRequest>(http, ct, async (me, req) => ReplyStart(await rooms.StartMatchAsync(me, req.Version, ct))))
            .RequireUtf8Charset();
        room.MapPost("/start/confirm", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<StartIdRequest>(http, ct, async (me, req) => ReplyStart(await rooms.ConfirmStartAsync(me, req.StartId, ct))))
            .RequireUtf8Charset();
        room.MapPost("/start/cancel", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<StartIdRequest>(http, ct, async (me, req) => Reply(await rooms.CancelStartAsync(me, req.StartId, ct), Results.NoContent)))
            .RequireUtf8Charset();
        room.MapPost("/invites", (HttpContext http, WaitingRooms rooms, RoomInvitePush push, CancellationToken ct) =>
            With<Invite>(http, ct, async (me, req) =>
            {
                var (status, delivered) = await rooms.InviteAsync(me, req.FriendId, ct);
                if (delivered is { } d) push.Send(d);
                return Reply(status, () => Results.Json(new { status = "sent" }, statusCode: StatusCodes.Status202Accepted));
            })).RequireUtf8Charset();

        var invites = api.MapGroup("/invites");
        invites.MapGet("", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With(http, async me => await rooms.InvitesAsync(me, ct) is { } list ? Results.Ok(list) : SocialEndpoints.Unauthorized()));
        invites.MapPost("/accept", (HttpContext http, WaitingRooms rooms, CancellationToken ct) =>
            With<Accept>(http, ct, async (me, req) => Reply(await rooms.AcceptAsync(me, req.InviteId, req.ConfirmBlocked, ct)))).RequireUtf8Charset();
        invites.MapPost("/decline", (HttpContext http, PgRoomStore store, CancellationToken ct) =>
            With<Decline>(http, ct, async (me, req) =>
                Saved(await store.DeclineAsync(me.User, req.InviteId, ct)))).RequireUtf8Charset();

        api.MapPost("/friends/mute", (HttpContext http, PgSocialStore store, CancellationToken ct) =>
            With<Mute>(http, ct, async (me, req) => SocialEndpoints.Result(await store.ChangeAsync(me.User,
                req.Muted ? SocialAction.Mute : SocialAction.Unmute, RelationKind.Friend, req.FriendId, ct: ct)))).RequireUtf8Charset();

        var push = api.MapGroup("/me/push");
        push.MapGet("", (HttpContext http, PgRoomStore store, CancellationToken ct) =>
            With(http, async me => await store.GetPreferencesAsync(me.User, ct) is { } p
                ? Results.Ok(new { invitesEnabled = p.InvitesEnabled, showNickname = p.ShowNickname }) : SocialEndpoints.Unauthorized()));
        push.MapPut("/invites", (HttpContext http, PgRoomStore store, CancellationToken ct) =>
            With<Preferences>(http, ct, async (me, req) => Saved(await store.SetPreferencesAsync(me.User, req.InvitesEnabled, req.ShowNickname, ct))))
            .RequireRateLimiting(SocialRegistration.PushPolicy).RequireUtf8Charset();
        push.MapPut("", (HttpContext http, PgRoomStore store, CancellationToken ct) =>
            With<Device>(http, ct, async (me, req) => !Valid(req) ? InvalidRequest()
                : Saved(await store.RegisterDeviceAsync(me.User, Convert.FromHexString(me.Device), req.Platform, req.Environment, req.Token, ct)),
                MaxTokenBodyBytes)).RequireRateLimiting(SocialRegistration.PushPolicy).RequireUtf8Charset();
        push.MapPost("/remove", (HttpContext http, PgRoomStore store, CancellationToken ct) =>
            With<RemoveToken>(http, ct, async (me, req) =>
                !ValidToken(req.Token) ? InvalidRequest() : Saved(await store.RemoveDeviceAsync(me.User, req.Token, ct)), MaxTokenBodyBytes)).RequireRateLimiting(SocialRegistration.PushPolicy).RequireUtf8Charset();
    }

    // ------------------------------------------------------------------ pedido

    private static async Task<IResult> With(HttpContext http, Func<RoomCaller, Task<IResult>> act)
    {
        if (Caller(http) is not { } me) return SocialEndpoints.Unauthorized();
        try { return await act(me); }
        // Outra transação segura uma das contas além do prazo (SEC-S1-82): nada mudou, e o app pode repetir.
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return ErrorResult(503, "ROOM_BUSY", "Não deu agora. Tente de novo.");
        }
    }

    private static async Task<IResult> With<T>(HttpContext http, CancellationToken ct, Func<RoomCaller, T, Task<IResult>> act,
        int maxBytes = MaxBodyBytes) where T : class
    {
        if (Caller(http) is not { } me) return SocialEndpoints.Unauthorized();
        return await ReadAsync<T>(http, ct, maxBytes) is { } req ? await With(http, _ => act(me, req)) : InvalidRequest();
    }

    // Em HTTP/2 um corpo pode vir sem Content-Length nem Transfer-Encoding: só lendo se sabe.
    private static async Task<IResult> WithoutBody(HttpContext http, Func<RoomCaller, Task<IResult>> act) =>
        http.Request.ContentLength > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding")
            || await http.Request.Body.ReadAsync(new byte[1], http.RequestAborted) > 0 ? InvalidRequest() : await With(http, act);

    /// <summary>Sem aparelho no JWT (token de tester) não há como garantir "um aparelho, uma conta" na sala.</summary>
    private static RoomCaller? Caller(HttpContext http) =>
        TryUser(http, out var user) && http.User.FindFirst(HubClaims.DeviceHash)?.Value is { Length: 2 * SHA256.HashSizeInBytes } device
            && device.All(char.IsAsciiHexDigit)
            ? new RoomCaller(user, device.ToUpperInvariant(), Auth.GuestAuthService.IpKeys(http.Connection.RemoteIpAddress).Network)
            : null;

    /// <summary>Código malformado não existe em sala nenhuma: a mesma resposta de código errado.</summary>
    private static string CodeOf(string raw) => SocialEndpoints.Code(raw) ?? "";

    private static bool Valid(Device d) => d switch
    {
        { Platform: "android", Environment: "production" } => ValidToken(d.Token),
        { Platform: "ios", Environment: "production" or "sandbox" } =>
            d.Token.Length is >= 64 and <= 200 && d.Token.Length % 2 == 0 && d.Token.All(char.IsAsciiHexDigit),
        _ => false,
    };

    private static bool ValidToken(string token) => token.Length is > 0 and <= 4096 && token.All(c => c is >= '!' and <= '~');

    // ------------------------------------------------------------------ resposta

    private static IResult Saved(bool saved) => saved ? Results.NoContent() : SocialEndpoints.Unauthorized();

    private static IResult Reply<T>((RoomStatus Status, T? Value) r) where T : class => Reply(r.Status, () => Results.Ok(r.Value));

    private static IResult ReplyStart((RoomStartFailure? Error, RoomView? Room) r) =>
        r.Error is null ? Results.Ok(r.Room) : r.Error.Status == RoomStatus.PrivateLossLimit
            ? Results.Json(new
            {
                error = new { code = "PRIVATE_LOSS_LIMIT", message = "Você atingiu o limite de perda em 24 h na sala de amigos." },
                limit = r.Error.Limit,
                retryAt = r.Error.RetryAt,
            }, statusCode: 409)
            : Reply(r.Error.Status, Results.NoContent);

    private static IResult Reply(RoomStatus status, Func<IResult> ok) => status switch
    {
        RoomStatus.Ok => ok(),
        RoomStatus.Suspended => SocialEndpoints.Suspended(),
        RoomStatus.NotFound => ErrorResult(404, "NOT_FOUND", "Esta sala ou este convite acabou."),
        RoomStatus.LeftForTable => Results.Json(new
        {
            error = new { code = "NOT_FOUND", message = "Você saiu da sala porque entrou em uma mesa.", reason = "LEFT_FOR_TABLE" },
        }, statusCode: 404),
        RoomStatus.AlreadyInRoom => ErrorResult(409, "ALREADY_IN_ROOM", "Você já está em uma sala."),
        RoomStatus.Seated => ErrorResult(409, "SEATED", "Saia da mesa primeiro."),
        RoomStatus.NotHost => ErrorResult(409, "NOT_HOST", "Só o anfitrião pode fazer isso."),
        RoomStatus.Full => ErrorResult(409, "ROOM_FULL", "A sala está cheia."),
        RoomStatus.NicknameRequired => ErrorResult(409, "NICKNAME_REQUIRED", "Escolha seu nick primeiro."),
        RoomStatus.RulesRequired => ErrorResult(409, "RULES_REQUIRED", "Aceite as regras de conduta."),
        RoomStatus.SameDevice => ErrorResult(409, "SAME_DEVICE", "Outra conta deste aparelho já está na sala."),
        RoomStatus.BlockedPresent => ErrorResult(409, "BLOCKED_PRESENT", "Há na sala alguém que você bloqueou."),
        RoomStatus.RoomChanged => ErrorResult(409, "ROOM_CHANGED", "A sala mudou. Confira quem está nela e tente de novo."),
        RoomStatus.NotEnoughPeople => ErrorResult(409, "NOT_ENOUGH_PEOPLE", "Ainda faltam pessoas para começar."),
        RoomStatus.StartFailed => ErrorResult(409, "START_FAILED", "Não deu para começar agora."),
        RoomStatus.StartOver => ErrorResult(409, "START_OVER", "Esta confirmação já terminou."),
        RoomStatus.MatchInProgress => ErrorResult(409, "MATCH_IN_PROGRESS", "Há uma partida em andamento."),
        RoomStatus.InsufficientBalance => ErrorResult(402, "INSUFFICIENT_BALANCE", "Você não tem 200 fichas."),
        RoomStatus.StoreAccountRequired => ErrorResult(403, "STORE_ACCOUNT_REQUIRED", "Salve sua conta no Google ou na Apple para jogar entre amigos."),
        RoomStatus.ChipDebt => ErrorResult(409, "CHIP_DEBT", "Você tem dívida de fichas em aberto."),
        RoomStatus.EntryNotAllowed => ErrorResult(403, "ENTRY_NOT_ALLOWED", "Você não pode entrar nesta partida agora."),
        RoomStatus.RateLimited => ErrorResult(429, "RATE_LIMITED", "Muitas tentativas. Tente mais tarde."),
        RoomStatus.NoRoomLeft => ErrorResult(503, "ROOMS_FULL", "Muitas salas abertas agora. Tente mais tarde."),
        RoomStatus.NotAvailable => ErrorResult(503, "NOT_AVAILABLE", "A partida privada não está disponível agora."),
        RoomStatus.RoomBusy => ErrorResult(503, "ROOM_BUSY", "Não deu agora. Tente de novo."),
        _ => SocialEndpoints.Unauthorized(),
    };
}
