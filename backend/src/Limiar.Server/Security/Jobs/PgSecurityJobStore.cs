using System.Text.Json;
using Limiar.Bots;
using Limiar.Server.Purchases;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Server.Security.Jobs;

/// <summary>
/// Acesso ao banco dos jobs de 04 A5 (M4-T13). Só lê <c>hand_history</c>, <c>users</c> e <c>chip_ledger</c>, e só faz
/// <c>SELECT</c>/<c>INSERT</c> em <c>security_flags</c> (P-99: é o que o <c>grants.sql</c> concede). Nunca toca
/// <c>users.status</c>: flag não bane (A5, v1.0).
/// </summary>
public sealed class PgSecurityJobStore(NpgsqlDataSource dataSource)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _ds = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <summary>
    /// As mãos encerradas em <c>(since, until]</c>, reduzidas a <see cref="HandFacts"/> enquanto lê (o JSON não fica na
    /// memória). Mão sem conta, sem <c>seats</c> ou com resumo ilegível é pulada (e contada em <paramref name="skipped"/>).
    /// </summary>
    public async Task<List<HandFacts>> ReadHandFactsAsync(DateTimeOffset since, DateTimeOffset until, StrengthWeights weights,
        Action<Guid, Exception>? onBadSummary, CancellationToken ct)
    {
        var facts = new List<HandFacts>();
        await using var cmd = _ds.CreateCommand("""
            SELECT hand_id, ended_at, limit_value, summary::text
              FROM hand_history
             WHERE ended_at > $1 AND ended_at <= $2 AND summary ? 'seats'
             ORDER BY ended_at
            """);
        cmd.Parameters.AddWithValue(since);
        cmd.Parameters.AddWithValue(until);
        await using var reader = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, ct);
        while (await reader.ReadAsync(ct))
        {
            var handId = reader.GetGuid(0);
            var endedAt = reader.GetFieldValue<DateTimeOffset>(1);
            var limit = reader.GetInt16(2);
            var summary = reader.GetString(3);
            try
            {
                if (HandSummaryAnalyzer.Analyze(handId, endedAt, limit, summary, weights) is { } f) facts.Add(f);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                onBadSummary?.Invoke(handId, ex);
            }
        }
        return facts;
    }

    /// <summary>Grupos de contas para a regra de multi-conta (04 A5), criadas/bonificadas em <c>(since, until]</c>.</summary>
    public async Task<List<AntiAbuseRules.AccountGroup>> ReadAccountGroupsAsync(DateTimeOffset since, DateTimeOffset until,
        int maxAccounts, CancellationToken ct)
    {
        var groups = new List<AntiAbuseRules.AccountGroup>();
        await using var cmd = _ds.CreateCommand("""
            SELECT 'device', device_hash, array_agg(id ORDER BY created_at, id)
              FROM users
             WHERE created_at > $1 AND created_at <= $2 AND device_hash IS NOT NULL -- nulo: conta excluída (03 §3.8.6)
             GROUP BY device_hash
            HAVING count(*) > $3
            UNION ALL
            SELECT 'net', u.signup_net_hash, array_agg(DISTINCT u.id)
              FROM users u
              JOIN chip_ledger l ON l.user_id = u.id AND l.reason = 'signup_grant'
             WHERE u.signup_net_hash IS NOT NULL AND l.created_at > $1 AND l.created_at <= $2
             GROUP BY u.signup_net_hash
            HAVING count(DISTINCT u.id) > $3
            """);
        cmd.Parameters.AddWithValue(since);
        cmd.Parameters.AddWithValue(until);
        cmd.Parameters.AddWithValue(maxAccounts);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            groups.Add(new AntiAbuseRules.AccountGroup(reader.GetString(0), reader.GetFieldValue<byte[]>(1), reader.GetFieldValue<Guid[]>(2)));
        return groups;
    }

    /// <summary>Mãos privadas gravadas em <c>(since, until]</c> (03 §3.12.8).</summary>
    public async Task<List<PrivateHand>> ReadPrivateHandsAsync(DateTimeOffset since, DateTimeOffset until,
        Action<Guid, Exception>? onBadSummary, CancellationToken ct)
    {
        var list = new List<PrivateHand>();
        await using var cmd = _ds.CreateCommand("""
            SELECT hand_id, table_id, ended_at, summary::text
              FROM hand_history
             WHERE is_private AND ended_at > $1 AND ended_at <= $2 AND summary ? 'seats'
             ORDER BY ended_at
            """);
        cmd.Parameters.AddWithValue(since);
        cmd.Parameters.AddWithValue(until);
        await using var reader = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, ct);
        while (await reader.ReadAsync(ct))
        {
            var handId = reader.GetGuid(0);
            var tableId = reader.GetString(1);
            var endedAt = reader.GetFieldValue<DateTimeOffset>(2);
            var summary = reader.GetString(3);
            if (HandNets.Read(handId, summary) is { } nets) list.Add(new(nets, tableId, endedAt));
            else onBadSummary?.Invoke(handId, new FormatException("resumo de mão privada ilegível"));
        }
        return list;
    }

    /// <summary>Resultado líquido da banca privada no dia UTC (negativo: a banca perdeu).</summary>
    public async Task<long> ReadPrivateBankNetAsync(DateOnly dayUtc, CancellationToken ct)
    {
        await using var cmd = _ds.CreateCommand("SELECT coalesce(-sum(net_vs_bots), 0)::bigint FROM private_bot_daily WHERE day_utc = $1");
        cmd.Parameters.AddWithValue(dayUtc);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Grava as flags que ainda não existem: o mesmo <c>kind</c> + <c>details.subject</c> dentro de <c>DedupWindow</c> não
    /// repete (o job roda de hora em hora sobre janelas de 24 h/7 d). <c>user_id</c> só se a conta existe (a FK aceitaria
    /// só contas reais; id desconhecido fica null e vai no detalhe). Devolve quantas gravou.
    /// </summary>
    public async Task<int> InsertNewAsync(IEnumerable<FlagCandidate> flags, DateTimeOffset now, CancellationToken ct)
    {
        var inserted = 0;
        await using var conn = await _ds.OpenConnectionAsync(ct);
        foreach (var f in flags)
        {
            var details = new Dictionary<string, object?>(f.Details) { ["subject"] = f.Subject };
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO security_flags (user_id, kind, details, created_at)
                SELECT (SELECT id FROM users WHERE id = $1), $2, $3, $4
                 WHERE NOT EXISTS (
                       SELECT 1 FROM security_flags
                        WHERE kind = $2 AND details->>'subject' = $5 AND created_at > $4 - $6)
                """, conn);
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)f.UserId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            cmd.Parameters.AddWithValue(f.Kind);
            cmd.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(details, Json), NpgsqlDbType = NpgsqlDbType.Jsonb });
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(f.Subject);
            cmd.Parameters.AddWithValue(f.DedupWindow);
            inserted += await cmd.ExecuteNonQueryAsync(ct);
        }
        return inserted;
    }
}
