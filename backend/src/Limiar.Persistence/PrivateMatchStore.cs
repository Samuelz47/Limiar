using System.Collections.Concurrent;
using Npgsql;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

/// <summary>Entrada fixa da partida privada (Novato) e o limite de perda em 24 h (03 §3.12.3).</summary>
public sealed record PrivateEntryRules(long BuyIn, long DailyLossLimit);

/// <summary>
/// Uma partida privada na conta do limite: o que a pessoa pagou menos o que voltou (negativo: ganhou). <c>LeftAt</c> nulo: ainda há
/// escrow dela na mesa.
/// </summary>
public readonly record struct PrivateMatchLoss(long Lost, DateTimeOffset? LeftAt);

/// <summary>Limite de perda da sala de amigos (03 §3.12.3): por partida inteira, da entrada até 24 h depois da saída.</summary>
public static class PrivateLossLimit
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public static bool Allows(IEnumerable<PrivateMatchLoss> matches, long amount, long limit) =>
        Math.Max(0, matches.Sum(m => m.Lost)) + amount <= limit;

    /// <summary>
    /// O primeiro instante em que o valor volta a caber, arredondado para cima no milissegundo. As partidas saem na ordem em que vencem,
    /// inclusive as que deram ganho: quando um ganho vence, a soma sobe. Nulo: só cabe depois que uma partida ainda aberta acabar.
    /// </summary>
    public static DateTimeOffset? RetryAt(IReadOnlyCollection<PrivateMatchLoss> matches, long amount, long limit)
    {
        var left = matches.Sum(m => m.Lost);
        foreach (var leaving in matches.Where(m => m.LeftAt is not null).GroupBy(m => m.LeftAt!.Value).OrderBy(g => g.Key))
        {
            left -= leaving.Sum(m => m.Lost);
            if (Math.Max(0, left) + amount > limit) continue;
            var at = leaving.Key + Window;
            var rest = at.Ticks % TimeSpan.TicksPerMillisecond;
            return rest == 0 ? at : at.AddTicks(TimeSpan.TicksPerMillisecond - rest);
        }
        return null;
    }
}

/// <summary>
/// Aparelhos das pessoas de cada partida, como a sala os viu (o da confirmação e os que ela usou depois). Só memória: vale enquanto a
/// partida existe. Os do cadastro e das sessões vivas vêm sempre do banco.
/// </summary>
public sealed class PrivateTableDevices
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, string[]>> _tables = new(StringComparer.Ordinal);

    public void Set(string tableId, IReadOnlyDictionary<Guid, string[]> devices)
    {
        var map = new ConcurrentDictionary<Guid, string[]>();
        foreach (var (u, d) in devices) map[u] = [.. d];
        _tables[tableId] = map;
    }

    public void Add(string tableId, Guid user, string device)
    {
        if (!_tables.TryGetValue(tableId, out var map)) return;
        map.AddOrUpdate(user, _ => [device], (_, prev) => prev.Contains(device, StringComparer.Ordinal) ? prev : [.. prev, device]);
    }

    public void Remove(string tableId) => _tables.TryRemove(tableId, out _);

    public string[] Of(string tableId, Guid user) =>
        _tables.TryGetValue(tableId, out var people) && people.TryGetValue(user, out var devices) ? devices : [];
}

/// <summary>
/// A conferência única (03 §3.12.3) sobre o PostgreSQL. Quem chama já travou <c>users</c> e <c>wallets</c>: aqui só há leitura sem
/// trava, com o relógio do banco, e a linha de <c>private_table_entries</c>.
/// </summary>
public sealed class PgPrivateEntryGate(PrivateEntryRules rules, PrivateTableDevices devices) : IPrivateEntryGate
{
    private sealed record Person(bool Allowed, bool StoreAccount, long Debt, long Balance, string[] Devices)
    {
        public List<PrivateMatchLoss> Matches { get; } = [];
    }

    // Convidado também tem linha em auth_identities ('guest'): só as lojas contam como conta salva (SEC-S1-185).
    private const string PeopleSql = """
        SELECT u.id,
               u.status = 'active' AND NOT coalesce(u.social_suspended_until > now(), false) AND u.nickname IS NOT NULL AND u.rules_accepted_at IS NOT NULL,
               EXISTS (SELECT FROM auth_identities a WHERE a.user_id = u.id AND a.provider IN ('google', 'apple')),
               ((SELECT coalesce(sum(p.debt), 0) FROM purchases p WHERE p.user_id = u.id AND p.debt > 0)
              + (SELECT coalesce(sum(p.swap_debt), 0) FROM purchases p WHERE p.swapped_from = u.id AND p.swap_debt > 0))::bigint,
               coalesce((SELECT w.balance FROM wallets w WHERE w.user_id = u.id), 0),
               ARRAY(SELECT u.device_hash WHERE u.device_hash IS NOT NULL UNION
                     SELECT t.device_hash FROM refresh_tokens t WHERE t.user_id = u.id AND t.revoked_at IS NULL AND t.expires_at > now()
                       AND t.device_hash IS NOT NULL)
          FROM users u WHERE u.id = ANY(@ids)
        """;

    // A saída com 0 fichas só existe em wallet_operations. Mesa com escrow (sentado ou em quarentena) conta inteira e não vence.
    private const string MatchesSql = """
        SELECT m.user_id, m.left_at,
               (SELECT coalesce(-sum(l.delta), 0) FROM chip_ledger l
                 WHERE l.ref_id = m.table_id AND l.user_id = m.user_id AND l.reason IN ('table_buyin', 'table_cashout', 'crash_refund'))::bigint
          FROM (SELECT user_id, table_id, CASE WHEN bool_or(seated) THEN NULL ELSE max(at) END AS left_at
                  FROM (SELECT user_id, table_id, created_at AS at, false AS seated FROM wallet_operations
                         WHERE user_id = ANY(@ids) AND kind IN ('cashout', 'crash') AND outcome IS NULL AND created_at > now() - @window
                        UNION ALL
                        SELECT user_id, table_id, NULL, true FROM table_escrow WHERE user_id = ANY(@ids)) x
                 GROUP BY user_id, table_id) m
         WHERE EXISTS (SELECT FROM private_table_entries e WHERE e.table_id = m.table_id AND e.user_id = m.user_id)
        """;

    public async Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct)
    {
        Guid[] ids = [.. start.Players.Select(p => p.Account)];
        var people = await ReadAsync(conn, tx, ids, ct);

        // A recusa do grupo vem antes das da pessoa: uma resposta particular diria que não foi bloqueio nem aparelho.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in start.Players)
        {
            var mine = p.Devices.Concat(people.TryGetValue(p.Account, out var known) ? known.Devices : []).ToHashSet(StringComparer.Ordinal);
            if (seen.Overlaps(mine)) return PrivateEntryRefusal.Group;
            seen.UnionWith(mine);
        }
        if (await ScalarAsync<bool>(conn, tx, "SELECT EXISTS (SELECT FROM user_blocks WHERE blocker = ANY(@ids) AND blocked = ANY(@ids))", ct, P("ids", ids)))
            return PrivateEntryRefusal.Group;

        foreach (var id in ids)
            if (Refusal(id, people.GetValueOrDefault(id), rules.BuyIn, entering: true) is { } refused) return refused;

        await ExecAsync(conn, tx, """
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via)
            SELECT @t, e.usr, @h, e.via FROM unnest(@ids, @via) AS e(usr, via)
            """, ct, P("t", start.TableId), P("h", start.Host), P("ids", ids), P("via", start.Players.Select(p => p.Via switch
            {
                PrivateEntryVia.Host => "host",
                PrivateEntryVia.Link => "link",
                PrivateEntryVia.Invite => "invite",
                _ => throw new ArgumentOutOfRangeException(nameof(start), p.Via, "Caminho de entrada desconhecido."),
            }).ToArray()));
        return null;
    }

    public async Task<PrivateEntryRefusal?> CheckRebuyAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct)
    {
        var table = new List<Guid>();
        await using (var cmd = Command(conn, tx, """
            SELECT user_id FROM table_escrow WHERE table_id = @t AND user_id IS NOT NULL
               AND EXISTS (SELECT FROM private_table_entries WHERE table_id = @t AND user_id = @u)
            """, P("t", tableId), P("u", userId)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) table.Add(r.GetGuid(0));

        var refused = new PrivateEntryRefusal(userId, PrivateEntryCodes.EntryNotAllowed);
        if (!table.Contains(userId)) return refused; // sem registro de entrada, não é uma partida que esta conferência abriu
        var people = await ReadAsync(conn, tx, [.. table], ct);
        string[] DevicesOf(Guid id) => [.. devices.Of(tableId, id), .. people.TryGetValue(id, out var p) ? p.Devices : []];
        var mine = DevicesOf(userId);
        if (table.Exists(other => other != userId && DevicesOf(other).Intersect(mine, StringComparer.Ordinal).Any())) return refused;
        return Refusal(userId, people.GetValueOrDefault(userId), amount, entering: false);
    }

    /// <summary>
    /// Se a conta poderia entrar agora, com o saldo por último (03 §3.12.10, <c>yourEntry</c>). Só avisa cedo: quem decide é
    /// <see cref="CheckStartAsync"/>.
    /// </summary>
    public async Task<PrivateEntryRefusal?> PreviewAsync(NpgsqlDataSource db, Guid user, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var me = (await ReadAsync(conn, null, [user], ct)).GetValueOrDefault(user);
        return Refusal(user, me, rules.BuyIn, entering: true)
            ?? (me!.Balance < rules.BuyIn ? new PrivateEntryRefusal(user, PrivateEntryCodes.InsufficientBalance) : null);
    }

    public long DailyLossLimit => rules.DailyLossLimit;

    /// <summary>A primeira recusa da pessoa, na ordem da tabela de 03 §3.12.3. O <c>retryAt</c> só existe na entrada.</summary>
    private PrivateEntryRefusal? Refusal(Guid id, Person? p, long amount, bool entering)
    {
        if (p is not { Allowed: true }) return new(id, PrivateEntryCodes.EntryNotAllowed);
        if (!p.StoreAccount) return new(id, PrivateEntryCodes.StoreAccountRequired);
        if (p.Debt > 0) return new(id, PrivateEntryCodes.ChipDebt);
        return PrivateLossLimit.Allows(p.Matches, amount, rules.DailyLossLimit) ? null
            : new(id, PrivateEntryCodes.PrivateLossLimit, entering ? PrivateLossLimit.RetryAt(p.Matches, amount, rules.DailyLossLimit) : null);
    }

    private static async Task<Dictionary<Guid, Person>> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid[] ids, CancellationToken ct)
    {
        var people = new Dictionary<Guid, Person>();
        await using (var cmd = Command(conn, tx, PeopleSql, P("ids", ids)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                people[r.GetGuid(0)] = new(r.GetBoolean(1), r.GetBoolean(2), r.GetInt64(3), r.GetInt64(4),
                    [.. r.GetFieldValue<byte[][]>(5).Select(Convert.ToHexString)]);
        await using (var cmd = Command(conn, tx, MatchesSql, P("ids", ids), P("window", PrivateLossLimit.Window)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                people[r.GetGuid(0)].Matches.Add(new(r.GetInt64(2), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1)));
        return people;
    }
}
