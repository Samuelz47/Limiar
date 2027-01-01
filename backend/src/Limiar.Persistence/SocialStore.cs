using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Npgsql;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

public sealed record SocialLimits(int Friends = 100, int Outgoing = 20, int Incoming = 50, int Blocks = 200,
    int NicknameHours = 24, int HistoryDays = 30, int PreviousNicknameDays = 7, int PairRequestsPerDay = 3, bool Rooms = false);

public sealed record NicknameInfo(string? Nickname, long? NextChangeAt);
public sealed record Friend(Guid FriendId, string? Nickname, string AvatarSku, long Since, string? PreviousNickname,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Muted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Online = null);
public sealed record IncomingRequest(Guid RequestId, string? Nickname, string AvatarSku, bool SimilarToFriend, long CreatedAt);
public sealed record OutgoingRequest(Guid RequestId, long CreatedAt, long ExpiresAt);
public sealed record Block(Guid BlockId, string? Nickname, long Since);
public sealed record FriendList(string Code, List<Friend> Friends, List<IncomingRequest> Incoming,
    List<OutgoingRequest> Outgoing, List<Block> Blocked);

public enum SocialStatus
{
    Ok, Unauthorized, NotFound, InvalidCode, Self, AlreadyFriends, BlockedByYou, Full, Pending, Friends,
    NicknameNotAllowed, NicknameCooldown, NicknameRequired, RulesRequired, Suspended,
}

public enum RelationKind { Request, Friend, Block, Member }
public enum SocialAction { Accept, Decline, Cancel, Remove, Block, Unblock, Report, Mute, Unmute }

/// <summary>03 §3.10. Os ids de conta nunca entram nos tipos que a api devolve.</summary>
public interface INicknamePolicy
{
    bool Allowed(string value, string ownName);
    string SimilarityKey(string value);
}

public sealed partial class PgSocialStore(NpgsqlDataSource db, SocialLimits limits, TimeProvider clock, INicknamePolicy policy)
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>
    /// Social suspenso pelo PO (03 §3.10.10). Amigo e bloqueado continuam na lista, sem sinal da punição, para a vítima poder agir
    /// (SEC-S1-54); só o pedido recebido some enquanto durar.
    /// </summary>
    private const string Suspended = "coalesce(u.social_suspended_until > @now, false)";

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
        bool rulesAccepted, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = Command(conn, tx, $"""
            SELECT nickname, nickname_next_change_at, rules_accepted_at, display_name, {Suspended} FROM users u
            WHERE id = @u AND status = 'active' FOR NO KEY UPDATE
            """, P("u", user), P("now", clock.GetUtcNow()));
        NicknameInfo current;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return (SocialStatus.Unauthorized, null);
            current = ReadNickname(r);
            if (r.GetBoolean(4)) return (SocialStatus.Suspended, null);
            if (nickname == current.Nickname) return (SocialStatus.Ok, current);
            if (nickname != null && r.IsDBNull(2) && !rulesAccepted) return (SocialStatus.RulesRequired, null);
            if (nickname != null && !policy.Allowed(nickname, r.GetString(3))) return (SocialStatus.NicknameNotAllowed, null);
        }

        if (nickname != null)
        {
            await using var erased = Command(conn, tx, "SELECT public.limiar_nickname_was_erased(@u, @n)", P("u", user), P("n", nickname));
            if (await erased.ExecuteScalarAsync(ct) is true) return (SocialStatus.NicknameNotAllowed, null);
        }

        var now = clock.GetUtcNow();
        if (nickname != null && current.NextChangeAt > now.ToUnixTimeMilliseconds())
            return (SocialStatus.NicknameCooldown, current);

        var next = now.AddHours(limits.NicknameHours);
        await ExecAsync(conn, tx, """
            UPDATE users SET
              previous_nickname = coalesce(nickname, previous_nickname),
              previous_nickname_until = CASE WHEN nickname IS NOT NULL THEN @until ELSE previous_nickname_until END,
              nickname = @n, rules_accepted_at = coalesce(rules_accepted_at, @now),
              nickname_next_change_at = CASE WHEN @n IS NULL THEN nickname_next_change_at ELSE @next END
            WHERE id = @u
            """, ct, P("u", user), new NpgsqlParameter("n", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)nickname ?? DBNull.Value },
            P("now", now), P("next", next), P("until", now.AddDays(limits.PreviousNicknameDays)));
        if (nickname != null) current = new(nickname, next.ToUnixTimeMilliseconds());
        await tx.CommitAsync(ct);
        return (SocialStatus.Ok, current with { Nickname = nickname });
    }

    public async Task<string?> RotateAsync(Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        // Uma rotação pode encerrar vários pedidos. Trava todos os remetentes junto com o dono, em ordem.
        while (true)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var now = clock.GetUtcNow();
            const string senders = "SELECT sender FROM friend_requests WHERE recipient = @u AND NOT hidden AND expires_at > @now";
            var locked = new List<Guid>();
            await using var cmd = Command(conn, tx, $"""
                SELECT id, status FROM users WHERE id = @u OR id IN ({senders}) ORDER BY id FOR NO KEY UPDATE
                """, P("u", user), P("now", now));
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                {
                    var id = r.GetGuid(0);
                    if (id == user && r.GetString(1) != "active") return null;
                    locked.Add(id);
                }
            }
            if (!locked.Contains(user)) return null;
            if (await ScalarAsync<bool>(conn, tx, $"SELECT EXISTS ({senders} AND NOT (sender = ANY(@locked)))",
                ct, P("u", user), P("now", now), P("locked", locked.ToArray()))) continue;

            var code = await CodeAsync(conn, tx, user, true, ct);
            await ExecAsync(conn, tx, """
                WITH closed AS (
                  UPDATE friend_requests SET hidden = true, rotated = true WHERE recipient = @u AND NOT hidden AND expires_at > @now RETURNING id)
                UPDATE social_history SET expires_at = @until WHERE owner = @u AND relation_id IN (SELECT id FROM closed)
                """, ct, P("u", user), P("now", now), P("until", now.AddDays(limits.HistoryDays)));
            await tx.CommitAsync(ct);
            return code;
        }
    }

    private static async Task<bool> LockActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid user, CancellationToken ct) =>
        await ScalarAsync<object?>(conn, tx, "SELECT status FROM users WHERE id = @u FOR NO KEY UPDATE", ct, P("u", user)) is "active";

    private static async Task<string> CodeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid user, bool rotate, CancellationToken ct)
    {
        var previous = await ScalarAsync<string?>(conn, tx, "SELECT code FROM friend_codes WHERE user_id = @u", ct, P("u", user));
        if (!rotate && previous != null) return previous;

        // Cada símbolo dá cinco bits uniformes. Uma colisão no UNIQUE só descarta a tentativa.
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

    public async Task<FriendList?> ListAsync(Guid user, CancellationToken ct, Func<Guid, bool?>? readPresence = null)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (!await LockActiveAsync(conn, tx, user, ct)) return null;
        var list = new FriendList(await CodeAsync(conn, tx, user, false, ct), [], [], [], []);
        // Pedido enviado inclui os ocultos. Nem o nome nem o avatar do destinatário são lidos.
        await using var cmd = Command(conn, tx, $"""
            SELECT f.id, u.nickname, coalesce(c.sku, 'avatar_fox'), f.created_at,
                   CASE WHEN u.previous_nickname_until > @now AND f.created_at <= u.previous_nickname_until - @duration
                        THEN u.previous_nickname END,
                   EXISTS (SELECT FROM social_mutes m WHERE m.owner = @u AND m.peer = u.id), u.id
              FROM friendships f JOIN users u ON u.id = CASE WHEN f.first_user = @u THEN f.second_user ELSE f.first_user END
              LEFT JOIN user_equipped e ON e.user_id = u.id LEFT JOIN cosmetics c ON c.id = e.avatar_id
             WHERE @u IN (f.first_user, f.second_user) AND u.status = 'active' ORDER BY f.created_at, f.id;
            SELECT r.id, u.nickname, coalesce(c.sku, 'avatar_fox'), r.created_at
              FROM friend_requests r JOIN users u ON u.id = r.sender
              LEFT JOIN user_equipped e ON e.user_id = u.id LEFT JOIN cosmetics c ON c.id = e.avatar_id
             WHERE r.recipient = @u AND NOT r.hidden AND r.expires_at > @now AND u.status = 'active' AND NOT {Suspended} ORDER BY r.created_at, r.id;
            SELECT r.id, r.created_at, r.expires_at FROM friend_requests r
             WHERE r.sender = @u AND r.expires_at > @now ORDER BY r.created_at, r.id;
            SELECT b.id, u.nickname, b.created_at FROM user_blocks b JOIN users u ON u.id = b.blocked
             WHERE b.blocker = @u AND u.status = 'active' ORDER BY b.created_at, b.id
            """, P("u", user), P("now", clock.GetUtcNow()), P("duration", TimeSpan.FromDays(limits.PreviousNicknameDays)));
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            string? Nick(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            while (await r.ReadAsync(ct))
                list.Friends.Add(new(r.GetGuid(0), Nick(1), r.GetString(2), Millis(r, 3), Nick(4),
                    limits.Rooms ? r.GetBoolean(5) : null, readPresence?.Invoke(r.GetGuid(6))));
            var names = list.Friends.Where(f => f.Nickname != null).Select(f => policy.SimilarityKey(f.Nickname!)).ToHashSet();
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct))
                list.Incoming.Add(new(r.GetGuid(0), Nick(1), r.GetString(2),
                    Nick(1) is { } n && names.Contains(policy.SimilarityKey(n)), Millis(r, 3)));
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct)) list.Outgoing.Add(new(r.GetGuid(0), Millis(r, 1), Millis(r, 2)));
            await r.NextResultAsync(ct);
            while (await r.ReadAsync(ct)) list.Blocked.Add(new(r.GetGuid(0), Nick(1), Millis(r, 2)));
        }
        await tx.CommitAsync(ct);
        return list;
    }
}
