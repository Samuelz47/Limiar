using System.Security.Cryptography;
using Npgsql;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

public sealed record SocialLimits(int Friends = 100, int Outgoing = 20, int Incoming = 50, int Blocks = 200,
    int NicknameHours = 24);

public sealed record NicknameInfo(string? Nickname, long? NextChangeAt);
public sealed record Friend(Guid FriendId, string Nickname, string AvatarSku, long Since);
public sealed record IncomingRequest(Guid RequestId, string Nickname, string AvatarSku, long CreatedAt);
public sealed record OutgoingRequest(Guid RequestId, long CreatedAt, long ExpiresAt);
public sealed record Block(Guid BlockId, string Nickname, long Since);
public sealed record FriendList(string Code, List<Friend> Friends, List<IncomingRequest> Incoming,
    List<OutgoingRequest> Outgoing, List<Block> Blocked);

public enum SocialStatus
{
    Ok, Unauthorized, NotFound, InvalidCode, Self, AlreadyFriends, BlockedByYou, Full, Pending, Friends,
    NicknameNotAllowed, NicknameCooldown,
}

public enum SocialAction { Accept, Decline, Cancel, Remove, Block, Unblock, Report }

/// <summary>03 §3.10. Os ids de conta nunca entram nos tipos que a api devolve.</summary>
public sealed partial class PgSocialStore(NpgsqlDataSource db, SocialLimits limits, TimeProvider clock)
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public async Task<NicknameInfo?> GetNicknameAsync(Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, """
            SELECT nickname, nickname_next_change_at FROM users WHERE id = @u AND status = 'active'
            """, P("u", user));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadNickname(r) : null;
    }

    private static NicknameInfo ReadNickname(NpgsqlDataReader r) =>
        new(r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : Millis(r, 1));

    private static long Millis(NpgsqlDataReader r, int i) => r.GetFieldValue<DateTimeOffset>(i).ToUnixTimeMilliseconds();

    public async Task<(SocialStatus Status, NicknameInfo? Info)> SetNicknameAsync(Guid user, string? nickname,
        Func<string, string, bool> allowed, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = Command(conn, tx, """
            SELECT nickname, nickname_next_change_at, display_name FROM users
            WHERE id = @u AND status = 'active' FOR NO KEY UPDATE
            """, P("u", user));
        NicknameInfo current;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return (SocialStatus.Unauthorized, null);
            current = ReadNickname(r);
            if (nickname == current.Nickname) return (SocialStatus.Ok, current);
            if (nickname != null && !allowed(nickname, r.GetString(2))) return (SocialStatus.NicknameNotAllowed, null);
        }

        var now = clock.GetUtcNow();
        if (nickname != null && current.NextChangeAt > now.ToUnixTimeMilliseconds())
            return (SocialStatus.NicknameCooldown, current);

        if (nickname == null)
            await ExecAsync(conn, tx, "UPDATE users SET nickname = NULL WHERE id = @u", ct, P("u", user));
        else
        {
            var next = now.AddHours(limits.NicknameHours);
            await ExecAsync(conn, tx, "UPDATE users SET nickname = @n, nickname_next_change_at = @next WHERE id = @u",
                ct, P("u", user), P("n", nickname), P("next", next));
            current = new(nickname, next.ToUnixTimeMilliseconds());
        }
        await tx.CommitAsync(ct);
        return (SocialStatus.Ok, current with { Nickname = nickname });
    }

    public async Task<string?> RotateAsync(Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (!await LockActiveAsync(conn, tx, user, ct)) return null;
        var code = await CodeAsync(conn, tx, user, true, ct);
        await tx.CommitAsync(ct);
        return code;
    }

    private static async Task<bool> LockActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid user, CancellationToken ct) =>
        await ScalarAsync<object?>(conn, tx, "SELECT status FROM users WHERE id = @u FOR NO KEY UPDATE", ct, P("u", user)) is "active";

    private static async Task<string> CodeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid user, bool rotate, CancellationToken ct)
    {
        var previous = await ScalarAsync<string?>(conn, tx, "SELECT code FROM friend_codes WHERE user_id = @u", ct, P("u", user));
        if (!rotate && previous != null) return previous;

        // Cada byte dá cinco bits uniformes. Uma colisão no UNIQUE só descarta a tentativa.
        await tx.SaveAsync("code", ct);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var code = RandomNumberGenerator.GetString(Alphabet, 10);
            if (code == previous) continue;
            try
            {
                await ExecAsync(conn, tx, """
                    INSERT INTO friend_codes(user_id, code) VALUES (@u, @code)
                    ON CONFLICT (user_id) DO UPDATE SET code = excluded.code
                    """, ct, P("u", user), P("code", code));
                return code;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                await tx.RollbackAsync("code", ct);
            }
        }
        throw new InvalidOperationException("Não foi possível gerar um código de amigo.");
    }

    public async Task<FriendList?> ListAsync(Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (!await LockActiveAsync(conn, tx, user, ct)) return null;
        var list = new FriendList(await CodeAsync(conn, tx, user, false, ct), [], [], [], []);
        // Pedido enviado inclui os ocultos. Nem o nome nem o avatar do destinatário são lidos.
        await using var cmd = Command(conn, tx, """
            SELECT f.id, coalesce(u.nickname, u.display_name), coalesce(c.sku, 'avatar_fox'), f.created_at
              FROM friendships f JOIN users u ON u.id = CASE WHEN f.first_user = @u THEN f.second_user ELSE f.first_user END
              LEFT JOIN user_equipped e ON e.user_id = u.id LEFT JOIN cosmetics c ON c.id = e.avatar_id
             WHERE @u IN (f.first_user, f.second_user) AND u.status = 'active' ORDER BY f.created_at, f.id;
            SELECT r.id, coalesce(u.nickname, 'Jogador'), coalesce(c.sku, 'avatar_fox'), r.created_at
              FROM friend_requests r JOIN users u ON u.id = r.sender
              LEFT JOIN user_equipped e ON e.user_id = u.id LEFT JOIN cosmetics c ON c.id = e.avatar_id
             WHERE r.recipient = @u AND NOT r.hidden AND r.expires_at > @now AND u.status = 'active' ORDER BY r.created_at, r.id;
            SELECT r.id, r.created_at, r.expires_at FROM friend_requests r JOIN users u ON u.id = r.recipient
             WHERE r.sender = @u AND r.expires_at > @now AND u.status = 'active' ORDER BY r.created_at, r.id;
            SELECT b.id, coalesce(u.nickname, 'Jogador'), b.created_at FROM user_blocks b JOIN users u ON u.id = b.blocked
             WHERE b.blocker = @u AND u.status = 'active' ORDER BY b.created_at, b.id
            """, P("u", user), P("now", clock.GetUtcNow()));
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct)) list.Friends.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), Millis(r, 3)));
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct)) list.Incoming.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), Millis(r, 3)));
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct)) list.Outgoing.Add(new(r.GetGuid(0), Millis(r, 1), Millis(r, 2)));
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct)) list.Blocked.Add(new(r.GetGuid(0), r.GetString(1), Millis(r, 2)));
        }
        await tx.CommitAsync(ct);
        return list;
    }
}
