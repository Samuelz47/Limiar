using System.Buffers.Binary;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Persistence;

/// <summary>
/// Cadastro guest (03 §3.7, D-053). Os hashes já chegam prontos do servidor (SHA-256 com pepper); o banco nunca vê
/// <c>deviceId</c>, IP nem refresh em claro.
/// </summary>
/// <param name="SignupBonus">Fichas do bônus de cadastro (<c>economy.json</c>); só entra se o aparelho nunca recebeu.</param>
/// <param name="MaxGuestsPerIp">Contas guest por <paramref name="IpHash"/> dentro de <paramref name="IpWindow"/> (02 §7: 3 em 24 h).</param>
public sealed record GuestSignup(
    byte[] DeviceHash,
    byte[] IpHash,
    byte[]? NetworkHash,
    string DisplayName,
    long SignupBonus,
    int MaxGuestsPerIp,
    TimeSpan IpWindow,
    byte[] RefreshTokenHash,
    TimeSpan RefreshLifetime);

public enum GuestSignupStatus { Created, IpLimitReached }

/// <param name="Balance">Saldo com que a carteira nasceu (bônus ou 0).</param>
public sealed record GuestSignupResult(GuestSignupStatus Status, Guid UserId, string DisplayName, long Balance, bool BonusGranted)
{
    public static readonly GuestSignupResult IpLimit = new(GuestSignupStatus.IpLimitReached, Guid.Empty, "", 0, false);
}

public enum RefreshStatus
{
    /// <summary>O apresentado foi revogado e o novo gravado.</summary>
    Rotated,
    /// <summary>Hash desconhecido ou vencido. Nada muda.</summary>
    Invalid,
    /// <summary>O apresentado já estava revogado: todos os refresh do usuário foram revogados (04 A4).</summary>
    ReuseDetected,
    /// <summary>Conta <c>banned</c>: todos os refresh do usuário foram revogados.</summary>
    Banned,
}

/// <param name="RevokedCount">Refresh revogados nesta chamada (rotação: 1; reuso/banimento: os que ainda valiam).</param>
public sealed record RefreshResult(RefreshStatus Status, Guid UserId, string? DisplayName, byte[]? DeviceHash, int RevokedCount)
{
    public static readonly RefreshResult Invalid = new(RefreshStatus.Invalid, Guid.Empty, null, null, 0);
}

/// <summary>Persistência do auth guest (03 §5: <c>users</c>, <c>auth_identities</c>, <c>refresh_tokens</c>, <c>wallets</c>, <c>chip_ledger</c>).</summary>
public interface IAuthStore
{
    Task<GuestSignupResult> CreateGuestAsync(GuestSignup signup, CancellationToken ct = default);

    /// <summary>Rotação do refresh (04 A4). <paramref name="newHash"/> só é gravado se o apresentado for válido.</summary>
    Task<RefreshResult> RotateRefreshAsync(byte[] presentedHash, byte[] newHash, TimeSpan lifetime, CancellationToken ct = default);
}

/// <summary>
/// <see cref="IAuthStore"/> no PostgreSQL, em SQL explícito (as travas e a ordem das operações importam mais que o ORM).
/// <list type="bullet">
/// <item><b>Cadastro</b>: uma transação só. Trava consultiva por IP (o limite de 3/24 h não fura com pedidos
/// simultâneos) e depois por aparelho (dois cadastros simultâneos do mesmo aparelho não levam dois bônus), sempre
/// nessa ordem (sem deadlock). O bônus é um lançamento <c>signup_grant</c> no <c>chip_ledger</c> com
/// <c>idempotency_key = 'signup:{hex(device_hash)}'</c>: o <c>UNIQUE</c> é a última barreira do "1× por aparelho"
/// (regra de ouro 5: a carteira só nasce com saldo junto do lançamento).</item>
/// <item><b>Refresh</b>: <c>SELECT … FOR UPDATE</c> na linha do token. Dois refresh simultâneos com o mesmo token
/// esperam um pelo outro: o 2º acha o token revogado e trata como reuso (revoga todos).</item>
/// </list>
/// O relógio é o do banco (<c>now()</c>): janela de IP, vencimento e revogação usam a mesma fonte.
/// </summary>
public sealed class PgAuthStore(NpgsqlDataSource dataSource) : IAuthStore
{
    public const string SignupKeyPrefix = "signup:";

    // Espaços das travas consultivas de 2 argumentos (pg_advisory_xact_lock(int, int)): "LMa1"/"LMa2".
    private const int IpLockSpace = 0x4C4D6131;
    private const int DeviceLockSpace = 0x4C4D6132;

    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    public static string SignupIdempotencyKey(byte[] deviceHash) => SignupKeyPrefix + Convert.ToHexStringLower(deviceHash);

    public async Task<GuestSignupResult> CreateGuestAsync(GuestSignup s, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.DeviceHash is not { Length: 32 }) throw new ArgumentException("DeviceHash precisa ter 32 bytes.", nameof(s));
        if (s.IpHash is not { Length: 32 }) throw new ArgumentException("IpHash precisa ter 32 bytes.", nameof(s));
        if (s.RefreshTokenHash is not { Length: 32 }) throw new ArgumentException("RefreshTokenHash precisa ter 32 bytes.", nameof(s));
        ArgumentException.ThrowIfNullOrWhiteSpace(s.DisplayName);
        ArgumentOutOfRangeException.ThrowIfNegative(s.SignupBonus);
        ArgumentOutOfRangeException.ThrowIfLessThan(s.MaxGuestsPerIp, 1);

        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await LockAsync(conn, tx, IpLockSpace, s.IpHash, ct);
        var recent = await ScalarAsync<long>(conn, tx,
            "SELECT count(*) FROM users WHERE signup_ip_hash = @ip AND created_at > now() - @window",
            ct, P("ip", s.IpHash), P("window", s.IpWindow));
        if (recent >= s.MaxGuestsPerIp)
        {
            await tx.RollbackAsync(ct);
            return GuestSignupResult.IpLimit;
        }

        await LockAsync(conn, tx, DeviceLockSpace, s.DeviceHash, ct);
        var key = SignupIdempotencyKey(s.DeviceHash);
        var grant = s.SignupBonus > 0 && !await ScalarAsync<bool>(conn, tx,
            "SELECT EXISTS (SELECT 1 FROM chip_ledger WHERE idempotency_key = @key)", ct, P("key", key));
        var balance = grant ? s.SignupBonus : 0L;

        var userId = await ScalarAsync<Guid>(conn, tx,
            """
            INSERT INTO users (display_name, device_hash, signup_ip_hash, signup_net_hash)
            VALUES (@name, @device, @ip, @net) RETURNING id
            """,
            ct, P("name", s.DisplayName), P("device", s.DeviceHash), P("ip", s.IpHash),
            new NpgsqlParameter("net", NpgsqlDbType.Bytea) { Value = (object?)s.NetworkHash ?? DBNull.Value });

        await ExecAsync(conn, tx,
            "INSERT INTO auth_identities (user_id, provider, provider_subject) VALUES (@u, 'guest', @u::text)",
            ct, P("u", userId));
        await ExecAsync(conn, tx, "INSERT INTO wallets (user_id, balance) VALUES (@u, @b)", ct, P("u", userId), P("b", balance));
        if (grant)
        {
            await ExecAsync(conn, tx,
                """
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES (@u, @b, @b, 'signup_grant', @u::text, @key)
                """,
                ct, P("u", userId), P("b", balance), P("key", key));
        }
        await InsertRefreshAsync(conn, tx, userId, s.RefreshTokenHash, s.RefreshLifetime, ct);

        await tx.CommitAsync(ct);
        return new GuestSignupResult(GuestSignupStatus.Created, userId, s.DisplayName, balance, grant);
    }

    public async Task<RefreshResult> RotateRefreshAsync(byte[] presentedHash, byte[] newHash, TimeSpan lifetime, CancellationToken ct = default)
    {
        if (presentedHash is not { Length: 32 }) throw new ArgumentException("presentedHash precisa ter 32 bytes.", nameof(presentedHash));
        if (newHash is not { Length: 32 }) throw new ArgumentException("newHash precisa ter 32 bytes.", nameof(newHash));

        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        long tokenId;
        Guid userId;
        bool revoked, expired;
        await using (var cmd = Command(conn, tx,
            """
            SELECT id, user_id, revoked_at IS NOT NULL, expires_at <= now()
            FROM refresh_tokens WHERE token_hash = @h FOR UPDATE
            """, P("h", presentedHash)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
            {
                await r.DisposeAsync();
                await tx.RollbackAsync(ct);
                return RefreshResult.Invalid;
            }
            tokenId = r.GetInt64(0);
            userId = r.GetGuid(1);
            revoked = r.GetBoolean(2);
            expired = r.GetBoolean(3);
        }

        if (revoked)
        {
            // Reuso de refresh revogado: alguém tem uma cópia (roubo ou repetição). Derruba a família inteira (04 A4).
            var n = await RevokeAllAsync(conn, tx, userId, ct);
            await tx.CommitAsync(ct);
            return new RefreshResult(RefreshStatus.ReuseDetected, userId, null, null, n);
        }
        if (expired)
        {
            await tx.RollbackAsync(ct);
            return RefreshResult.Invalid;
        }

        string status, name;
        byte[] device;
        await using (var cmd = Command(conn, tx, "SELECT status, display_name, device_hash FROM users WHERE id = @u", P("u", userId)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct); // FK garante a linha
            status = r.GetString(0);
            name = r.GetString(1);
            device = (byte[])r[2];
        }

        if (!string.Equals(status, "active", StringComparison.Ordinal))
        {
            var n = await RevokeAllAsync(conn, tx, userId, ct);
            await tx.CommitAsync(ct);
            return new RefreshResult(RefreshStatus.Banned, userId, null, null, n);
        }

        await ExecAsync(conn, tx, "UPDATE refresh_tokens SET revoked_at = now() WHERE id = @id", ct, P("id", tokenId));
        await InsertRefreshAsync(conn, tx, userId, newHash, lifetime, ct);
        await ExecAsync(conn, tx, "UPDATE users SET last_seen_at = now() WHERE id = @u", ct, P("u", userId));
        await tx.CommitAsync(ct);
        return new RefreshResult(RefreshStatus.Rotated, userId, name, device, 1);
    }

    private static Task InsertRefreshAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, byte[] hash, TimeSpan lifetime, CancellationToken ct) =>
        ExecAsync(conn, tx, "INSERT INTO refresh_tokens (user_id, token_hash, expires_at) VALUES (@u, @h, now() + @life)",
            ct, P("u", userId), P("h", hash), P("life", lifetime));

    private static Task<int> RevokeAllAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct) =>
        ExecAsync(conn, tx, "UPDATE refresh_tokens SET revoked_at = now() WHERE user_id = @u AND revoked_at IS NULL", ct, P("u", userId));

    /// <summary>Trava consultiva da transação; a chave são os 4 primeiros bytes do hash (colisão só serializa à toa).</summary>
    private static Task<int> LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int space, byte[] hash, CancellationToken ct) =>
        ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(@space, @key)", ct,
            P("space", space), P("key", BinaryPrimitives.ReadInt32BigEndian(hash)));

    private static NpgsqlParameter P<T>(string name, T value) => new NpgsqlParameter<T>(name, value);

    private static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params NpgsqlParameter[] ps)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        return cmd;
    }

    private static async Task<int> ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = Command(conn, tx, sql, ps);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = Command(conn, tx, sql, ps);
        return (T)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
