using System.Security.Cryptography;

namespace Limiar.Persistence.Tests;

/// <summary>
/// M4-T3 (DoD do 06) no PostgreSQL real: bônus de cadastro 1× por <c>device_hash</c>, no máximo 3 guests por IP em
/// 24 h e reuso de refresh revogado → todos os refresh do usuário revogados (03 §3.7, 04 A4, 02 §7), com a janela de
/// tolerância de 60 s da D-053 (M4-T25). Inclui os casos simultâneos, que só as travas da transação seguram.
/// </summary>
public sealed class AuthStoreTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private const long Bonus = 2_000;
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);
    private static readonly TimeSpan RefreshLife = TimeSpan.FromDays(180);

    private PgAuthStore Store => new(pg.DataSource);

    private static byte[] Hash() => RandomNumberGenerator.GetBytes(32);

    private static GuestSignup Signup(byte[]? device = null, byte[]? ip = null, byte[]? refresh = null, long bonus = Bonus) =>
        new(device ?? Hash(), ip ?? Hash(), Hash(), "Veloz_Lobo_123", bonus, 3, Window, refresh ?? Hash(), RefreshLife);

    private Task<long> Long(string sql) => pg.QueryAsync(sql, r => r.GetInt64(0)).ContinueWith(t => t.Result.Single());

    // ------------------------------------------------------------ cadastro

    [Fact]
    public async Task Guest_signup_creates_user_identity_wallet_ledger_and_refresh_in_one_go()
    {
        var device = Hash();
        var refresh = Hash();
        var r = await Store.CreateGuestAsync(Signup(device, refresh: refresh));

        Assert.Equal(GuestSignupStatus.Created, r.Status);
        Assert.True(r.BonusGranted);
        Assert.Equal(Bonus, r.Balance);
        var u = r.UserId;
        Assert.Equal(1, await Long($"SELECT count(*) FROM users WHERE id = '{u}' AND status = 'active'"));
        Assert.Equal(1, await Long($"SELECT count(*) FROM auth_identities WHERE user_id = '{u}' AND provider = 'guest' AND provider_subject = '{u}'"));
        Assert.Equal(Bonus, await Long($"SELECT balance FROM wallets WHERE user_id = '{u}'"));
        var key = PgAuthStore.SignupIdempotencyKey(u);
        Assert.Equal(Bonus, await Long(
            $"SELECT delta FROM chip_ledger WHERE user_id = '{u}' AND reason = 'signup_grant' AND balance_after = {Bonus} AND idempotency_key = '{key}'"));
        Assert.Equal(1, await Long(
            $"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND token_hash = '\\x{Convert.ToHexStringLower(refresh)}' AND revoked_at IS NULL AND expires_at > now() + interval '179 days'"));
    }

    [Fact]
    public async Task Signup_bonus_is_granted_once_per_device_hash()
    {
        var device = Hash();
        var first = await Store.CreateGuestAsync(Signup(device));
        var second = await Store.CreateGuestAsync(Signup(device)); // outro IP, mesmo aparelho

        Assert.True(first.BonusGranted);
        Assert.Equal(GuestSignupStatus.Created, second.Status);
        Assert.False(second.BonusGranted);
        Assert.Equal(0, second.Balance);
        Assert.Equal(0, await Long($"SELECT balance FROM wallets WHERE user_id = '{second.UserId}'"));
        Assert.Equal(0, await Long($"SELECT count(*) FROM chip_ledger WHERE user_id = '{second.UserId}'"));
        Assert.Equal(1, await Long(
            $"SELECT count(*) FROM signup_marks WHERE subject_hash = '\\x{Convert.ToHexStringLower(PgAuthStore.DeviceMark(device))}' AND release_on IS NULL AND NOT blocked"));
        // O hash do aparelho não vai para o ledger, que não se edita (03 §5.1).
        Assert.Equal(0, await Long($"SELECT count(*) FROM chip_ledger WHERE idempotency_key LIKE '%{Convert.ToHexStringLower(device)}%'"));
    }

    [Fact]
    public async Task Simultaneous_signups_from_one_device_grant_a_single_bonus()
    {
        var device = Hash();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Store.CreateGuestAsync(Signup(device))));

        Assert.All(results, r => Assert.Equal(GuestSignupStatus.Created, r.Status));
        Assert.Single(results, r => r.BonusGranted);
        var ids = string.Join(",", results.Select(r => $"'{r.UserId}'"));
        Assert.Equal(Bonus, await Long($"SELECT sum(balance) FROM wallets WHERE user_id IN ({ids})"));
    }

    [Fact]
    public async Task Zero_bonus_creates_an_empty_wallet_without_ledger_entry()
    {
        var device = Hash();
        var r = await Store.CreateGuestAsync(Signup(device, bonus: 0));
        Assert.False(r.BonusGranted);
        Assert.Equal(0, await Long($"SELECT balance FROM wallets WHERE user_id = '{r.UserId}'"));
        Assert.Equal(0, await Long($"SELECT count(*) FROM chip_ledger WHERE user_id = '{r.UserId}'"));
    }

    [Fact]
    public async Task At_most_three_guests_per_ip_in_24_hours()
    {
        var ip = Hash();
        for (var i = 0; i < 3; i++)
            Assert.Equal(GuestSignupStatus.Created, (await Store.CreateGuestAsync(Signup(ip: ip))).Status);

        var users = await Long("SELECT count(*) FROM users");
        var fourth = await Store.CreateGuestAsync(Signup(ip: ip));
        Assert.Equal(GuestSignupStatus.IpLimitReached, fourth.Status);
        Assert.Equal(users, await Long("SELECT count(*) FROM users")); // nada gravado

        // Outro IP segue livre.
        Assert.Equal(GuestSignupStatus.Created, (await Store.CreateGuestAsync(Signup(ip: Hash()))).Status);

        // Passadas 24 h dos cadastros, o IP volta a poder.
        await pg.ExecAsync($"UPDATE users SET created_at = now() - interval '24 hours 1 minute' WHERE signup_ip_hash = '\\x{Convert.ToHexStringLower(ip)}'");
        Assert.Equal(GuestSignupStatus.Created, (await Store.CreateGuestAsync(Signup(ip: ip))).Status);
    }

    [Fact]
    public async Task Simultaneous_signups_from_one_ip_stop_at_three()
    {
        var ip = Hash();
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Store.CreateGuestAsync(Signup(ip: ip))));
        Assert.Equal(3, results.Count(r => r.Status == GuestSignupStatus.Created));
        Assert.Equal(3, await Long($"SELECT count(*) FROM users WHERE signup_ip_hash = '\\x{Convert.ToHexStringLower(ip)}'"));
    }

    // ------------------------------------------------------------ refresh

    [Fact]
    public async Task Refresh_rotates_revoking_the_presented_token()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var t1 = Hash();

        var r = await Store.RotateRefreshAsync(t0, t1, RefreshLife);
        Assert.Equal(RefreshStatus.Rotated, r.Status);
        Assert.Equal(u, r.UserId);
        Assert.Equal("Veloz_Lobo_123", r.DisplayName);
        Assert.NotNull(r.DeviceHash);
        Assert.Equal(1, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND revoked_at IS NULL"));
        Assert.Equal(1, await Long($"SELECT count(*) FROM refresh_tokens WHERE token_hash = '\\x{Convert.ToHexStringLower(t0)}' AND revoked_at IS NOT NULL"));
    }

    [Fact]
    public async Task Reusing_a_revoked_refresh_revokes_every_token_of_the_user()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var t1 = Hash();
        var t2 = Hash();
        Assert.Equal(RefreshStatus.Rotated, (await Store.RotateRefreshAsync(t0, t1, RefreshLife)).Status);
        Assert.Equal(RefreshStatus.Rotated, (await Store.RotateRefreshAsync(t1, t2, RefreshLife)).Status);
        // Uma 2ª sessão do mesmo usuário (outra família) também cai: a regra é "todos os tokens do usuário".
        await pg.ExecAsync($"INSERT INTO refresh_tokens (user_id, token_hash, expires_at) VALUES ('{u}', '\\x{Convert.ToHexStringLower(Hash())}', now() + interval '1 day')");
        Assert.Equal(2, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND revoked_at IS NULL"));

        var reuse = await Store.RotateRefreshAsync(t0, Hash(), RefreshLife); // o ladrão (ou o dono) volta com o t0
        Assert.Equal(RefreshStatus.ReuseDetected, reuse.Status);
        Assert.Equal(u, reuse.UserId);
        Assert.Equal(2, reuse.RevokedCount);
        Assert.Equal(0, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND revoked_at IS NULL"));

        // O t2, que era o vigente, não serve mais.
        Assert.Equal(RefreshStatus.ReuseDetected, (await Store.RotateRefreshAsync(t2, Hash(), RefreshLife)).Status);
        Assert.Equal(0, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND revoked_at IS NULL"));
    }

    // ------------------------------------------------------------ janela de tolerância do reuso (D-053, 04 A4; M4-T25)

    private static string Hex(byte[] h) => $"'\\x{Convert.ToHexStringLower(h)}'";

    private Task<long> Valid(Guid u) => Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND revoked_at IS NULL");

    private Task<long> IsValid(byte[] h) => Long($"SELECT count(*) FROM refresh_tokens WHERE token_hash = {Hex(h)} AND revoked_at IS NULL");

    private async Task<string> ReasonOf(byte[] h) =>
        (await pg.QueryAsync($"SELECT revoked_reason FROM refresh_tokens WHERE token_hash = {Hex(h)}", r => r.GetString(0))).Single();

    /// <summary>
    /// Dois refresh simultâneos com o mesmo token (retomada do app + reconexão do hub): o 2º é a repetição da mesma rotação,
    /// dentro da janela e com o sucessor intocado, então também recebe um par novo, e a família termina com um só refresh
    /// válido (o do 2º). Antes da D-053, o 2º derrubava a família.
    /// </summary>
    [Fact]
    public async Task Simultaneous_refresh_with_the_same_token_ends_with_a_single_valid_refresh()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var a = Hash();
        var b = Hash();

        var results = await Task.WhenAll(Store.RotateRefreshAsync(t0, a, RefreshLife), Store.RotateRefreshAsync(t0, b, RefreshLife));
        Assert.All(results, r => Assert.Equal(RefreshStatus.Rotated, r.Status));
        var second = Assert.Single(results, r => r.InReuseWindow);
        Assert.Equal(1, await Valid(u));
        var winner = second == results[0] ? a : b;
        var loser = winner == a ? b : a;
        Assert.Equal(1, await IsValid(winner));
        Assert.Equal("replaced", await ReasonOf(loser));
        Assert.Equal("rotated", await ReasonOf(t0));
    }

    [Fact]
    public async Task Repeated_rotation_within_60_s_with_an_untouched_successor_returns_a_new_pair()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var t1 = Hash();
        Assert.False((await Store.RotateRefreshAsync(t0, t1, RefreshLife)).InReuseWindow);

        // A resposta com o t1 se perdeu; o app repete com o t0.
        var t2 = Hash();
        var again = await Store.RotateRefreshAsync(t0, t2, RefreshLife);
        Assert.Equal(RefreshStatus.Rotated, again.Status);
        Assert.True(again.InReuseWindow);
        Assert.Equal(u, again.UserId);
        Assert.Equal("Veloz_Lobo_123", again.DisplayName);
        Assert.Equal(1, await Valid(u));
        Assert.Equal(1, await IsValid(t2));
        Assert.Equal("replaced", await ReasonOf(t1));
        Assert.Equal(await Long($"SELECT id FROM refresh_tokens WHERE token_hash = {Hex(t2)}"),
            await Long($"SELECT replaced_by FROM refresh_tokens WHERE token_hash = {Hex(t0)}"));

        // Perdeu de novo: o sucessor agora é o t2, ainda intocado, e a janela segue contada da rotação original.
        var t3 = Hash();
        Assert.True((await Store.RotateRefreshAsync(t0, t3, RefreshLife)).InReuseWindow);
        Assert.Equal(1, await Valid(u));
        Assert.Equal(1, await IsValid(t3));

        // O par novo funciona como qualquer outro.
        var t4 = Hash();
        var next = await Store.RotateRefreshAsync(t3, t4, RefreshLife);
        Assert.Equal(RefreshStatus.Rotated, next.Status);
        Assert.False(next.InReuseWindow);
        Assert.Equal(1, await IsValid(t4));
    }

    /// <summary>O sucessor que a repetição trocou nunca chegou ao dono legítimo: aparecer com ele é reuso (revoga todos).</summary>
    [Fact]
    public async Task Successor_replaced_by_the_repetition_is_reuse_when_presented()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var t1 = Hash();
        await Store.RotateRefreshAsync(t0, t1, RefreshLife);
        Assert.True((await Store.RotateRefreshAsync(t0, Hash(), RefreshLife)).InReuseWindow);

        var r = await Store.RotateRefreshAsync(t1, Hash(), RefreshLife);
        Assert.Equal(RefreshStatus.ReuseDetected, r.Status);
        Assert.Equal(0, await Valid(u));
    }

    [Fact]
    public async Task Repetition_after_60_s_revokes_every_token()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        await Store.RotateRefreshAsync(t0, Hash(), RefreshLife);
        await pg.ExecAsync($"UPDATE refresh_tokens SET revoked_at = now() - interval '61 seconds' WHERE token_hash = {Hex(t0)}");

        var r = await Store.RotateRefreshAsync(t0, Hash(), RefreshLife);
        Assert.Equal(RefreshStatus.ReuseDetected, r.Status);
        Assert.False(r.InReuseWindow);
        Assert.Equal(1, r.RevokedCount);
        Assert.Equal(0, await Valid(u));
    }

    [Fact]
    public async Task Repetition_after_the_successor_was_used_revokes_every_token()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var t1 = Hash();
        await Store.RotateRefreshAsync(t0, t1, RefreshLife);
        await Store.RotateRefreshAsync(t1, Hash(), RefreshLife); // o dono usou o sucessor

        var r = await Store.RotateRefreshAsync(t0, Hash(), RefreshLife); // alguém volta com o t0 dentro dos 60 s
        Assert.Equal(RefreshStatus.ReuseDetected, r.Status);
        Assert.Equal(0, await Valid(u));
    }

    [Fact]
    public async Task Token_revoked_by_reuse_or_ban_never_enters_the_window()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        var t1 = Hash();
        await Store.RotateRefreshAsync(t0, t1, RefreshLife);
        await pg.ExecAsync($"UPDATE refresh_tokens SET revoked_at = now() - interval '61 seconds' WHERE token_hash = {Hex(t0)}");
        Assert.Equal(RefreshStatus.ReuseDetected, (await Store.RotateRefreshAsync(t0, Hash(), RefreshLife)).Status);
        Assert.Equal("reuse", await ReasonOf(t1));

        // O t1 caiu por reuso há instantes: repetir com ele não é rotação, é reuso de novo.
        Assert.Equal(RefreshStatus.ReuseDetected, (await Store.RotateRefreshAsync(t1, Hash(), RefreshLife)).Status);
        Assert.Equal(0, await Valid(u));
    }

    [Fact]
    public async Task Banned_account_inside_the_window_is_refused_and_keeps_its_key()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        await Store.RotateRefreshAsync(t0, Hash(), RefreshLife);
        await pg.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{u}'");

        Assert.Equal(RefreshStatus.Banned, (await Store.RotateRefreshAsync(t0, Hash(), RefreshLife)).Status);
        Assert.Equal(1, await Valid(u));
        Assert.Equal(2, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}'")); // nenhum novo
    }

    [Fact]
    public async Task Unknown_or_expired_refresh_is_invalid_and_changes_nothing()
    {
        Assert.Equal(RefreshStatus.Invalid, (await Store.RotateRefreshAsync(Hash(), Hash(), RefreshLife)).Status);

        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        await pg.ExecAsync($"UPDATE refresh_tokens SET expires_at = now() - interval '1 second' WHERE user_id = '{u}'");
        Assert.Equal(RefreshStatus.Invalid, (await Store.RotateRefreshAsync(t0, Hash(), RefreshLife)).Status);
        Assert.Equal(1, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}'"));
        Assert.Equal(1, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}' AND revoked_at IS NULL"));
    }

    /// <summary>P-565: a suspensão recusa a chave quantas vezes o app tentar, e desfazê-la devolve a mesma conta com a mesma chave.</summary>
    [Fact]
    public async Task P_565_banned_user_is_refused_every_time_and_the_same_key_works_after_the_ban_is_undone()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        await pg.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{u}'");

        for (var i = 0; i < 3; i++)
        {
            var r = await Store.RotateRefreshAsync(t0, Hash(), RefreshLife);
            Assert.Equal((RefreshStatus.Banned, 0), (r.Status, r.RevokedCount));
        }
        Assert.Equal(1, await Long($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{u}'")); // nenhum novo
        Assert.Equal(1, await Valid(u));

        await pg.ExecAsync($"UPDATE users SET status = 'active' WHERE id = '{u}'");
        var back = await Store.RotateRefreshAsync(t0, Hash(), RefreshLife);
        Assert.Equal((RefreshStatus.Rotated, u), (back.Status, back.UserId));
    }

    /// <summary>P-565: a suspensão não esconde roubo. Chave já rotacionada, fora da janela, continua derrubando a família.</summary>
    [Fact]
    public async Task Banned_account_still_detects_a_stolen_key()
    {
        var t0 = Hash();
        var u = (await Store.CreateGuestAsync(Signup(refresh: t0))).UserId;
        await Store.RotateRefreshAsync(t0, Hash(), RefreshLife);
        await pg.ExecAsync($"""
            UPDATE refresh_tokens SET revoked_at = now() - interval '2 minutes' WHERE user_id = '{u}' AND revoked_reason = 'rotated';
            UPDATE users SET status = 'banned' WHERE id = '{u}';
            """);
        Assert.Equal(RefreshStatus.ReuseDetected, (await Store.RotateRefreshAsync(t0, Hash(), RefreshLife)).Status);
        Assert.Equal(0, await Valid(u));
    }
}
