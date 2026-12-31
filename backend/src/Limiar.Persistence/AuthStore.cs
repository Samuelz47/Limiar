using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

/// <summary>
/// Cadastro guest (03 §3.7, D-050). Os hashes já chegam prontos do servidor (SHA-256 com pepper); o banco nunca vê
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
    /// <summary>O apresentado foi revogado e o novo gravado (ou, na janela da D-053, o sucessor intocado trocado por um novo).</summary>
    Rotated,
    /// <summary>Hash desconhecido ou vencido. Nada muda.</summary>
    Invalid,
    /// <summary>O apresentado já estava revogado: todos os refresh do usuário foram revogados (04 A4).</summary>
    ReuseDetected,
    /// <summary>
    /// Conta <c>banned</c>. Nenhuma chave muda (P-565): a apresentada continua sendo a do dono, recusada enquanto durar a suspensão, e volta a
    /// valer se ela for desfeita.
    /// </summary>
    Banned,
}

/// <param name="DeviceHash">Aparelho da sessão (03 §3.8.5); numa chave anterior à D-177, o do cadastro.</param>
/// <param name="RevokedCount">Refresh revogados nesta chamada (rotação: 1; reuso: os que ainda valiam; conta suspensa: 0).</param>
/// <param name="InReuseWindow">A rotação foi a repetição de uma rotação recente (janela de tolerância da D-053, 04 A4).</param>
/// <param name="SignupDeviceHash">Aparelho do cadastro.</param>
public sealed record RefreshResult(
    RefreshStatus Status, Guid UserId, string? DisplayName, byte[]? DeviceHash, int RevokedCount, bool InReuseWindow = false,
    byte[]? SignupDeviceHash = null)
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
/// <c>idempotency_key = 'signup:{userId}'</c>, e o "1× por aparelho" é a chave primária de <c>signup_marks</c> (03 §5.1): o
/// ledger não se edita, e com o hash do aparelho na chave ele ficaria lá depois de a conta ser excluída (regra de ouro 5: a
/// carteira só nasce com saldo junto do lançamento).</item>
/// <item><b>Refresh</b>: trava a linha de <c>users</c> (<c>FOR NO KEY UPDATE</c>) e só depois a do token, a mesma ordem da
/// exclusão (SEC-R222-04). Dois refresh simultâneos com o mesmo token
/// esperam um pelo outro: o 2º acha o token revogado por rotação há instantes. Janela de tolerância (D-053, 04 A4):
/// revogado <b>por rotação</b> há ≤ <see cref="ReuseWindow"/> e com o sucessor (o refresh emitido naquela rotação) ainda
/// não usado nem revogado → é a repetição da mesma rotação (resposta perdida, pedido duplo): o sucessor é revogado
/// (<c>replaced</c>) e um novo par é emitido, e a família continua com um só refresh válido. Fora disso (mais de 60 s,
/// sucessor já usado ou revogado, ou o apresentado revogado por reuso/banimento/troca) → reuso: revoga todos. A ordem
/// das travas é predecessor → sucessor; a rotação comum trava só o apresentado, então não há ciclo.</item>
/// </list>
/// O relógio é o do banco (<c>now()</c>): janela de IP, vencimento e revogação usam a mesma fonte.
/// </summary>
public sealed class PgAuthStore(NpgsqlDataSource dataSource) : IAuthStore
{
    public const string SignupKeyPrefix = "signup:";

    /// <summary>Janela de tolerância do reuso de refresh (D-053, 04 A4).</summary>
    public static readonly TimeSpan ReuseWindow = TimeSpan.FromSeconds(60);

    // Motivos de revogação (refresh_tokens.revoked_reason, D-053).
    internal const string Rotated = "rotated";
    internal const string Replaced = "replaced";
    internal const string Reuse = "reuse";
    internal const string BannedReason = "banned"; // só em linhas anteriores à D-197
    /// <summary>Sessão encerrada por outro aparelho ou pela troca de conta (03 §3.8.5): usá-la não é reuso.</summary>
    internal const string Ended = "ended";

    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    public static string SignupIdempotencyKey(Guid userId) => SignupKeyPrefix + userId.ToString("D");

    /// <summary>Marca do bônus de um aparelho (03 §5.1): <c>sha256('limiar:mark:device:' ‖ device_hash)</c>.</summary>
    public static byte[] DeviceMark(byte[] deviceHash) => SHA256.HashData([.. "limiar:mark:device:"u8, .. deviceHash]);

    /// <summary>Marca do bônus de um perfil de loja (03 §5.1): <c>sha256('limiar:mark:store:' ‖ provider_subject)</c>.</summary>
    public static byte[] StoreMark(string providerSubject) => SHA256.HashData(Encoding.UTF8.GetBytes("limiar:mark:store:" + providerSubject));

    public async Task<GuestSignupResult> CreateGuestAsync(GuestSignup s, CancellationToken ct = default)
    {
        Validate(s);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var result = await CreateAccountAsync(conn, tx, s, null, ct);
        if (result.Status == GuestSignupStatus.Created) await tx.CommitAsync(ct);
        else await tx.RollbackAsync(ct);
        return result;
    }

    internal static void Validate(GuestSignup s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.DeviceHash is not { Length: 32 }) throw new ArgumentException("DeviceHash precisa ter 32 bytes.", nameof(s));
        if (s.IpHash is not { Length: 32 }) throw new ArgumentException("IpHash precisa ter 32 bytes.", nameof(s));
        if (s.RefreshTokenHash is not { Length: 32 }) throw new ArgumentException("RefreshTokenHash precisa ter 32 bytes.", nameof(s));
        ArgumentException.ThrowIfNullOrWhiteSpace(s.DisplayName);
        ArgumentOutOfRangeException.ThrowIfNegative(s.SignupBonus);
        ArgumentOutOfRangeException.ThrowIfLessThan(s.MaxGuestsPerIp, 1);
    }

    /// <summary>
    /// O cadastro, dentro da transação de quem chama (que a grava só em <c>Created</c>). Com <paramref name="store"/>, a conta já
    /// nasce vinculada ao perfil da loja, e o bônus exige que <b>nem</b> o aparelho <b>nem</b> o perfil o tenham usado (03 §3.8.3);
    /// quem chama já travou o perfil e conferiu que ele está livre.
    /// </summary>
    internal static async Task<GuestSignupResult> CreateAccountAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, GuestSignup s, StoreIdentity? store, CancellationToken ct)
    {
        await LockAsync(conn, tx, IpLockSpace, s.IpHash, ct);
        var recent = await ScalarAsync<long>(conn, tx,
            "SELECT count(*) FROM users WHERE signup_ip_hash = @ip AND created_at > now() - @window",
            ct, P("ip", s.IpHash), P("window", s.IpWindow));
        if (recent >= s.MaxGuestsPerIp) return GuestSignupResult.IpLimit;

        await LockAsync(conn, tx, DeviceLockSpace, s.DeviceHash, ct);
        List<byte[]> marks = [DeviceMark(s.DeviceHash)];
        if (store is not null) marks.Add(StoreMark(store.Subject));
        var grant = await UseMarksAsync(conn, tx, marks, ct) && s.SignupBonus > 0;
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
        if (store is not null) await InsertIdentityAsync(conn, tx, userId, store, ct);
        await ExecAsync(conn, tx, "INSERT INTO wallets (user_id, balance) VALUES (@u, @b)", ct, P("u", userId), P("b", balance));
        if (grant)
        {
            await ExecAsync(conn, tx,
                """
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES (@u, @b, @b, 'signup_grant', @u::text, @key)
                """,
                ct, P("u", userId), P("b", balance), P("key", SignupIdempotencyKey(userId)));
        }
        await PgShopStore.GrantDefaultsAsync(conn, tx, userId, ct); // itens grátis + equipado padrão (02 §4)
        await InsertRefreshAsync(conn, tx, userId, s.RefreshTokenHash, s.RefreshLifetime, s.DeviceHash, ct);
        return new GuestSignupResult(GuestSignupStatus.Created, userId, s.DisplayName, balance, grant);
    }

    internal static Task<int> InsertIdentityAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, StoreIdentity store, CancellationToken ct) =>
        ExecAsync(conn, tx, "INSERT INTO auth_identities (user_id, provider, provider_subject) VALUES (@u, @p, @s)",
            ct, P("u", userId), P("p", store.Provider), P("s", store.Subject));

    /// <summary>
    /// Marca o bônus como usado e com conta viva (<c>release_on</c> nulo). <c>true</c> só se nenhuma das marcas existia. Sempre na
    /// ordem do hash, a mesma da exclusão.
    /// </summary>
    internal static async Task<bool> UseMarksAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IEnumerable<byte[]> marks, CancellationToken ct)
    {
        var fresh = true;
        foreach (var mark in marks.OrderBy(Convert.ToHexString, StringComparer.Ordinal))
        {
            if (await ExecAsync(conn, tx, "INSERT INTO signup_marks (subject_hash) VALUES (@m) ON CONFLICT DO NOTHING", ct, P("m", mark)) == 1) continue;
            fresh = false;
            await ExecAsync(conn, tx, "UPDATE signup_marks SET release_on = NULL WHERE subject_hash = @m", ct, P("m", mark));
        }
        return fresh;
    }

    /// <summary>Linha de <c>users</c> travada por quem emite sessão ou vincula.</summary>
    internal sealed record LockedUser(string Status, string DisplayName, byte[]? DeviceHash)
    {
        public bool Active => Status == "active";
    }

    /// <summary>
    /// <c>FOR NO KEY UPDATE</c> direto (03 §5.1): quem emite sessão atualiza <c>last_seen_at</c>, e um <c>FOR SHARE</c> antes
    /// fecharia ciclo entre dois pedidos. Não segura a chave estrangeira de um cash-out em andamento.
    /// </summary>
    internal static async Task<LockedUser?> LockUserAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx,
            "SELECT status, display_name, device_hash FROM users WHERE id = @u FOR NO KEY UPDATE", P("u", userId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new LockedUser(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : (byte[])r[2]) : null;
    }

    public async Task<RefreshResult> RotateRefreshAsync(byte[] presentedHash, byte[] newHash, TimeSpan lifetime, CancellationToken ct = default)
    {
        if (presentedHash is not { Length: 32 }) throw new ArgumentException("presentedHash precisa ter 32 bytes.", nameof(presentedHash));
        if (newHash is not { Length: 32 }) throw new ArgumentException("newHash precisa ter 32 bytes.", nameof(newHash));

        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // O dono sai sem trava; a conta é travada antes do token (03 §5.1), e o token é lido de novo.
        Guid userId;
        await using (var owner = Command(conn, tx, "SELECT user_id FROM refresh_tokens WHERE token_hash = @h", P("h", presentedHash)))
        {
            if (await owner.ExecuteScalarAsync(ct) is not Guid id) return RefreshResult.Invalid;
            userId = id;
        }
        if (await LockUserAsync(conn, tx, userId, ct) is not { } user) return RefreshResult.Invalid;

        long tokenId;
        bool revoked, expired, inWindow;
        string? reason;
        long? successor;
        byte[]? device;
        await using (var cmd = Command(conn, tx,
            """
            SELECT id, revoked_at IS NOT NULL, expires_at <= now(), revoked_reason,
                   revoked_at IS NOT NULL AND revoked_at >= now() - @window, replaced_by, device_hash
            FROM refresh_tokens WHERE token_hash = @h FOR UPDATE
            """, P("h", presentedHash), P("window", ReuseWindow)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return RefreshResult.Invalid; // a exclusão da conta o apagou enquanto esperávamos
            tokenId = r.GetInt64(0);
            revoked = r.GetBoolean(1);
            expired = r.GetBoolean(2);
            reason = r.IsDBNull(3) ? null : r.GetString(3);
            inWindow = r.GetBoolean(4);
            successor = r.IsDBNull(5) ? null : r.GetInt64(5);
            device = r.IsDBNull(6) ? null : (byte[])r[6];
        }

        if (reason == Ended) return RefreshResult.Invalid;
        var banned = user.Status == "banned";
        var repeat = false;
        // Chave derrubada pela suspensão antes da D-197: segue recusada como suspensa, e não como roubo (P-565).
        if (revoked && !(banned && !expired && reason == BannedReason))
        {
            // D-053: repetição da rotação (resposta perdida, pedido duplo)? Só se o apresentado saiu por rotação há ≤ 60 s
            // e o sucessor emitido nela ainda vale (não foi usado: usar revoga por rotação; nem revogado por outro motivo).
            var heir = reason == Rotated && successor is { } s ? await LockSuccessorAsync(conn, tx, s, userId, ct) : default;
            if (heir.Ended) return RefreshResult.Invalid; // a sessão foi encerrada por outro aparelho: não é roubo
            repeat = inWindow && heir.Live;
            if (!repeat)
            {
                // Reuso de refresh revogado: alguém tem uma cópia (roubo ou repetição). Derruba a família inteira (04 A4).
                var n = await RevokeAllAsync(conn, tx, userId, Reuse, ct);
                await DropPushAsync(conn, tx, userId, ct);
                await tx.CommitAsync(ct);
                return new RefreshResult(RefreshStatus.ReuseDetected, userId, null, null, n);
            }
        }
        else if (expired)
        {
            return RefreshResult.Invalid;
        }

        if (banned)
        {
            // P-565: a chave não é revogada. O last_seen_at diz à revisão quando o app desta conta recebeu o aviso.
            await TouchAsync(conn, tx, userId, ct);
            await tx.CommitAsync(ct);
            return new RefreshResult(RefreshStatus.Banned, userId, null, null, 0);
        }
        if (!user.Active) return RefreshResult.Invalid;

        var next = await InsertRefreshAsync(conn, tx, userId, newHash, lifetime, device, ct);
        if (repeat)
        {
            // O sucessor nunca usado sai ("replaced", fora da janela se aparecer depois) e o predecessor passa a apontar o
            // novo; o revoked_at dele não muda, então a janela continua contada da rotação original.
            await ExecAsync(conn, tx,
                "UPDATE refresh_tokens SET revoked_at = now(), revoked_reason = @why, replaced_by = @next WHERE id = @id",
                ct, P("id", successor!.Value), P("why", Replaced), P("next", next));
            await ExecAsync(conn, tx, "UPDATE refresh_tokens SET replaced_by = @next WHERE id = @id", ct, P("id", tokenId), P("next", next));
        }
        else
        {
            await ExecAsync(conn, tx,
                "UPDATE refresh_tokens SET revoked_at = now(), revoked_reason = @why, replaced_by = @next WHERE id = @id",
                ct, P("id", tokenId), P("why", Rotated), P("next", next));
        }
        await TouchAsync(conn, tx, userId, ct);
        await tx.CommitAsync(ct);
        return new RefreshResult(RefreshStatus.Rotated, userId, user.DisplayName, device ?? user.DeviceHash, 1, InReuseWindow: repeat, user.DeviceHash);
    }

    /// <summary>Trava o sucessor (mesmo usuário) e diz se ele ainda vale, ou se saiu porque a sessão foi encerrada.</summary>
    private static async Task<(bool Live, bool Ended)> LockSuccessorAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, Guid userId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx,
            """
            SELECT revoked_at IS NULL AND expires_at > now(), COALESCE(revoked_reason = @ended, false)
              FROM refresh_tokens WHERE id = @id AND user_id = @u FOR UPDATE
            """, P("id", id), P("u", userId), P("ended", Ended));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetBoolean(0), r.GetBoolean(1)) : default;
    }

    internal static Task<int> TouchAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct) =>
        ExecAsync(conn, tx, "UPDATE users SET last_seen_at = now() WHERE id = @u", ct, P("u", userId));

    internal static Task<long> InsertRefreshAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, byte[] hash, TimeSpan lifetime, byte[]? device, CancellationToken ct) =>
        ScalarAsync<long>(conn, tx,
            "INSERT INTO refresh_tokens (user_id, token_hash, expires_at, device_hash) VALUES (@u, @h, now() + @life, @d) RETURNING id",
            ct, P("u", userId), P("h", hash), P("life", lifetime),
            new NpgsqlParameter("d", NpgsqlDbType.Bytea) { Value = (object?)device ?? DBNull.Value });

    /// <summary>
    /// Aparelho da conta sem sessão viva deixa de receber notificação dela (03 §3.11.3). Com a linha de <c>users</c> travada.
    /// </summary>
    internal static Task<int> DropPushAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct) =>
        ExecAsync(conn, tx, $"DELETE FROM push_devices p WHERE p.user_id = @u AND NOT {LiveSession("p.user_id", "p.device_hash")}", ct, P("u", userId));

    /// <summary>A conta tem sessão viva neste aparelho? Chave anterior à D-177 não diz o aparelho: vale o do cadastro.</summary>
    internal static string LiveSession(string user, string device) => $"""
        EXISTS (SELECT FROM refresh_tokens t JOIN users o ON o.id = t.user_id
                 WHERE t.user_id = {user} AND t.revoked_at IS NULL AND t.expires_at > now() AND COALESCE(t.device_hash, o.device_hash) = {device})
        """;

    private static Task<int> RevokeAllAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, string reason, CancellationToken ct) =>
        ExecAsync(conn, tx, "UPDATE refresh_tokens SET revoked_at = now(), revoked_reason = @why WHERE user_id = @u AND revoked_at IS NULL",
            ct, P("u", userId), P("why", reason));
}
