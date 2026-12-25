using Npgsql;
using NpgsqlTypes;

namespace Limiar.Persistence;

/// <summary>Estado do login diário de um usuário num dia UTC (02 §3.2).</summary>
/// <param name="ClaimedToday">Já resgatou no dia UTC informado.</param>
/// <param name="StreakDay">Dia (1..N) do resgate de hoje se já feito; senão o dia que o próximo resgate valerá.</param>
public sealed record DailyLoginState(bool ClaimedToday, int StreakDay, int AdsUsedToday, long Balance);

public enum DailyClaimStatus { Claimed, AlreadyClaimed, NoAccount }

/// <summary>Desfecho do resgate. <c>Amount</c>, <c>StreakDay</c> e <c>Balance</c> valem em <c>Claimed</c>.</summary>
public sealed record DailyClaimResult(DailyClaimStatus Status, long Amount = 0, int StreakDay = 0, long Balance = 0);

/// <summary>
/// Login diário no PostgreSQL (02 §3.2, 03 §5, regra de ouro 5). O resgate é <b>uma transação só</b>: trava da linha de
/// <c>wallets</c> (<c>FOR UPDATE</c>, depois de <c>FOR SHARE</c> na de <c>users</c>; sem trava consultiva nem <c>wallet_operations</c>, SEC-M4L-08), <c>daily_rewards_log</c> (<c>UNIQUE (user_id, reward_date, kind, slot)</c> é a última barreira do
/// "1× por dia"), <c>wallets</c> e <c>chip_ledger(daily_login)</c> com <c>idempotency_key = 'daily:{userId}:{AAAA-MM-DD}'</c>
/// (determinística por usuário e dia). O dia UTC vem de quem chama (relógio injetado), nunca do banco, para os testes
/// controlarem o tempo; a unicidade, porém, é do banco.
/// </summary>
public sealed class PgRewardsStore(NpgsqlDataSource dataSource)
{
    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    public static string DailyLoginKey(Guid userId, DateOnly day) => $"daily:{userId}:{day:yyyy-MM-dd}";

    /// <summary>Dia da sequência de um resgate: continua se o último foi ontem, senão volta ao 1; depois do último, recomeça.</summary>
    public static int NextStreakDay(DateOnly? lastDate, int lastStreak, DateOnly today, int cycleLength) =>
        lastDate is { } d && d == today.AddDays(-1) ? (lastStreak % cycleLength) + 1 : 1;

    public async Task<DailyLoginState> GetStateAsync(Guid userId, DateOnly today, int cycleLength, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cycleLength, 1);
        await using var conn = await _db.OpenConnectionAsync(ct);
        var (lastDate, lastStreak) = await LastLoginAsync(conn, null, userId, ct);
        var claimed = lastDate == today;
        var day = claimed ? lastStreak : NextStreakDay(lastDate, lastStreak, today, cycleLength);

        long ads;
        await using (var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM daily_rewards_log WHERE user_id = @u AND reward_date = @d AND kind = 'ad'", conn))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            cmd.Parameters.Add(new NpgsqlParameter<DateOnly>("d", today) { NpgsqlDbType = NpgsqlDbType.Date });
            ads = (long)(await cmd.ExecuteScalarAsync(ct))!;
        }
        long balance;
        await using (var cmd = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = @u", conn))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            balance = await cmd.ExecuteScalarAsync(ct) is long b ? b : 0;
        }
        return new DailyLoginState(claimed, day, (int)ads, balance);
    }

    public async Task<DailyClaimResult> ClaimAsync(
        Guid userId, DateOnly today, IReadOnlyList<int> amounts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        if (amounts.Count == 0) throw new ArgumentException("amounts vazio.", nameof(amounts));

        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (!await PgSql.LockActiveAsync(conn, tx, userId, ct)) return new DailyClaimResult(DailyClaimStatus.NoAccount); // 03 §3.8.6

        // Carteira (travada até o commit). Sem carteira = conta inexistente: não cria saldo do nada.
        long balance;
        await using (var cmd = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = @u FOR UPDATE", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            if (await cmd.ExecuteScalarAsync(ct) is not long b)
            {
                await tx.RollbackAsync(ct);
                return new DailyClaimResult(DailyClaimStatus.NoAccount);
            }
            balance = b;
        }

        var (lastDate, lastStreak) = await LastLoginAsync(conn, tx, userId, ct);
        if (lastDate is { } last && last >= today)
        {
            await tx.RollbackAsync(ct);
            return new DailyClaimResult(DailyClaimStatus.AlreadyClaimed);
        }

        var day = NextStreakDay(lastDate, lastStreak, today, amounts.Count);
        long amount = amounts[day - 1];
        var after = balance + amount;

        await Exec(conn, tx,
            """
            INSERT INTO daily_rewards_log (user_id, reward_date, kind, slot, amount, streak_day)
            VALUES (@u, @d, 'login', 1, @a, @s)
            """, ct,
            new NpgsqlParameter<Guid>("u", userId),
            new NpgsqlParameter<DateOnly>("d", today) { NpgsqlDbType = NpgsqlDbType.Date },
            new NpgsqlParameter<long>("a", amount), new NpgsqlParameter<short>("s", (short)day));
        if (amount > 0)
        {
            await Exec(conn, tx, "UPDATE wallets SET balance = @b, updated_at = now() WHERE user_id = @u", ct,
                new NpgsqlParameter<long>("b", after), new NpgsqlParameter<Guid>("u", userId));
            await Exec(conn, tx,
                """
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES (@u, @a, @b, 'daily_login', @ref, @key)
                """, ct,
                new NpgsqlParameter<Guid>("u", userId), new NpgsqlParameter<long>("a", amount),
                new NpgsqlParameter<long>("b", after), new NpgsqlParameter<string>("ref", $"login:{today:yyyy-MM-dd}"),
                new NpgsqlParameter<string>("key", DailyLoginKey(userId, today)));
            after = await PgSql.SettleDebtAsync(conn, tx, userId, DailyLoginKey(userId, today), ct);
        }
        await tx.CommitAsync(ct);
        return new DailyClaimResult(DailyClaimStatus.Claimed, amount, day, after);
    }

    private static async Task<(DateOnly? Date, int Streak)> LastLoginAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT reward_date, streak_day FROM daily_rewards_log WHERE user_id = @u AND kind = 'login' ORDER BY reward_date DESC LIMIT 1",
            conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? 1 : r.GetInt16(1)) : (null, 0);
    }

    private static async Task Exec(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
