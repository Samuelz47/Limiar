using System.Security.Cryptography;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Persistence;

/// <summary>Limites do Rewarded (02 §3.3, valores de <c>economy.json</c>). <paramref name="NonceTtl"/> = 30 min (02 §3.4).</summary>
public sealed record AdLimits(int MaxPerDay, long RewardAmount, TimeSpan MinInterval, TimeSpan NonceTtl)
{
    /// <summary>O <c>CHECK (slot BETWEEN 1 AND 3)</c> de <c>daily_rewards_log</c> (03 §5) é o teto físico.</summary>
    public const int MaxSlots = 3;
}

public enum AdSessionStatus { Created, Seated, DailyLimit, Cooldown, NoAccount }

/// <summary>
/// Desfecho de <c>POST /api/ads/session</c>. Em <c>Created</c>: <c>Nonce</c>, <c>Slot</c> (prévia: o slot real é decidido no
/// crédito) e <c>ExpiresAt</c>. Em <c>Cooldown</c>/<c>DailyLimit</c>: <c>NextAvailableAt</c>.
/// </summary>
public sealed record AdSessionResult(
    AdSessionStatus Status, string Nonce = "", int Slot = 0, DateTimeOffset ExpiresAt = default, DateTimeOffset? NextAvailableAt = null);

/// <summary>O que o callback SSV assinado pelo Google diz (só chega aqui depois da assinatura verificada).</summary>
public sealed record AdCreditClaim(string TransactionId, Guid UserId, string Nonce);

public enum AdCreditStatus
{
    /// <summary>Creditado agora.</summary>
    Credited,
    /// <summary><c>transaction_id</c> já creditado (o Google repetiu o callback): nada muda.</summary>
    Duplicate,
    UnknownNonce,
    NonceUsed,
    NonceExpired,
    /// <summary>O <c>user_id</c> do callback não é o dono do nonce.</summary>
    UserMismatch,
    /// <summary>Os slots do dia UTC acabaram (LED-03).</summary>
    DailyLimit,
    NoAccount,
}

/// <summary>Em <c>Credited</c>: valor, slot e saldo depois do crédito.</summary>
public sealed record AdCreditResult(AdCreditStatus Status, long Amount = 0, int Slot = 0, long Balance = 0);

/// <summary>Anúncios do usuário: quantos no dia UTC e o instante do último crédito (para o intervalo entre vídeos).</summary>
public sealed record AdsState(int UsedToday, DateTimeOffset? LastRewardAt);

/// <summary>
/// Rewarded Ads no PostgreSQL (02 §3.3–3.4, 03 §5, regras de ouro 5 e 6). Mesmo padrão do login diário (SEC-M4L-08): cada
/// operação é <b>uma transação</b> que trava a linha de <c>wallets</c> (<c>FOR UPDATE</c>) e, no crédito, depois a de
/// <c>ad_sessions</c> (ordem fixa carteira → sessão; sem trava consultiva nem <c>wallet_operations</c>).
/// <para>
/// Crédito: <c>daily_rewards_log(ad, slot, ad_transaction_id)</c> + <c>wallets</c> + <c>chip_ledger(ad_reward,
/// idempotency_key = 'ad:{transaction_id}')</c> + <c>ad_sessions.used_at</c>. As barreiras finais são do banco:
/// <c>UNIQUE (ad_transaction_id)</c> e <c>UNIQUE (idempotency_key)</c> contra replay (LED-02), <c>UNIQUE (user_id,
/// reward_date, kind, slot)</c> + <c>CHECK (slot BETWEEN 1 AND 3)</c> contra o 4º anúncio (LED-03), <c>CHECK (balance &gt;= 0)</c>.
/// </para>
/// O instante vem de quem chama (relógio injetado), nunca do banco: <c>reward_date</c> é o dia UTC dele e o
/// <c>created_at</c> do anúncio é gravado com ele, para o intervalo entre vídeos usar um relógio só.
/// </summary>
public sealed class PgAdsStore(NpgsqlDataSource dataSource)
{
    private const string UniqueViolation = "23505";
    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <summary>Chave do ledger, presa ao <c>transaction_id</c> do AdMob (≤ 64 caracteres, validado por quem chama).</summary>
    public static string LedgerKey(string transactionId) => $"ad:{transactionId}";

    /// <summary><c>n_</c> + 16 bytes do CSPRNG em base64url (24 caracteres; a coluna aceita 32).</summary>
    public static string NewNonce() =>
        "n_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Quando o próximo anúncio pode começar: <c>null</c> = agora; dia cheio = próxima meia-noite UTC.</summary>
    public static DateTimeOffset? NextAvailableAt(AdsState state, DateTimeOffset now, AdLimits limits)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(limits);
        if (state.UsedToday >= limits.MaxPerDay)
            return new DateTimeOffset(DateOnly.FromDateTime(now.UtcDateTime).AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return state.LastRewardAt is { } last && last + limits.MinInterval > now ? last + limits.MinInterval : null;
    }

    public async Task<AdsState> GetStateAsync(Guid userId, DateOnly today, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        return await ReadStateAsync(conn, null, userId, today, ct);
    }

    /// <summary>
    /// Abre a sessão de anúncio (02 §3.4): recusa sentado (<c>table_escrow</c>), dia cheio e intervalo menor que o mínimo
    /// desde o último crédito. Uma sessão aberta com pelo menos metade da vida é devolvida em vez de criar outra (no máximo
    /// duas abertas por usuário; o nonce que sobra expira sozinho).
    /// </summary>
    public async Task<AdSessionResult> CreateSessionAsync(
        Guid userId, DateTimeOffset now, AdLimits limits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Carteira travada até o commit: serializa as sessões do usuário com o crédito dele.
        if (await LockWalletAsync(conn, tx, userId, ct) is null)
            return await Done(tx, new AdSessionResult(AdSessionStatus.NoAccount), ct);

        await using (var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM table_escrow WHERE user_id = @u)", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
                return await Done(tx, new AdSessionResult(AdSessionStatus.Seated), ct);
        }

        var state = await ReadStateAsync(conn, tx, userId, today, ct);
        if (NextAvailableAt(state, now, limits) is { } next)
        {
            var status = state.UsedToday >= limits.MaxPerDay ? AdSessionStatus.DailyLimit : AdSessionStatus.Cooldown;
            return await Done(tx, new AdSessionResult(status, NextAvailableAt: next), ct);
        }
        var slot = (short)(state.UsedToday + 1);

        await using (var cmd = new NpgsqlCommand("""
            SELECT nonce, expires_at FROM ad_sessions
            WHERE user_id = @u AND used_at IS NULL AND expires_at >= @min
            ORDER BY expires_at DESC LIMIT 1
            """, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("min", now + limits.NonceTtl / 2));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var open = new AdSessionResult(AdSessionStatus.Created, r.GetString(0), slot, r.GetFieldValue<DateTimeOffset>(1));
                await r.DisposeAsync();
                return await Done(tx, open, ct);
            }
        }

        var nonce = NewNonce();
        var expires = now + limits.NonceTtl;
        await Exec(conn, tx, "INSERT INTO ad_sessions (nonce, user_id, slot, expires_at) VALUES (@n, @u, @s, @e)", ct,
            new NpgsqlParameter<string>("n", nonce), new NpgsqlParameter<Guid>("u", userId),
            new NpgsqlParameter<short>("s", slot), new NpgsqlParameter<DateTimeOffset>("e", expires));
        await tx.CommitAsync(ct);
        return new AdSessionResult(AdSessionStatus.Created, nonce, slot, expires);
    }

    /// <summary>
    /// Credita um callback SSV já verificado (02 §3.4, passos 2 a 5). Recusa sem efeito nenhum: replay, nonce desconhecido,
    /// usado, vencido ou de outro usuário, e dia sem slot livre. O slot é o menor livre do dia UTC de <paramref name="now"/>.
    /// </summary>
    public async Task<AdCreditResult> CreditAsync(AdCreditClaim claim, DateTimeOffset now, AdLimits limits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(limits);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            // 1. Carteira primeiro (mesma ordem da sessão). Repetições simultâneas do callback esperam aqui e, depois do
            //    commit da primeira, a próxima instrução já enxerga o transaction_id gravado (READ COMMITTED).
            if (await LockWalletAsync(conn, tx, claim.UserId, ct) is not { } balance)
                return await Done(tx, new AdCreditResult(AdCreditStatus.NoAccount), ct);

            // 2. transaction_id inédito (o UNIQUE é a barreira final; isto só evita o erro no caminho comum).
            await using (var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM daily_rewards_log WHERE ad_transaction_id = @t)", conn, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter<string>("t", claim.TransactionId));
                if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
                    return await Done(tx, new AdCreditResult(AdCreditStatus.Duplicate), ct);
            }

            // 3. Nonce: existe, do mesmo usuário, não usado, não vencido.
            await using (var cmd = new NpgsqlCommand(
                "SELECT user_id, expires_at, used_at FROM ad_sessions WHERE nonce = @n FOR UPDATE", conn, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter<string>("n", claim.Nonce));
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) return await Done(tx, new AdCreditResult(AdCreditStatus.UnknownNonce), ct, r);
                var status = r.GetGuid(0) != claim.UserId ? AdCreditStatus.UserMismatch
                    : !r.IsDBNull(2) ? AdCreditStatus.NonceUsed
                    : r.GetFieldValue<DateTimeOffset>(1) <= now ? AdCreditStatus.NonceExpired
                    : AdCreditStatus.Credited;
                if (status != AdCreditStatus.Credited) return await Done(tx, new AdCreditResult(status), ct, r);
            }

            // 4. Slot livre no dia UTC (o UNIQUE e o CHECK 1..3 do log são a barreira final, LED-03).
            var used = new HashSet<int>();
            await using (var cmd = new NpgsqlCommand(
                "SELECT slot FROM daily_rewards_log WHERE user_id = @u AND reward_date = @d AND kind = 'ad'", conn, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", claim.UserId));
                cmd.Parameters.Add(new NpgsqlParameter<DateOnly>("d", today) { NpgsqlDbType = NpgsqlDbType.Date });
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) used.Add(r.GetInt16(0));
            }
            var max = Math.Min(limits.MaxPerDay, AdLimits.MaxSlots);
            var slot = Enumerable.Range(1, Math.Max(0, max)).FirstOrDefault(s => !used.Contains(s));
            if (slot == 0) return await Done(tx, new AdCreditResult(AdCreditStatus.DailyLimit), ct);

            // 5. Log + carteira + ledger + sessão usada, tudo na mesma transação.
            var amount = limits.RewardAmount;
            var after = balance + amount;
            await Exec(conn, tx,
                """
                INSERT INTO daily_rewards_log (user_id, reward_date, kind, slot, amount, ad_transaction_id, created_at)
                VALUES (@u, @d, 'ad', @s, @a, @t, @now)
                """, ct,
                new NpgsqlParameter<Guid>("u", claim.UserId),
                new NpgsqlParameter<DateOnly>("d", today) { NpgsqlDbType = NpgsqlDbType.Date },
                new NpgsqlParameter<short>("s", (short)slot), new NpgsqlParameter<long>("a", amount),
                new NpgsqlParameter<string>("t", claim.TransactionId), new NpgsqlParameter<DateTimeOffset>("now", now));
            if (amount > 0)
            {
                await Exec(conn, tx, "UPDATE wallets SET balance = @b, updated_at = now() WHERE user_id = @u", ct,
                    new NpgsqlParameter<long>("b", after), new NpgsqlParameter<Guid>("u", claim.UserId));
                await Exec(conn, tx,
                    """
                    INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                    VALUES (@u, @a, @b, 'ad_reward', @ref, @key)
                    """, ct,
                    new NpgsqlParameter<Guid>("u", claim.UserId), new NpgsqlParameter<long>("a", amount),
                    new NpgsqlParameter<long>("b", after), new NpgsqlParameter<string>("ref", claim.TransactionId),
                    new NpgsqlParameter<string>("key", LedgerKey(claim.TransactionId)));
                after = await PgSql.SettleDebtAsync(conn, tx, claim.UserId, LedgerKey(claim.TransactionId), ct);
            }
            await Exec(conn, tx, "UPDATE ad_sessions SET used_at = @now WHERE nonce = @n", ct,
                new NpgsqlParameter<DateTimeOffset>("now", now), new NpgsqlParameter<string>("n", claim.Nonce));
            await tx.CommitAsync(ct);
            return new AdCreditResult(AdCreditStatus.Credited, amount, slot, after);
        }
        catch (PostgresException e) when (e.SqlState == UniqueViolation)
        {
            // Corrida que passou das checagens: o banco recusou. Replay (transaction_id/chave) ou slot já tomado.
            await tx.RollbackAsync(CancellationToken.None);
            return new AdCreditResult(e.ConstraintName is "daily_rewards_log_user_id_reward_date_kind_slot_key"
                ? AdCreditStatus.DailyLimit : AdCreditStatus.Duplicate);
        }
    }

    private static async Task<AdsState> ReadStateAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, DateOnly today, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT count(*) FILTER (WHERE reward_date = @d), max(created_at)
            FROM daily_rewards_log WHERE user_id = @u AND kind = 'ad'
            """, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
        cmd.Parameters.Add(new NpgsqlParameter<DateOnly>("d", today) { NpgsqlDbType = NpgsqlDbType.Date });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new AdsState((int)r.GetInt64(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1));
    }

    /// <summary>Saldo com a carteira travada, ou <c>null</c> sem conta ativa (03 §3.8.6; <c>users</c> antes da carteira).</summary>
    private static async Task<long?> LockWalletAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        if (!await PgSql.LockActiveAsync(conn, tx, userId, ct)) return null;
        await using var cmd = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = @u FOR UPDATE", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
        return await cmd.ExecuteScalarAsync(ct) is long b ? b : null;
    }

    private static async Task<T> Done<T>(NpgsqlTransaction tx, T result, CancellationToken ct, NpgsqlDataReader? open = null)
    {
        if (open is not null) await open.DisposeAsync();
        await tx.RollbackAsync(ct);
        return result;
    }

    private static async Task Exec(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
