using Npgsql;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

public sealed partial class PgSocialStore
{
    private const string Incoming = """
        SELECT sender FROM friend_requests WHERE id = @key AND recipient = @me AND NOT hidden AND expires_at > @now
        """;
    internal const string FriendLookup = """
        SELECT CASE WHEN first_user = @me THEN second_user ELSE first_user END
          FROM friendships WHERE id = @key AND @me IN (first_user, second_user)
        """;
    private const string BlockLookup = "SELECT blocked FROM user_blocks WHERE id = @key AND blocker = @me";

    public Task<SocialStatus> RequestAsync(Guid user, string code, CancellationToken ct) =>
        WithPairAsync(user, "SELECT user_id FROM friend_codes WHERE code = @key", code, null,
            pair => pair.RequestAsync(), ct);

    public Task<SocialStatus> ChangeAsync(Guid user, SocialAction action, RelationKind kind, Guid id,
        string? reason = null, CancellationToken ct = default)
    {
        // Só um pedido entregue gera o direito de bloquear/denunciar, exclusivo de quem recebeu.
        var lookup = (action, kind) switch
        {
            (SocialAction.Cancel, RelationKind.Request) => """
                SELECT coalesce(recipient, sender) FROM friend_requests WHERE id = @key AND sender = @me AND expires_at > @now
                """,
            (SocialAction.Decline or SocialAction.Accept, RelationKind.Request) => Incoming,
            (SocialAction.Unblock or SocialAction.Report, RelationKind.Block) => BlockLookup,
            (SocialAction.Remove or SocialAction.Mute or SocialAction.Unmute, RelationKind.Friend) => FriendLookup,
            // Quem esteve na mesma sala de espera, mesmo depois de sair (03 §3.11.2, SEC-S1-52).
            (SocialAction.Block or SocialAction.Report, RelationKind.Member) => """
                SELECT peer FROM room_encounters WHERE owner = @me AND member_id = @key AND expires_at > @now
                """,
            (SocialAction.Block or SocialAction.Report, RelationKind.Request) => """
                SELECT peer FROM social_history WHERE owner = @me AND relation_id = @key AND request AND expires_at > @now
                """,
            (SocialAction.Block or SocialAction.Report, RelationKind.Friend) => FriendLookup + """

                UNION ALL
                SELECT peer FROM social_history WHERE owner = @me AND relation_id = @key AND NOT request AND expires_at > @now
                """,
            _ => null,
        };
        if (lookup == null) return Task.FromResult(SocialStatus.NotFound);
        return WithPairAsync(user, lookup, id, action, pair => pair.ChangeAsync(action, id, reason), ct);
    }

    private async Task<SocialStatus> WithPairAsync<T>(Guid user, string lookup, T key, SocialAction? action,
        Func<Pair, Task<SocialStatus>> write, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Task<object?> Resolve(DateTimeOffset at) => ScalarAsync<object?>(conn, tx, lookup, ct,
            P("me", user), P("key", key), P("now", at));

        // A primeira consulta só descobre a ordem das travas. Na segunda, o código ou o id pode ter caducado.
        var other = await Resolve(clock.GetUtcNow()) as Guid?;
        await using var cmd = Command(conn, tx, $"""
            SELECT id, status, nickname IS NOT NULL, {Suspended} FROM users u WHERE id IN (@me, @other) ORDER BY id FOR NO KEY UPDATE
            """, P("me", user), P("other", other ?? user), P("now", clock.GetUtcNow()));
        bool active = false, named = false, suspended = false, peerActive = false, peerSuspended = false;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                if (r.GetGuid(0) == user)
                {
                    active = r.GetString(1) == "active";
                    named = r.GetBoolean(2);
                    suspended = r.GetBoolean(3);
                }
                else
                {
                    peerActive = r.GetString(1) == "active";
                    peerSuspended = r.GetBoolean(3);
                }
            }
        }
        if (!active) return SocialStatus.Unauthorized;
        // Antes de olhar o código ou o id: quem está suspenso não usa a recusa para testar nada. Remover, bloquear e denunciar seguem.
        if (suspended && action is (null or SocialAction.Accept)) return SocialStatus.Suspended;
        var now = clock.GetUtcNow();
        var confirmed = await Resolve(now) as Guid?;
        if (action == null && !named) return SocialStatus.NicknameRequired;
        if (other == null || confirmed != other)
            return action == null ? SocialStatus.InvalidCode : SocialStatus.NotFound;
        if (action == null && other == user) return SocialStatus.Self;
        if (!peerActive && action is not (null or SocialAction.Cancel)) return SocialStatus.NotFound;
        // A vítima remove, bloqueia e denuncia quem está com o social suspenso (SEC-S1-54). O pedido dele está fora da lista, então
        // aceitar e recusar dão o 404 de qualquer pedido que sumiu: um 204 aqui revelaria a suspensão (SEC-S1-59).
        if (peerSuspended && action is (SocialAction.Accept or SocialAction.Decline)) return SocialStatus.NotFound;
        if (action == SocialAction.Accept && !named) return SocialStatus.NicknameRequired;

        var result = await write(new Pair(conn, tx, user, other.Value, peerActive, peerSuspended, now, limits, ct));
        await tx.CommitAsync(ct);
        return result;
    }

    private sealed class Pair(NpgsqlConnection conn, NpgsqlTransaction tx, Guid me, Guid peer, bool peerActive,
        bool peerSuspended, DateTimeOffset now, SocialLimits limits, CancellationToken ct)
    {
        private NpgsqlParameter[] Args(params NpgsqlParameter[] args) =>
            [P("me", me), P("peer", peer), P("now", now), P("until", now.AddDays(limits.HistoryDays)), .. args];

        private Task<int> Exec(string sql, params NpgsqlParameter[] args) => ExecAsync(conn, tx, sql, ct, Args(args));
        private Task<T> Read<T>(string sql) => ScalarAsync<T>(conn, tx, sql, ct, Args());

        private const string Requests = "(sender = @me AND recipient = @peer OR sender = @peer AND recipient = @me)";

        public async Task<SocialStatus> RequestAsync()
        {
            // Uma consulta para todos os destinos. Inclui os recibos ocultos no teto de quem enviou.
            await using var cmd = Command(conn, tx, """
                SELECT EXISTS (SELECT FROM user_blocks WHERE blocker = @me AND blocked = @peer),
                       EXISTS (SELECT FROM user_blocks WHERE blocker = @peer AND blocked = @me),
                       EXISTS (SELECT FROM friendships WHERE first_user = least(@me, @peer) AND second_user = greatest(@me, @peer)),
                       EXISTS (SELECT FROM social_history WHERE owner = @peer AND peer = @me AND refused AND expires_at > @now),
                       EXISTS (SELECT FROM friend_requests WHERE sender = @me AND address = c.address AND expires_at > @now),
                       EXISTS (SELECT FROM friend_requests WHERE sender = @peer AND recipient = @me AND NOT hidden AND expires_at > @now),
                       (SELECT count(*) FROM friendships WHERE @me IN (first_user, second_user)),
                       (SELECT count(*) FROM friendships WHERE @peer IN (first_user, second_user)),
                       (SELECT count(*) FROM friend_requests WHERE sender = @me AND expires_at > @now),
                       (SELECT count(*) FROM friend_requests WHERE sender = @peer AND expires_at > @now),
                       (SELECT count(*) FROM friend_requests WHERE recipient = @peer AND NOT hidden AND expires_at > @now),
                       (SELECT count(*) FROM social_history WHERE owner = @peer AND peer = @me AND request AND created_at > @day),
                       address FROM friend_codes c WHERE user_id = @peer
                """, Args(P("day", now.AddHours(-24))));
            Guid address;
            bool hidden, crossed, repeated;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return SocialStatus.InvalidCode;
                if (r.GetBoolean(0)) return SocialStatus.BlockedByYou;
                if (r.GetBoolean(2) && peerActive) return SocialStatus.AlreadyFriends;
                var outgoing = r.GetInt64(8);
                // O teto de pedidos visíveis conta pelo par de contas: cancelar ou trocar de código não o zera (SEC-S1-43).
                hidden = !peerActive || peerSuspended || r.GetBoolean(1) || r.GetBoolean(3) ||
                    r.GetInt64(7) + r.GetInt64(9) >= limits.Friends || r.GetInt64(10) >= limits.Incoming ||
                    r.GetInt64(11) >= limits.PairRequestsPerDay;
                repeated = r.GetBoolean(4);
                if (!repeated && r.GetInt64(6) + outgoing >= limits.Friends) return SocialStatus.Full;
                crossed = peerActive && !peerSuspended && r.GetBoolean(5) && !r.GetBoolean(1);
                if (!repeated && !crossed && outgoing >= limits.Outgoing) return SocialStatus.Full;
                address = r.GetGuid(12);
            }

            if (repeated)
            {
                // Só o que a troca de código ocultou volta, e com o mesmo id e prazo: quem pediu não vê diferença (SEC-S1-44).
                await Exec("""
                    WITH reopened AS (
                      UPDATE friend_requests SET hidden = false, rotated = false
                       WHERE sender = @me AND recipient = @peer AND rotated AND expires_at > @now AND NOT @hidden
                      RETURNING id, expires_at)
                    INSERT INTO social_history(owner, peer, relation_id, request, refused, created_at, expires_at)
                    SELECT @peer, @me, id, true, false, @now, expires_at + @history FROM reopened
                    ON CONFLICT (owner, relation_id) DO UPDATE SET expires_at = excluded.expires_at
                    """, P("hidden", hidden), P("history", TimeSpan.FromDays(limits.HistoryDays)));
                return SocialStatus.Pending;
            }

            await Exec("UPDATE social_history SET refused = false WHERE owner = @me AND peer = @peer AND refused");
            if (crossed) return await BefriendAsync();

            // Conta inativa recebe só o pedido oculto, com o destinatário gravado para as limpezas o acharem (SEC-S1-41).
            await Exec("DELETE FROM friend_requests WHERE sender = @me AND address = @a AND expires_at <= @now", P("a", address));
            await Exec("""
                WITH sent AS (
                  INSERT INTO friend_requests(sender, recipient, address, created_at, expires_at, hidden, rotated)
                  VALUES (@me, @peer, @a, @now, @expires, @hidden, false) RETURNING id)
                INSERT INTO social_history(owner, peer, relation_id, request, refused, created_at, expires_at)
                SELECT @peer, @me, id, true, false, @now, @end FROM sent WHERE NOT @hidden
                """, P("a", address), P("hidden", hidden),
                P("expires", now.AddDays(30)), P("end", now.AddDays(30 + limits.HistoryDays)));
            return SocialStatus.Pending;
        }

        private async Task<SocialStatus> BefriendAsync()
        {
            await Exec("""
                UPDATE social_history SET expires_at = @until WHERE owner = @me AND relation_id IN
                  (SELECT id FROM friend_requests WHERE sender = @peer AND recipient = @me AND NOT hidden AND expires_at > @now)
                """);
            await Exec("DELETE FROM friend_requests WHERE " + Requests);
            await Exec("""
                INSERT INTO friendships(first_user, second_user, created_at)
                VALUES (least(@me, @peer), greatest(@me, @peer), @now)
                """);
            return SocialStatus.Friends;
        }

        /// <summary>
        /// Encerra a amizade e apaga o pedido oculto que um dos dois tenha feito enquanto o outro estava inativo: ele ocuparia vaga e
        /// impediria readicionar (SEC-S1-56). Igual ao remover e ao bloquear, para não revelar o bloqueio. Pedido entregue não convive
        /// com amizade, então nada que conte no teto do par (SEC-S1-43) sai.
        /// </summary>
        private async Task EndFriendship(bool refused)
        {
            if (await CloseFriendship(refused) > 0) await Exec("DELETE FROM friend_requests WHERE " + Requests);
        }

        private Task<int> CloseFriendship(bool refused) => Exec("""
            WITH ended AS (
              DELETE FROM friendships WHERE first_user = least(@me, @peer) AND second_user = greatest(@me, @peer) RETURNING id)
            INSERT INTO social_history(owner, peer, relation_id, request, refused, created_at, expires_at)
            SELECT @me, @peer, id, false, @refused, @now, @until FROM ended
            UNION ALL SELECT @peer, @me, id, false, false, @now, @until FROM ended
            """, P("refused", refused));

        public async Task<SocialStatus> ChangeAsync(SocialAction action, Guid id, string? reason)
        {
            switch (action)
            {
                case SocialAction.Accept:
                    if (await Read<long>("""
                        SELECT (SELECT count(*) FROM friendships WHERE @me IN (first_user, second_user))
                             + (SELECT count(*) FROM friend_requests WHERE sender = @me AND expires_at > @now)
                        """) >= limits.Friends) return SocialStatus.Full;
                    return await BefriendAsync();
                case SocialAction.Decline:
                    await Exec("UPDATE social_history SET refused = true, expires_at = @until WHERE owner = @me AND relation_id = @id", P("id", id));
                    await Exec("UPDATE friend_requests SET hidden = true WHERE id = @id", P("id", id));
                    break;
                case SocialAction.Cancel:
                    await Exec("""
                        WITH canceled AS (DELETE FROM friend_requests WHERE id = @id RETURNING hidden)
                        UPDATE social_history SET expires_at = @until WHERE owner = @peer AND relation_id = @id
                          AND EXISTS (SELECT FROM canceled WHERE NOT hidden)
                        """, P("id", id));
                    break;
                case SocialAction.Remove:
                    await EndFriendship(true);
                    break;
                case SocialAction.Block:
                    if (!await Read<bool>("SELECT EXISTS (SELECT FROM user_blocks WHERE blocker = @me AND blocked = @peer)"))
                    {
                        if (await Read<long>("SELECT count(*) FROM user_blocks WHERE blocker = @me") >= limits.Blocks)
                            return SocialStatus.Full;
                        await EndFriendship(false);
                        await Exec("""
                            UPDATE social_history SET expires_at = @until WHERE relation_id IN
                              (SELECT id FROM friend_requests WHERE NOT hidden AND expires_at > @now AND
                                (sender = @me AND recipient = @peer OR sender = @peer AND recipient = @me))
                            """);
                        await Exec("DELETE FROM friend_requests WHERE sender = @me AND recipient = @peer");
                        await Exec("UPDATE friend_requests SET hidden = true, rotated = false WHERE sender = @peer AND recipient = @me");
                        await Exec("INSERT INTO user_blocks(blocker, blocked, created_at) VALUES (@me, @peer, @now)");
                    }
                    break;
                case SocialAction.Unblock:
                    await Exec("DELETE FROM user_blocks WHERE id = @id", P("id", id));
                    break;
                case SocialAction.Mute:
                    await Exec("INSERT INTO social_mutes(owner, peer) VALUES (@me, @peer) ON CONFLICT DO NOTHING");
                    break;
                case SocialAction.Unmute:
                    await Exec("DELETE FROM social_mutes WHERE owner = @me AND peer = @peer");
                    break;
                case SocialAction.Report:
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
            if (reason != null && action is SocialAction.Block or SocialAction.Report)
                await Exec("""
                    INSERT INTO social_reports(reporter, subject, nickname, previous_nickname, reason, created_at)
                    SELECT @me, @peer, nickname, CASE WHEN previous_nickname_until > @now THEN previous_nickname END,
                           @reason, @now FROM users WHERE id = @peer
                      AND NOT EXISTS (SELECT FROM social_reports
                        WHERE reporter = @me AND subject = @peer AND created_at > @since)
                    """, P("reason", reason), P("since", now.AddHours(-24)));
            return SocialStatus.Ok;
        }
    }
}
