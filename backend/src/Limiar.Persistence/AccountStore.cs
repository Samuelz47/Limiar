using Npgsql;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

/// <summary>
/// Perfil da loja já provado (03 §3.8). <c>Subject</c> = hex(HMAC-SHA256(pepper, provider ‖ ':' ‖ id do jogador)); o id em claro
/// nunca chega aqui.
/// </summary>
public sealed record StoreIdentity(string Provider, string Subject);

/// <summary>Uma sessão aberta. <c>DeviceHash</c>: aparelho da sessão; <c>SignupDeviceHash</c>: o do cadastro.</summary>
public sealed record AccountSession(Guid UserId, string DisplayName, byte[] DeviceHash, byte[] SignupDeviceHash);

public enum AccountStatus
{
    Ok,
    /// <summary>O refresh apresentado não vale ou não é da conta do JWT.</summary>
    InvalidRefresh,
    Banned,
    Deleting,
    /// <summary>Limite de contas novas por IP.</summary>
    IpLimit,
    /// <summary>O perfil já é de outra conta (<see cref="LinkResult.Conflict"/>).</summary>
    Conflict,
    /// <summary>A conta já tem outro perfil dessa loja.</summary>
    AlreadyLinked,
    /// <summary>A conta em uso tem <c>table_escrow</c>.</summary>
    Seated,
    /// <summary>O vínculo mudou desde o conflito.</summary>
    Stale,
}

public sealed record StoreSignInResult(AccountStatus Status, AccountSession? Session = null, bool Created = false);

/// <summary>As duas contas de um conflito, para o jogador escolher. Saldos da carteira, sem o que está em mesa.</summary>
public sealed record LinkConflict(
    Guid SavedUser, string SavedName, long SavedBalance, DateTimeOffset SavedCreatedAt, string CurrentName, long CurrentBalance, bool CurrentLinked);

public sealed record LinkResult(AccountStatus Status, LinkConflict? Conflict = null);

public sealed record SwitchResult(AccountStatus Status, AccountSession? Session = null);

/// <summary>O que <c>GET /api/me</c> mostra do vínculo e do pedido de exclusão feito pela web.</summary>
public sealed record AccountInfo(bool Google, bool Apple, DateTimeOffset? DeletionScheduledFor);

/// <summary>Uma linha por tipo de dado apagado (03 §3.8.8).</summary>
public sealed record PurgeResult(int SignupHashes, int RefreshKeys, int AdSessions, int Flags, int Marks, int Purchases = 0)
{
    public bool MoreSocial { get; init; }
    public int Total => SignupHashes + RefreshKeys + AdSessions + Flags + Marks + Purchases;
    public int Largest => new[] { SignupHashes, RefreshKeys, AdSessions, Flags, Marks, Purchases }.Max();
    public static PurgeResult operator +(PurgeResult a, PurgeResult b) => new(
        a.SignupHashes + b.SignupHashes, a.RefreshKeys + b.RefreshKeys, a.AdSessions + b.AdSessions, a.Flags + b.Flags, a.Marks + b.Marks,
        a.Purchases + b.Purchases);
}

/// <summary>
/// Vínculo com a loja, sessões por aparelho e exclusão (03 §3.8 e §5.1). Vincular, entrar e trocar nunca lançam no ledger; a única
/// ficha que nasce é a do bônus de cadastro. Ordem das travas: perfil da loja → IP → aparelho → linha de <c>users</c> (na troca,
/// as duas contas na ordem do id) → <c>refresh_tokens</c>. O que apaga dados são as funções do <c>limiar_owner</c>
/// (<see cref="AccountModel"/>); daqui só saem as chamadas.
/// </summary>
public sealed class PgAccountStore(NpgsqlDataSource dataSource)
{
    /// <summary>Aparelhos com sessão ao mesmo tempo (03 §3.8.5).</summary>
    public const int MaxSessions = 5;

    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    // ------------------------------------------------------------------ entrar, vincular, trocar

    /// <summary>
    /// Entra na conta do perfil da loja ou, se ele estiver livre, cria uma já vinculada. <paramref name="signup"/> traz o
    /// aparelho e o refresh da sessão nova nos dois casos.
    /// </summary>
    public async Task<StoreSignInResult> SignInWithStoreAsync(StoreIdentity store, GuestSignup signup, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        PgAuthStore.Validate(signup);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockStoreAsync(conn, tx, store, ct);

        if (await FindOwnerAsync(conn, tx, store, ct) is { } userId
            && await PgAuthStore.LockUserAsync(conn, tx, userId, ct) is { } user && user.Status != "deleted")
        {
            if (Refusal(user) is { } refused) return new StoreSignInResult(refused);
            await OpenSessionAsync(conn, tx, userId, user, signup.DeviceHash, signup.RefreshTokenHash, signup.RefreshLifetime, ct);
            await tx.CommitAsync(ct);
            return new StoreSignInResult(AccountStatus.Ok, new AccountSession(userId, user.DisplayName, signup.DeviceHash, user.DeviceHash!));
        }

        // Livre, ou a conta terminou de ser excluída enquanto esperávamos a linha dela (o vínculo saiu na mesma transação).
        if (await IsBlockedAsync(conn, tx, store, ct)) return new StoreSignInResult(AccountStatus.Banned);
        var created = await PgAuthStore.CreateAccountAsync(conn, tx, signup, store, ct);
        if (created.Status == GuestSignupStatus.IpLimitReached) return new StoreSignInResult(AccountStatus.IpLimit);
        await tx.CommitAsync(ct);
        return new StoreSignInResult(AccountStatus.Ok,
            new AccountSession(created.UserId, created.DisplayName, signup.DeviceHash, signup.DeviceHash), Created: true);
    }

    /// <summary>O refresh está vivo e é desta conta? Só leitura, antes de consultar a loja (SEC-R222-01).</summary>
    public async Task<bool> IsLiveRefreshAsync(Guid userId, byte[] refreshHash, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        return await FindLiveRefreshAsync(conn, null, userId, refreshHash, ct) is not null;
    }

    public async Task<LinkResult> LinkAsync(Guid userId, byte[] refreshHash, StoreIdentity store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockStoreAsync(conn, tx, store, ct);
        if (await PgAuthStore.LockUserAsync(conn, tx, userId, ct) is not { } current
            || await FindLiveRefreshAsync(conn, tx, userId, refreshHash, ct) is null) return new LinkResult(AccountStatus.InvalidRefresh);
        if (Refusal(current) is { } refused) return new LinkResult(refused);

        var owner = await FindOwnerAsync(conn, tx, store, ct);
        if (owner == userId) return new LinkResult(AccountStatus.Ok);
        var linked = await ScalarAsync<bool>(conn, tx, "SELECT EXISTS (SELECT 1 FROM auth_identities WHERE user_id = @u AND provider = @p)",
            ct, P("u", userId), P("p", store.Provider));
        if (owner is { } saved) return await ConflictAsync(conn, tx, saved, userId, current.DisplayName, linked, ct);
        if (linked) return new LinkResult(AccountStatus.AlreadyLinked);
        if (await IsBlockedAsync(conn, tx, store, ct)) return new LinkResult(AccountStatus.Banned);

        await PgAuthStore.InsertIdentityAsync(conn, tx, userId, store, ct);
        await PgAuthStore.UseMarksAsync(conn, tx, [PgAuthStore.StoreMark(store.Subject)], ct); // o perfil conta como "bônus já usado"
        await tx.CommitAsync(ct);
        return new LinkResult(AccountStatus.Ok);
    }

    /// <summary>
    /// Troca a sessão deste aparelho para a conta salva. Confere de novo o vínculo, o status das duas e o escrow, com as duas
    /// linhas de <c>users</c> travadas: um buy-in da conta deixada espera por aqui ou já aparece.
    /// </summary>
    public async Task<SwitchResult> SwitchAsync(
        Guid from, byte[] refreshHash, Guid to, StoreIdentity store, byte[] newRefreshHash, TimeSpan lifetime, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var users = new Dictionary<Guid, PgAuthStore.LockedUser?>();
        foreach (var id in new[] { from, to }.Order()) users[id] = await PgAuthStore.LockUserAsync(conn, tx, id, ct);

        if (users[from] is not { } left || await FindLiveRefreshAsync(conn, tx, from, refreshHash, ct) is not { } key)
            return new SwitchResult(AccountStatus.InvalidRefresh);
        if (Refusal(left) is { } leftRefused) return new SwitchResult(leftRefused);
        if (await FindOwnerAsync(conn, tx, store, ct) != to || users[to] is not { } saved) return new SwitchResult(AccountStatus.Stale);
        if (Refusal(saved) is { } savedRefused) return new SwitchResult(savedRefused);
        if (await ScalarAsync<bool>(conn, tx, "SELECT EXISTS (SELECT 1 FROM table_escrow WHERE user_id = @u)", ct, P("u", from)))
            return new SwitchResult(AccountStatus.Seated);

        var device = key.DeviceHash ?? left.DeviceHash!;
        await EndDeviceSessionsAsync(conn, tx, from, device, ct);
        await PgAuthStore.DropPushAsync(conn, tx, from, ct);
        await OpenSessionAsync(conn, tx, to, saved, device, newRefreshHash, lifetime, ct);
        await tx.CommitAsync(ct);
        return new SwitchResult(AccountStatus.Ok, new AccountSession(to, saved.DisplayName, device, saved.DeviceHash!));
    }

    // ------------------------------------------------------------------ exclusão

    /// <summary>Passo 1 pelo app (03 §3.8.6): confere o refresh e marca, na mesma transação.</summary>
    public async Task<AccountStatus> RequestDeletionAsync(Guid userId, byte[] refreshHash, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (await PgAuthStore.LockUserAsync(conn, tx, userId, ct) is null || await FindLiveRefreshAsync(conn, tx, userId, refreshHash, ct) is null)
            return AccountStatus.InvalidRefresh;
        await ScalarAsync<string>(conn, tx, "SELECT limiar_request_deletion(@u, 'app', NULL, NULL)", ct, P("u", userId));
        await tx.CommitAsync(ct);
        return AccountStatus.Ok;
    }

    /// <summary>Desfaz o pedido feito pela web; <c>false</c> se não havia.</summary>
    public async Task<bool> CancelDeletionAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        return await ScalarAsync<bool>(conn, null, "SELECT limiar_cancel_deletion(@u)", ct, P("u", userId));
    }

    /// <summary>Passo 3: apaga. <c>false</c> enquanto houver escrow da conta. Repetir depois de feito não muda nada.</summary>
    public async Task<bool> FinalizeDeletionAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        return await ScalarAsync<string>(conn, null, "SELECT limiar_finalize_deletion(@u)", ct, P("u", userId)) == "deleted";
    }

    /// <summary>Pedidos da web com a espera vencida.</summary>
    public Task<List<Guid>> ListDueDeletionsAsync(CancellationToken ct = default) =>
        ListAsync("SELECT id FROM users WHERE deletion_scheduled_at <= now() ORDER BY deletion_scheduled_at LIMIT 200", r => r.GetGuid(0), ct);

    /// <summary>Vence um pedido da web: <c>true</c> = marcada; <c>false</c> = o pedido caiu ou não estava vencido.</summary>
    public async Task<bool> ExpireDeletionWaitAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        return await ScalarAsync<string>(conn, null, "SELECT limiar_expire_deletion_wait(@u)", ct, P("u", userId)) == "marked";
    }

    /// <summary>Contas marcadas e ainda não apagadas, com a hora da marcação.</summary>
    public Task<List<(Guid User, DateTimeOffset Since)>> ListDeletingAsync(CancellationToken ct = default) =>
        ListAsync("SELECT id, deletion_requested_at FROM users WHERE status = 'deleting' ORDER BY deletion_requested_at LIMIT 200",
            r => (r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1)), ct);

    /// <summary>
    /// Contas cujo JWT ainda não vencido tem de ser recusado: suspensas, saindo, e excluídas há menos de
    /// <paramref name="window"/> (depois disso nenhum JWT delas vale).
    /// </summary>
    public Task<List<Guid>> ListBlockedAsync(TimeSpan window, CancellationToken ct = default) =>
        ListAsync("SELECT id FROM users WHERE status <> 'active' AND (status IN ('banned', 'deleting') OR deleted_at > now() - @w)",
            r => r.GetGuid(0), ct, P("w", window));

    /// <summary>
    /// Vínculos e pedido de exclusão em aberto; <c>null</c> sem conta. Com pedido em aberto, ver esta resposta conta como uso da
    /// conta (<c>last_seen_at</c>): o app aberto com um JWT ainda válido não passa pelo refresh.
    /// </summary>
    public async Task<AccountInfo?> GetInfoAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        AccountInfo info;
        await using (var cmd = Command(conn, null,
            """
            SELECT EXISTS (SELECT 1 FROM auth_identities WHERE user_id = u.id AND provider = 'google'),
                   EXISTS (SELECT 1 FROM auth_identities WHERE user_id = u.id AND provider = 'apple'), u.deletion_scheduled_at
              FROM users u WHERE u.id = @u
            """, P("u", userId)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return null;
            info = new AccountInfo(r.GetBoolean(0), r.GetBoolean(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2));
        }
        if (info.DeletionScheduledFor is not null)
            await ExecAsync(conn, null, "UPDATE users SET last_seen_at = now() WHERE id = @u AND deletion_scheduled_at IS NOT NULL", ct, P("u", userId));
        return info;
    }

    /// <summary>Um lote da limpeza diária (03 §3.8.8).</summary>
    public async Task<PurgeResult> PurgeAsync(int batch, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null,
            "SELECT signup_hashes, refresh_keys, ad_sessions_gone, flags, marks FROM limiar_purge_personal_data(@b)", P("b", batch));
        PurgeResult result;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            result = new PurgeResult(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4));
        }
        // Compra (03 §3.8.8): registro de 5 anos, abertura e marca do aparelho de 180 dias. O maior dos três diz se há outro lote.
        return result with
        {
            // A assinatura de limiar_purge_personal_data continua com as cinco colunas da api anterior.
            MoreSocial = await ScalarAsync<bool>(conn, null, $"""
                SELECT EXISTS (SELECT FROM friend_requests WHERE expires_at <= now())
                    OR EXISTS (SELECT FROM social_history WHERE expires_at <= now())
                    OR EXISTS (SELECT FROM room_encounters WHERE expires_at <= now())
                    OR EXISTS (SELECT FROM room_invites WHERE created_at < now() - interval '24 hours')
                    OR EXISTS (SELECT FROM room_quotas WHERE since < now() - interval '24 hours')
                    OR EXISTS (SELECT FROM push_devices WHERE last_used_at < now() - interval '1440 hours')
                    OR EXISTS (SELECT FROM users WHERE previous_nickname_until <= now())
                    OR EXISTS (SELECT FROM social_reports WHERE created_at < now() - interval '4320 hours')
                    OR {PrivateMatchModel.MoreToPurge}
                """, ct),
            Purchases = await ScalarAsync<int>(conn, null,
                "SELECT greatest(purchases_gone, intents_gone, devices_gone) FROM limiar_purge_purchases(@b)", ct, P("b", batch)),
        };
    }

    // ------------------------------------------------------------------ internos

    private static AccountStatus? Refusal(PgAuthStore.LockedUser user) => user.Status switch
    {
        "active" => null,
        "banned" => AccountStatus.Banned,
        _ => AccountStatus.Deleting,
    };

    private static Task<int> LockStoreAsync(NpgsqlConnection conn, NpgsqlTransaction tx, StoreIdentity store, CancellationToken ct) =>
        LockAsync(conn, tx, StoreLockSpace, PgAuthStore.StoreMark(store.Subject), ct);

    private static async Task<Guid?> FindOwnerAsync(NpgsqlConnection conn, NpgsqlTransaction tx, StoreIdentity store, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT user_id FROM auth_identities WHERE provider = @p AND provider_subject = @s",
            P("p", store.Provider), P("s", store.Subject));
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }

    /// <summary>Perfil de uma conta banida que foi excluída (03 §3.8.6).</summary>
    private static Task<bool> IsBlockedAsync(NpgsqlConnection conn, NpgsqlTransaction tx, StoreIdentity store, CancellationToken ct) =>
        ScalarAsync<bool>(conn, tx, "SELECT EXISTS (SELECT 1 FROM signup_marks WHERE subject_hash = @m AND blocked)",
            ct, P("m", PgAuthStore.StoreMark(store.Subject)));

    private sealed record LiveRefresh(byte[]? DeviceHash);

    private static async Task<LiveRefresh?> FindLiveRefreshAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, byte[] refreshHash, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx,
            "SELECT device_hash FROM refresh_tokens WHERE token_hash = @h AND user_id = @u AND revoked_at IS NULL AND expires_at > now()",
            P("h", refreshHash), P("u", userId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new LiveRefresh(r.IsDBNull(0) ? null : (byte[])r[0]) : null;
    }

    /// <summary>
    /// Sessão nova neste aparelho (03 §3.8.5): encerra a anterior dele e, passando do limite, as usadas há mais tempo. A conta já
    /// está travada, então duas entradas não passam juntas do limite.
    /// </summary>
    private static async Task OpenSessionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, PgAuthStore.LockedUser user,
        byte[] device, byte[] refreshHash, TimeSpan lifetime, CancellationToken ct)
    {
        await EndDeviceSessionsAsync(conn, tx, userId, device, ct);
        await ExecAsync(conn, tx,
            """
            UPDATE refresh_tokens SET revoked_at = now(), revoked_reason = @why WHERE id IN (
              SELECT id FROM refresh_tokens WHERE user_id = @u AND revoked_at IS NULL AND expires_at > now()
               ORDER BY created_at DESC, id DESC OFFSET @keep)
            """, ct, P("u", userId), P("why", PgAuthStore.Ended), P("keep", MaxSessions - 1));
        await PgAuthStore.InsertRefreshAsync(conn, tx, userId, refreshHash, lifetime, device, ct);
        await PgAuthStore.DropPushAsync(conn, tx, userId, ct);
        await PgAuthStore.TouchAsync(conn, tx, userId, ct);
    }

    /// <summary>Chave anterior à D-177 não diz o aparelho: vale o do cadastro.</summary>
    private static Task<int> EndDeviceSessionsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, byte[] device, CancellationToken ct) =>
        ExecAsync(conn, tx,
            """
            UPDATE refresh_tokens t SET revoked_at = now(), revoked_reason = @why FROM users u
             WHERE u.id = t.user_id AND t.user_id = @u AND t.revoked_at IS NULL AND COALESCE(t.device_hash, u.device_hash) = @d
            """, ct, P("u", userId), P("why", PgAuthStore.Ended), P("d", device));

    private static async Task<LinkResult> ConflictAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid saved, Guid current, string currentName,
        bool currentLinked, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx,
            """
            SELECT u.status, u.display_name, COALESCE(w.balance, 0), u.created_at,
                   COALESCE((SELECT balance FROM wallets WHERE user_id = @c), 0)
              FROM users u LEFT JOIN wallets w ON w.user_id = u.id WHERE u.id = @s
            """, P("s", saved), P("c", current));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct); // FK garante a linha
        return r.GetString(0) switch
        {
            "banned" => new LinkResult(AccountStatus.Banned), // sem dados dela
            "active" => new LinkResult(AccountStatus.Conflict, new LinkConflict(saved, r.GetString(1), r.GetInt64(2),
                r.GetFieldValue<DateTimeOffset>(3), currentName, r.GetInt64(4), currentLinked)),
            _ => new LinkResult(AccountStatus.Deleting),
        };
    }

    private async Task<List<T>> ListAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var cmd = Command(conn, null, sql, ps);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }
}
