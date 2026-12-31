using Npgsql;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

public sealed partial class PgSocialStore
{
    public Task<SocialStatus> RequestAsync(Guid user, string code, CancellationToken ct) =>
        WithPairAsync(user, "SELECT user_id FROM friend_codes WHERE code = @key", code, SocialStatus.InvalidCode,
            (pair, now) => pair.RequestAsync(now, limits), ct);

    public Task<SocialStatus> ChangeAsync(Guid user, SocialAction action, Guid id,
        bool byRequest = false, string? reason = null, CancellationToken ct = default)
    {
        // Só o destinatário pode usar um pedido para bloquear ou denunciar. O envio não dá acesso ao perfil.
        const string incoming = """
            SELECT sender FROM friend_requests WHERE id = @key AND recipient = @me AND NOT hidden AND expires_at > @now
            """;
        const string friendship = """
            SELECT CASE WHEN first_user = @me THEN second_user ELSE first_user END
              FROM friendships WHERE id = @key AND @me IN (first_user, second_user)
            """;
        var lookup = action switch
        {
            SocialAction.Cancel => "SELECT recipient FROM friend_requests WHERE id = @key AND sender = @me AND expires_at > @now",
            SocialAction.Decline or SocialAction.Accept => incoming,
            SocialAction.Unblock => "SELECT blocked FROM user_blocks WHERE id = @key AND blocker = @me",
            SocialAction.Block when byRequest => incoming + """

                UNION ALL
                SELECT CASE WHEN first_user = @me THEN second_user ELSE first_user END
                  FROM friendships WHERE request_id = @key AND accepted_by = @me
                """, // O aceite que acabou de ganhar a corrida não impede o bloqueio.
            SocialAction.Report when byRequest => incoming,
            _ => friendship,
        };
        return WithPairAsync(user, lookup, id, SocialStatus.NotFound,
            (pair, now) => pair.ChangeAsync(action, id, reason, now, limits), ct);
    }

    private async Task<SocialStatus> WithPairAsync<T>(Guid user, string lookup, T key, SocialStatus missing,
        Func<Pair, DateTimeOffset, Task<SocialStatus>> write, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Task<object?> Resolve(DateTimeOffset at) => ScalarAsync<object?>(conn, tx, lookup, ct,
            P("me", user), P("key", key), P("now", at));

        // A leitura sem trava só serve para saber quais contas travar. Depois reconfere código, vínculo e prazo.
        var other = await Resolve(clock.GetUtcNow()) as Guid?;
        await using var cmd = Command(conn, tx, """
            SELECT id, status FROM users WHERE id IN (@me, @other) ORDER BY id FOR NO KEY UPDATE
            """, P("me", user), P("other", other ?? user));
        bool active = false, peerActive = false;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                if (r.GetGuid(0) == user) active = r.GetString(1) == "active";
                else peerActive = r.GetString(1) == "active";
            }
        }
        if (!active) return SocialStatus.Unauthorized;
        if (other == user) return SocialStatus.Self;
        var now = clock.GetUtcNow();
        if (other == null || !peerActive || !other.Equals(await Resolve(now))) return missing;
        var result = await write(new Pair(conn, tx, user, other.Value, ct), now);
        await tx.CommitAsync(ct);
        return result;
    }

    private sealed class Pair(NpgsqlConnection conn, NpgsqlTransaction tx, Guid me, Guid peer, CancellationToken ct)
    {
        private Task<int> Exec(string sql, params NpgsqlParameter[] args) =>
            ExecAsync(conn, tx, sql, ct, [P("me", me), P("peer", peer), .. args]);

        private Task<T> Read<T>(string sql, params NpgsqlParameter[] args) =>
            ScalarAsync<T>(conn, tx, sql, ct, [P("me", me), P("peer", peer), .. args]);

        private const string Friendship = "first_user = least(@me, @peer) AND second_user = greatest(@me, @peer)";
        private const string Requests = "(sender = @me AND recipient = @peer OR sender = @peer AND recipient = @me)";

        private Task<bool> FriendsFull(Guid user, int max) => Read<bool>(
            "SELECT count(*) >= @max FROM friendships WHERE @user IN (first_user, second_user)", P("user", user), P("max", max));

        public async Task<SocialStatus> RequestAsync(DateTimeOffset now, SocialLimits limits)
        {
            if (await Read<bool>("SELECT EXISTS (SELECT FROM user_blocks WHERE blocker = @me AND blocked = @peer)"))
                return SocialStatus.BlockedByYou;
            if (await Read<bool>("SELECT EXISTS (SELECT FROM friendships WHERE " + Friendship + ")"))
                return SocialStatus.AlreadyFriends;

            await Exec("DELETE FROM friend_requests WHERE " + Requests + " AND expires_at <= @now", P("now", now));
            if (await Read<bool>("SELECT EXISTS (SELECT FROM friend_requests WHERE sender = @me AND recipient = @peer)"))
                return SocialStatus.Pending;
            if (await FriendsFull(me, limits.Friends)) return SocialStatus.Full;

            var hidden = await Read<bool>("SELECT EXISTS (SELECT FROM user_blocks WHERE blocker = @peer AND blocked = @me)")
                || await FriendsFull(peer, limits.Friends);
            if (!hidden && await Read<object?>("""
                SELECT id FROM friend_requests WHERE sender = @peer AND recipient = @me AND NOT hidden
                """) is Guid crossed)
                return await BefriendAsync(crossed, now);

            // O teto do remetente inclui todos os pedidos, mesmo recusados, bloqueados ou não entregues.
            if (await Read<bool>("SELECT count(*) >= @max FROM friend_requests WHERE sender = @me AND expires_at > @now",
                P("max", limits.Outgoing), P("now", now))) return SocialStatus.Full;

            hidden |= await Read<bool>("""
                SELECT count(*) >= @max FROM friend_requests WHERE recipient = @peer AND NOT hidden AND expires_at > @now
                """, P("max", limits.Incoming), P("now", now));
            await Exec("""
                INSERT INTO friend_requests(sender, recipient, created_at, expires_at, hidden)
                VALUES (@me, @peer, @now, @expires, @hidden)
                """, P("now", now), P("expires", now.AddDays(30)), P("hidden", hidden));
            return SocialStatus.Pending;
        }

        private async Task<SocialStatus> BefriendAsync(Guid request, DateTimeOffset now)
        {
            await Exec("DELETE FROM friend_requests WHERE " + Requests);
            await Exec("""
                INSERT INTO friendships(first_user, second_user, created_at, request_id, accepted_by)
                VALUES (least(@me, @peer), greatest(@me, @peer), @now, @id, @me)
                """, P("now", now), P("id", request));
            return SocialStatus.Friends;
        }

        public async Task<SocialStatus> ChangeAsync(SocialAction action, Guid id, string? reason, DateTimeOffset now, SocialLimits limits)
        {
            switch (action)
            {
                case SocialAction.Accept:
                    if (await FriendsFull(me, limits.Friends)) return SocialStatus.Full;
                    if (await FriendsFull(peer, limits.Friends)) return SocialStatus.Pending;
                    return await BefriendAsync(id, now);
                case SocialAction.Decline:
                    await Exec("UPDATE friend_requests SET hidden = true WHERE id = @id", P("id", id));
                    break;
                case SocialAction.Cancel:
                    await Exec("DELETE FROM friend_requests WHERE id = @id", P("id", id));
                    break;
                case SocialAction.Remove:
                    await Exec("DELETE FROM friendships WHERE id = @id", P("id", id));
                    break;
                case SocialAction.Block:
                    if (await Read<bool>("SELECT count(*) >= @max FROM user_blocks WHERE blocker = @me", P("max", limits.Blocks)))
                        return SocialStatus.Full;
                    await Exec("DELETE FROM friendships WHERE " + Friendship);
                    await Exec("DELETE FROM friend_requests WHERE sender = @me AND recipient = @peer");
                    await Exec("UPDATE friend_requests SET hidden = true WHERE sender = @peer AND recipient = @me");
                    await Exec("INSERT INTO user_blocks(blocker, blocked, created_at) VALUES (@me, @peer, @now)", P("now", now));
                    break;
                case SocialAction.Unblock:
                    await Exec("DELETE FROM user_blocks WHERE id = @id", P("id", id));
                    break;
                case SocialAction.Report:
                    await Exec("""
                        INSERT INTO social_reports(reporter, subject, nickname, reason, created_at)
                        SELECT @me, @peer, coalesce(nickname, display_name), @reason, @now FROM users WHERE id = @peer
                          AND NOT EXISTS (SELECT FROM social_reports
                            WHERE reporter = @me AND subject = @peer AND created_at > @since)
                        """, P("reason", reason!), P("now", now), P("since", now.AddHours(-24)));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
            return SocialStatus.Ok;
        }
    }
}
