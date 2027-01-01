using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

/// <summary>Números provisórios da sala, dos convites e do push (03 §3.11), por configuração.</summary>
public sealed record RoomLimits(int IdleMinutes = 10, int LinkMinutes = 60, int InviteMinutes = 10, int InviteCooldownMinutes = 10,
    int InvitesPerPairPerDay = 3, int InvitesPerHour = 20, int MemberDays = 30, int EncountersPerDay = 500, int Devices = 5,
    int DeviceDays = 60, int RefreshSeconds = 5, int MaxRooms = 1000, int PeoplePerRoom = 50, int RoomsPerDay = 50, int LinksPerDay = 100);

/// <summary>
/// Uma conta como a sala a lê do banco, com os bloqueios entre ela e quem pede. <c>Devices</c>: o hash, em hexadecimal, do aparelho do
/// cadastro e dos que têm sessão viva.
/// </summary>
public sealed record RoomPerson(Guid User, string? Nickname, string AvatarSku, bool Active, bool Suspended, bool RulesAccepted,
    bool BlockedByMe, bool BlocksMe, string[] Devices)
{
    /// <summary>Pode estar numa sala.</summary>
    public bool Ok => Active && !Suspended;
}

/// <summary>Convite que ainda vale para o banco: amizade vigente e as duas contas ativas e sem suspensão.</summary>
public sealed record OpenInvite(Guid Id, Guid RoomId, Guid Host, Guid Guest, string? HostNickname, string AvatarSku, DateTimeOffset ExpiresAt,
    bool Muted, bool ShowNickname);

public enum InviteStatus { Sent, Unauthorized, Suspended, NotFound, RateLimited }

/// <summary>Aparelho de push de uma conta. <c>LastUsedAt</c> identifica o registro: aviso de token inválido só apaga este.</summary>
public sealed record StoredPushDevice(Guid Id, Guid User, string Platform, string Environment, string Token, DateTimeOffset LastUsedAt)
{
    public override string ToString() => Platform;
}

/// <summary>
/// 03 §3.11: o que a sala de espera guarda e relê no banco. A sala em si fica na memória da api; aqui ficam os convites e seus limites,
/// quem esteve com quem, o silêncio e os aparelhos. Toda escrita trava as contas em ordem de id, como em §3.10.6, e desiste em
/// <see cref="LockWait"/> (<c>55P03</c>): quem chama pode estar segurando uma sala. Nada toca ficha.
/// </summary>
public sealed class PgRoomStore(NpgsqlDataSource db, RoomLimits limits, TimeProvider clock)
{
    /// <summary>Quanto uma escrita da sala espera por linha travada por outra transação (SEC-S1-82).</summary>
    public const string LockWait = "2s";

    private const string PeopleSql = """
        SELECT u.id, u.nickname, coalesce(c.sku, 'avatar_fox'), u.status = 'active', coalesce(u.social_suspended_until > @now, false),
               u.rules_accepted_at IS NOT NULL,
               EXISTS (SELECT FROM user_blocks WHERE blocker = @me AND blocked = u.id),
               EXISTS (SELECT FROM user_blocks WHERE blocker = u.id AND blocked = @me),
               ARRAY(SELECT u.device_hash WHERE u.device_hash IS NOT NULL UNION
                     SELECT t.device_hash FROM refresh_tokens t WHERE t.user_id = u.id AND t.revoked_at IS NULL AND t.expires_at > now()
                       AND t.device_hash IS NOT NULL)
          FROM users u LEFT JOIN user_equipped e ON e.user_id = u.id LEFT JOIN cosmetics c ON c.id = e.avatar_id
         WHERE u.id = ANY(@ids)
        """;

    // A amizade tem de ser anterior ao convite: refazê-la não ressuscita o convite que o fim dela cancelou.
    private const string InviteSql = """
        SELECT i.id, i.room_id, i.host, i.guest, h.nickname, coalesce(c.sku, 'avatar_fox'), i.expires_at,
               NOT coalesce(p.invites_enabled, true) OR EXISTS (SELECT FROM social_mutes WHERE owner = i.guest AND peer = i.host),
               coalesce(p.show_nickname, true)
          FROM room_invites i JOIN users h ON h.id = i.host JOIN users g ON g.id = i.guest
          JOIN friendships f ON f.first_user = least(i.host, i.guest) AND f.second_user = greatest(i.host, i.guest) AND f.created_at <= i.created_at
          LEFT JOIN push_preferences p ON p.user_id = i.guest
          LEFT JOIN user_equipped e ON e.user_id = i.host LEFT JOIN cosmetics c ON c.id = e.avatar_id
         WHERE i.delivered AND i.outcome IS NULL AND i.expires_at > @now AND h.status = 'active' AND g.status = 'active'
           AND NOT coalesce(h.social_suspended_until > @now, false) AND NOT coalesce(g.social_suspended_until > @now, false)
        """;

    // ------------------------------------------------------------------ pessoas e entrada

    public async Task<Dictionary<Guid, RoomPerson>> PeopleAsync(Guid me, IEnumerable<Guid> users, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await PeopleAsync(conn, null, me, [.. users.Append(me).Distinct()], ct);
    }

    /// <summary>
    /// Releitura para abrir a rodada de confirmação (03 §3.12.2 passo 3): trava as contas em ordem crescente de id e confere se há
    /// bloqueio entre qualquer par da sala, nos dois sentidos.
    /// </summary>
    public async Task<(Dictionary<Guid, RoomPerson> People, bool AnyBlock)> ReadForStartAsync(Guid host, IEnumerable<Guid> members, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await BeginAsync(conn, ct);
        Guid[] ids = [.. members.Append(host).Distinct()];
        await ExecAsync(conn, tx, "SELECT 1 FROM users WHERE id = ANY(@ids) ORDER BY id FOR SHARE", ct, P("ids", ids));
        var people = await PeopleAsync(conn, tx, host, ids, ct);
        var anyBlock = await ScalarAsync<bool>(conn, tx,
            "SELECT EXISTS (SELECT FROM user_blocks WHERE blocker = ANY(@ids) AND blocked = ANY(@ids))", ct, P("ids", ids));
        return (people, anyBlock);
    }

    private async Task<Dictionary<Guid, RoomPerson>> PeopleAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid me, Guid[] ids, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, PeopleSql, P("me", me), P("ids", ids), P("now", clock.GetUtcNow()));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var people = new Dictionary<Guid, RoomPerson>();
        while (await r.ReadAsync(ct))
            people[r.GetGuid(0)] = new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4),
                r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7), [.. r.GetFieldValue<byte[][]>(8).Select(Convert.ToHexString)]);
        return people;
    }

    /// <summary>Entrada na sala: trava quem está nela e quem entra, e só então lê status e bloqueios.</summary>
    public async Task<Entry> BeginEntryAsync(Guid me, IEnumerable<Guid> members, CancellationToken ct)
    {
        var conn = await db.OpenConnectionAsync(ct);
        try
        {
            var tx = await BeginAsync(conn, ct);
            Guid[] ids = [.. members.Append(me).Distinct()];
            await ExecAsync(conn, tx, "SELECT 1 FROM users WHERE id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE", ct, P("ids", ids));
            return new Entry(this, conn, tx, me, await PeopleAsync(conn, tx, me, ids, ct));
        }
        catch
        {
            await conn.DisposeAsync(); // desfaz a transação
            throw;
        }
    }

    public sealed class Entry : IAsyncDisposable
    {
        private readonly PgRoomStore _store;
        private readonly NpgsqlConnection _conn;
        private readonly NpgsqlTransaction _tx;
        private readonly Guid _me;

        internal Entry(PgRoomStore store, NpgsqlConnection conn, NpgsqlTransaction tx, Guid me, Dictionary<Guid, RoomPerson> people) =>
            (_store, _conn, _tx, _me, People) = (store, conn, tx, me, people);

        public Dictionary<Guid, RoomPerson> People { get; }

        public async Task<OpenInvite?> InviteAsync(Guid id, CancellationToken ct) =>
            (await _store.InvitesAsync(_conn, _tx, _me, id, ct)).SingleOrDefault();

        /// <summary>
        /// Teto por dia dos encontros que as entradas <b>desta conta</b> gravaram: sem ele, entrar e sair em ciclo faria a tabela crescer
        /// sem fim. O que visitas gravam para quem já estava na sala não conta para ela (SEC-S1-85).
        /// </summary>
        public async Task<bool> TooManyAsync(CancellationToken ct) => await ScalarAsync<long>(_conn, _tx,
            "SELECT count(*) FROM room_encounters WHERE owner = @me AND entered AND created_at > @day", ct,
            P("me", _me), P("day", _store.Now.AddDays(-1))) >= _store.Limits.EncountersPerDay;

        /// <summary>
        /// Grava quem esteve com quem, dos dois lados, e fecha o convite usado; <c>false</c> se ele já tinha desfecho, e nada fica.
        /// Sem cancelamento: a memória muda logo depois.
        /// </summary>
        public async Task<bool> CommitAsync(Guid myMemberId, IReadOnlyList<(Guid User, Guid MemberId)> others, Guid? invite)
        {
            var now = _store.Now;
            if (invite is { } id && await ExecAsync(_conn, _tx,
                    "UPDATE room_invites SET outcome = 'accepted', closed_at = @now WHERE id = @id AND outcome IS NULL",
                    CancellationToken.None, P("id", id), P("now", now)) == 0) return false;
            await ExecAsync(_conn, _tx, """
                INSERT INTO room_encounters(owner, member_id, peer, entered, created_at, expires_at)
                SELECT @me, o.member, o.usr, true, @now, @until FROM unnest(@users, @members) AS o(usr, member)
                UNION ALL SELECT o.usr, @mine, @me, false, @now, @until FROM unnest(@users, @members) AS o(usr, member)
                ON CONFLICT (owner, member_id) DO UPDATE SET expires_at = excluded.expires_at
                """, CancellationToken.None, P("me", _me), P("mine", myMemberId), P("users", others.Select(x => x.User).ToArray()),
                P("members", others.Select(x => x.MemberId).ToArray()), P("now", now), P("until", now.AddDays(_store.Limits.MemberDays)));
            await _tx.CommitAsync(CancellationToken.None);
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            await _tx.DisposeAsync();
            await _conn.DisposeAsync();
        }
    }

    private DateTimeOffset Now => clock.GetUtcNow();
    private RoomLimits Limits => limits;

    private static async Task<NpgsqlTransaction> BeginAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var tx = await conn.BeginTransactionAsync(ct);
        await ExecAsync(conn, tx, $"SET LOCAL lock_timeout = '{LockWait}'", ct);
        return tx;
    }

    /// <summary>
    /// Conta uma sala ou um link novo no dia de quem é anfitrião (SEC-S1-85): <c>false</c> se passou do teto, nulo se a conta não está
    /// ativa. Uma linha por conta, com janela de 24 h a partir do primeiro uso; reiniciar a api não a zera.
    /// </summary>
    public async Task<bool?> UseQuotaAsync(Guid user, int rooms, int links, CancellationToken ct)
    {
        var saved = false;
        var active = await WriteAsync(user, async (conn, tx) => saved = await ExecAsync(conn, tx, """
            INSERT INTO room_quotas AS q (user_id, since, rooms, links) VALUES (@u, @now, @r, @l)
            ON CONFLICT (user_id) DO UPDATE SET
              since = CASE WHEN q.since <= @day THEN excluded.since ELSE q.since END,
              rooms = CASE WHEN q.since <= @day THEN 0 ELSE q.rooms END + excluded.rooms,
              links = CASE WHEN q.since <= @day THEN 0 ELSE q.links END + excluded.links
            WHERE q.since <= @day OR q.rooms + excluded.rooms <= @maxRooms AND q.links + excluded.links <= @maxLinks
            """, ct, P("u", user), P("now", Now), P("day", Now.AddDays(-1)), P("r", rooms), P("l", links),
            P("maxRooms", limits.RoomsPerDay), P("maxLinks", limits.LinksPerDay)) > 0, ct);
        return active ? saved : null;
    }

    // ------------------------------------------------------------------ convites

    /// <summary>
    /// Convida um amigo. A tentativa é contada por hora antes de olhar o destino, inclusive a que dá 404. O que impede o convite de chegar
    /// (limite do par, suspensão, já estar na sala) fica só no banco: a resposta é a mesma.
    /// </summary>
    public async Task<(InviteStatus Status, (Guid Id, Guid Guest)? Delivered)> InviteAsync(Guid host, Guid friendId, Guid roomId, Guid[] excluded, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await BeginAsync(conn, ct);
        async Task<Guid?> Resolve() => await ScalarAsync<object?>(conn, tx, PgSocialStore.FriendLookup, ct, P("key", friendId), P("me", host)) as Guid?;

        var guest = await Resolve(); // só para a ordem das travas
        await ExecAsync(conn, tx, "SELECT 1 FROM users WHERE id IN (@h, @g) ORDER BY id FOR NO KEY UPDATE", ct, P("h", host), P("g", guest ?? host));
        var people = await PeopleAsync(conn, tx, host, [host, guest ?? host], ct);
        if (!people.TryGetValue(host, out var me) || !me.Active) return (InviteStatus.Unauthorized, null);
        if (me.Suspended) return (InviteStatus.Suspended, null);

        var now = Now;
        if (await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM room_invites WHERE host = @h AND created_at > @hour", ct,
            P("h", host), P("hour", now.AddHours(-1))) >= limits.InvitesPerHour) return (InviteStatus.RateLimited, null);

        if (guest != await Resolve() || guest is { } g && !people[g].Active) guest = null;
        var id = Guid.NewGuid();
        var delivered = await ScalarAsync<bool>(conn, tx, """
            INSERT INTO room_invites(id, room_id, host, guest, delivered, created_at, expires_at)
            SELECT @id, @room, @h, @g, @g IS NOT NULL AND NOT @hidden
                 AND NOT EXISTS (SELECT FROM room_invites WHERE host = @h AND guest = @g AND delivered
                       AND (outcome IS NULL AND expires_at > @cooldown OR outcome = 'declined' AND closed_at > @cooldown))
                 AND (SELECT count(*) FROM room_invites WHERE host = @h AND guest = @g AND delivered AND created_at > @day) < @perDay,
                 @now, @expires
            RETURNING delivered
            """, ct, P("id", id), P("room", roomId), P("h", host),
            new NpgsqlParameter("g", NpgsqlDbType.Uuid) { Value = (object?)guest ?? DBNull.Value },
            P("hidden", guest is { } peer && (people[peer].Suspended || excluded.Contains(peer))),
            P("cooldown", now.AddMinutes(-limits.InviteCooldownMinutes)), P("day", now.AddDays(-1)), P("perDay", (long)limits.InvitesPerPairPerDay),
            P("now", now), P("expires", now.AddMinutes(limits.InviteMinutes)));
        await tx.CommitAsync(ct);
        return (guest == null ? InviteStatus.NotFound : InviteStatus.Sent, delivered ? (id, guest!.Value) : null);
    }

    /// <summary>Convites em aberto para a conta (ou só o <paramref name="id"/>). A sala ainda existir é com quem chama.</summary>
    public async Task<List<OpenInvite>> InvitesAsync(Guid guest, Guid? id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await InvitesAsync(conn, null, guest, id, ct);
    }

    private async Task<List<OpenInvite>> InvitesAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid guest, Guid? id, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, InviteSql + " AND i.guest = @guest AND (@id IS NULL OR i.id = @id) ORDER BY i.created_at, i.id",
            P("now", Now), P("guest", guest), new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = (object?)id ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<OpenInvite>();
        while (await r.ReadAsync(ct))
            list.Add(new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5),
                r.GetFieldValue<DateTimeOffset>(6), r.GetBoolean(7), r.GetBoolean(8)));
        return list;
    }

    /// <summary><c>false</c>: a conta não está ativa. Com ela travada, recusar e aceitar ao mesmo tempo têm um só desfecho.</summary>
    public Task<bool> DeclineAsync(Guid guest, Guid id, CancellationToken ct) =>
        WriteAsync(guest, (conn, tx) => ExecAsync(conn, tx, """
            UPDATE room_invites SET outcome = 'declined', closed_at = @now
             WHERE id = @id AND guest = @g AND delivered AND outcome IS NULL AND expires_at > @now
            """, ct, P("id", id), P("g", guest), P("now", Now)), ct);

    /// <summary>O anfitrião deixou a sala.</summary>
    public async Task CancelInvitesAsync(Guid host, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await BeginAsync(conn, ct);
        await ExecAsync(conn, tx, """
            UPDATE room_invites SET outcome = 'canceled', closed_at = @now WHERE host = @h AND delivered AND outcome IS NULL AND expires_at > @now
            """, ct, P("h", host), P("now", Now));
        await tx.CommitAsync(ct);
    }

    /// <summary>A partida começou (03 §3.12.5): os convites em aberto da sala morrem juntos.</summary>
    public async Task CancelRoomInvitesAsync(Guid roomId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await BeginAsync(conn, ct);
        await ExecAsync(conn, tx, """
            UPDATE room_invites SET outcome = 'canceled', closed_at = @now WHERE room_id = @r AND delivered AND outcome IS NULL AND expires_at > @now
            """, ct, P("r", roomId), P("now", Now));
        await tx.CommitAsync(ct);
    }

    // ------------------------------------------------------------------ push

    public async Task<(bool InvitesEnabled, bool ShowNickname)?> GetPreferencesAsync(Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, """
            SELECT coalesce(p.invites_enabled, true), coalesce(p.show_nickname, true)
              FROM users u LEFT JOIN push_preferences p ON p.user_id = u.id WHERE u.id = @u AND u.status = 'active'
            """, P("u", user));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetBoolean(0), r.GetBoolean(1)) : null;
    }

    public Task<bool> SetPreferencesAsync(Guid user, bool invitesEnabled, bool showNickname, CancellationToken ct) =>
        WriteAsync(user, (conn, tx) => ExecAsync(conn, tx, """
            INSERT INTO push_preferences(user_id, invites_enabled, show_nickname) VALUES (@u, @i, @s)
            ON CONFLICT (user_id) DO UPDATE SET invites_enabled = excluded.invites_enabled, show_nickname = excluded.show_nickname
            """, ct, P("u", user), P("i", invitesEnabled), P("s", showNickname)), ct);

    /// <summary>
    /// Liga o aparelho à conta e o tira de outra. Passando do teto, sai o usado há mais tempo (SEC-S1-50). <c>false</c>: conta inativa ou
    /// aparelho sem sessão viva (o JWT de uma sessão encerrada ainda vale alguns minutos).
    /// </summary>
    public async Task<bool> RegisterDeviceAsync(Guid user, byte[] device, string platform, string environment, string token, CancellationToken ct)
    {
        var saved = false;
        await WriteAsync(user, async (conn, tx) =>
        {
            saved = await ExecAsync(conn, tx, $"""
                INSERT INTO push_devices(user_id, platform, environment, token, token_hash, device_hash, last_used_at)
                SELECT @u, @p, @e, @t, @h, @d, @now WHERE {PgAuthStore.LiveSession("@u", "@d")}
                ON CONFLICT (token_hash) DO UPDATE SET user_id = excluded.user_id, platform = excluded.platform,
                  environment = excluded.environment, device_hash = excluded.device_hash, last_used_at = excluded.last_used_at
                """, ct, P("u", user), P("p", platform), P("e", environment), P("t", token), P("h", HashOf(token)), P("d", device), P("now", Now)) > 0;
            await ExecAsync(conn, tx, """
                DELETE FROM push_devices WHERE id IN (
                  SELECT id FROM push_devices WHERE user_id = @u ORDER BY last_used_at DESC, id DESC OFFSET @keep)
                """, ct, P("u", user), P("keep", limits.Devices));
        }, ct);
        return saved;
    }

    /// <summary><c>false</c>: a conta não está ativa.</summary>
    public Task<bool> RemoveDeviceAsync(Guid user, string token, CancellationToken ct) => WriteAsync(user, (conn, tx) =>
        ExecAsync(conn, tx, "DELETE FROM push_devices WHERE token_hash = @h AND user_id = @u", ct, P("h", HashOf(token)), P("u", user)), ct);

    /// <summary>A loja recusou o token: apaga só o registro que foi usado no envio.</summary>
    public async Task DropDeviceAsync(StoredPushDevice device, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await ExecAsync(conn, null, "DELETE FROM push_devices WHERE id = @id AND user_id = @u AND last_used_at = @at", ct,
            P("id", device.Id), P("u", device.User), P("at", device.LastUsedAt));
    }

    public async Task<List<StoredPushDevice>> DevicesAsync(Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, """
            SELECT id, platform, environment, token, last_used_at FROM push_devices WHERE user_id = @u AND last_used_at > @since
            """, P("u", user), P("since", Now.AddDays(-limits.DeviceDays)));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<StoredPushDevice>();
        while (await r.ReadAsync(ct)) list.Add(new(r.GetGuid(0), user, r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4)));
        return list;
    }

    public async Task<bool> OwnsDeviceAsync(StoredPushDevice device, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await ScalarAsync<bool>(conn, null, "SELECT EXISTS (SELECT FROM push_devices WHERE id = @id AND user_id = @u)", ct,
            P("id", device.Id), P("u", device.User));
    }

    private static byte[] HashOf(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    private async Task<bool> WriteAsync(Guid user, Func<NpgsqlConnection, NpgsqlTransaction, Task> write, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await BeginAsync(conn, ct);
        if (await PgAuthStore.LockUserAsync(conn, tx, user, ct) is not { Active: true }) return false;
        await write(conn, tx);
        await tx.CommitAsync(ct);
        return true;
    }
}
