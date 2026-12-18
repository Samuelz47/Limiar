using System.Security.Cryptography;
using Npgsql;

namespace Limiar.Persistence.Tests;

/// <summary>
/// M4-T7 no PostgreSQL real: sessão de anúncio e crédito do SSV (02 §3.3–3.4, 02 §7, 03 §5; LED-02, LED-03). O instante é
/// passado pelo teste (relógio fake). Cada teste usa uma conta nova, então os dias e slots não se misturam.
/// </summary>
public sealed class AdsStoreTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly AdLimits Limits = new(3, 300, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(30));
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private PgAdsStore Store => new(pg.DataSource);

    private async Task<Guid> NewUserAsync(long bonus = 1000)
    {
        var r = await new PgAuthStore(pg.DataSource).CreateGuestAsync(new GuestSignup(
            RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32), null, "Veloz_Lobo_123", bonus, 1000,
            TimeSpan.FromHours(24), RandomNumberGenerator.GetBytes(32), TimeSpan.FromDays(180)));
        return r.UserId;
    }

    private static string Tx() => Guid.NewGuid().ToString("N");

    private async Task<long> Long(string sql) => (await pg.QueryAsync(sql, r => r.GetInt64(0))).Single();

    private Task<long> Balance(Guid u) => Long($"SELECT balance FROM wallets WHERE user_id = '{u}'");

    private Task<long> AdCredits(Guid u) => Long($"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND reason = 'ad_reward'");

    /// <summary>Abre a sessão em <paramref name="at"/> e credita 5 s depois com um transaction_id novo.</summary>
    private async Task<AdCreditResult> WatchAsync(Guid u, DateTimeOffset at)
    {
        var s = await Store.CreateSessionAsync(u, at, Limits);
        Assert.Equal(AdSessionStatus.Created, s.Status);
        return await Store.CreditAsync(new AdCreditClaim(Tx(), u, s.Nonce), at.AddSeconds(5), Limits);
    }

    [Fact]
    public async Task Session_then_credit_pays_300_through_the_ledger_in_one_transaction()
    {
        var u = await NewUserAsync();
        var s = await Store.CreateSessionAsync(u, T0, Limits);
        Assert.Equal((AdSessionStatus.Created, 1, T0.AddMinutes(30)), (s.Status, s.Slot, s.ExpiresAt));
        Assert.Matches("^n_[A-Za-z0-9_-]{22}$", s.Nonce);

        var tx = Tx();
        var c = await Store.CreditAsync(new AdCreditClaim(tx, u, s.Nonce), T0.AddSeconds(40), Limits);

        Assert.Equal((AdCreditStatus.Credited, 300L, 1, 1300L), (c.Status, c.Amount, c.Slot, c.Balance));
        Assert.Equal(1300, await Balance(u));
        var ledger = await pg.QueryAsync(
            $"SELECT delta, balance_after, ref_id, idempotency_key FROM chip_ledger WHERE user_id = '{u}' AND reason = 'ad_reward'",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3)));
        Assert.Equal([(300L, 1300L, tx, "ad:" + tx)], ledger);
        var log = await pg.QueryAsync(
            $"SELECT reward_date, slot, amount, ad_transaction_id, created_at FROM daily_rewards_log WHERE user_id = '{u}' AND kind = 'ad'",
            r => (r.GetFieldValue<DateOnly>(0), r.GetInt16(1), r.GetInt64(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4)));
        Assert.Equal([(new DateOnly(2026, 12, 10), (short)1, 300L, tx, T0.AddSeconds(40))], log);
        Assert.Equal(1, await Long($"SELECT count(*) FROM ad_sessions WHERE nonce = '{s.Nonce}' AND used_at IS NOT NULL"));
        // Conservação (regra de ouro 6): a carteira é a soma dos lançamentos da conta.
        Assert.Equal(await Balance(u), await Long($"SELECT SUM(delta)::bigint FROM chip_ledger WHERE user_id = '{u}'"));
    }

    [Fact]
    public async Task LED_02_the_same_SSV_callback_five_times_at_once_credits_once()
    {
        var u = await NewUserAsync();
        var s = await Store.CreateSessionAsync(u, T0, Limits);
        var claim = new AdCreditClaim(Tx(), u, s.Nonce);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Store.CreditAsync(claim, T0.AddSeconds(10), Limits))));

        Assert.Equal(1, results.Count(r => r.Status == AdCreditStatus.Credited));
        Assert.Equal(4, results.Count(r => r.Status == AdCreditStatus.Duplicate));
        Assert.Equal(1, await AdCredits(u));
        Assert.Equal(1300, await Balance(u));
        // E repetido depois (o Google repete se não recebeu o 200): continua 1 crédito.
        Assert.Equal(AdCreditStatus.Duplicate, (await Store.CreditAsync(claim, T0.AddMinutes(5), Limits)).Status);
        Assert.Equal(1, await AdCredits(u));
    }

    [Fact]
    public async Task LED_03_the_fourth_ad_of_the_UTC_day_is_refused_and_the_database_refuses_it_too()
    {
        var u = await NewUserAsync();
        for (var i = 0; i < 3; i++)
            Assert.Equal((AdCreditStatus.Credited, i + 1), (await WatchAsync(u, T0.AddMinutes(i)) is var r ? (r.Status, r.Slot) : default));

        // A API não abre a 4ª sessão…
        var fourth = await Store.CreateSessionAsync(u, T0.AddMinutes(5), Limits);
        Assert.Equal((AdSessionStatus.DailyLimit, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)), (fourth.Status, fourth.NextAvailableAt));

        // …uma sessão aberta antes do 3º crédito também não paga o 4º…
        var early = await NewUserAsync();
        var sessions = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var s = await Store.CreateSessionAsync(early, T0.AddHours(1), Limits);
            sessions.Add(s.Nonce);
            await pg.ExecAsync($"UPDATE ad_sessions SET expires_at = expires_at - interval '20 minutes' WHERE nonce = '{s.Nonce}'"); // força sessão nova
        }
        var paid = new List<AdCreditStatus>();
        foreach (var n in sessions) paid.Add((await Store.CreditAsync(new AdCreditClaim(Tx(), early, n), T0.AddHours(1).AddSeconds(5), Limits)).Status);
        Assert.Equal([AdCreditStatus.Credited, AdCreditStatus.Credited, AdCreditStatus.Credited, AdCreditStatus.DailyLimit], paid);
        Assert.Equal(1900, await Balance(early));

        // …e o banco recusa um 4º lançamento direto: o CHECK de slot (1..3) e o UNIQUE (user_id, reward_date, kind, slot).
        var check = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecAsync(
            $"INSERT INTO daily_rewards_log (user_id, reward_date, kind, slot, amount, ad_transaction_id) VALUES ('{u}', '2026-12-10', 'ad', 4, 300, '{Tx()}')"));
        Assert.Equal("23514", check.SqlState);
        var unique = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecAsync(
            $"INSERT INTO daily_rewards_log (user_id, reward_date, kind, slot, amount, ad_transaction_id) VALUES ('{u}', '2026-12-10', 'ad', 3, 300, '{Tx()}')"));
        Assert.Equal(("23505", "daily_rewards_log_user_id_reward_date_kind_slot_key"), (unique.SqlState, unique.ConstraintName));
        Assert.Equal(3, await AdCredits(u));
    }

    [Fact]
    public async Task A_new_UTC_day_frees_the_three_slots()
    {
        var u = await NewUserAsync();
        var lateNight = new DateTimeOffset(2026, 12, 10, 23, 58, 0, TimeSpan.Zero);
        for (var i = 0; i < 3; i++) await WatchAsync(u, lateNight.AddMinutes(i - 3));
        Assert.Equal(AdSessionStatus.DailyLimit, (await Store.CreateSessionAsync(u, lateNight.AddSeconds(50), Limits)).Status);

        var r = await WatchAsync(u, new DateTimeOffset(2026, 12, 11, 0, 0, 1, TimeSpan.Zero));
        Assert.Equal((AdCreditStatus.Credited, 1), (r.Status, r.Slot));
        Assert.Equal(1, (await Store.GetStateAsync(u, new DateOnly(2026, 12, 11))).UsedToday);
    }

    [Fact]
    public async Task Expired_nonce_is_refused_without_credit_and_without_using_a_slot()
    {
        var u = await NewUserAsync();
        var s = await Store.CreateSessionAsync(u, T0, Limits);

        var r = await Store.CreditAsync(new AdCreditClaim(Tx(), u, s.Nonce), T0.AddMinutes(30), Limits); // TTL de 30 min: vencido

        Assert.Equal(AdCreditStatus.NonceExpired, r.Status);
        Assert.Equal(1000, await Balance(u));
        Assert.Equal(0, (await Store.GetStateAsync(u, new DateOnly(2026, 12, 10))).UsedToday);
        Assert.Equal(1, await Long($"SELECT count(*) FROM ad_sessions WHERE nonce = '{s.Nonce}' AND used_at IS NULL"));
    }

    [Fact]
    public async Task Unknown_used_or_foreign_nonce_is_refused_without_credit()
    {
        var u = await NewUserAsync();
        var other = await NewUserAsync();
        var s = await Store.CreateSessionAsync(u, T0, Limits);

        Assert.Equal(AdCreditStatus.UnknownNonce, (await Store.CreditAsync(new AdCreditClaim(Tx(), u, "n_naoexiste000000000000"), T0, Limits)).Status);
        // O user_id do callback é do cliente (SDK): com o nonce de outro, não credita nenhum dos dois.
        Assert.Equal(AdCreditStatus.UserMismatch, (await Store.CreditAsync(new AdCreditClaim(Tx(), other, s.Nonce), T0, Limits)).Status);
        Assert.Equal(AdCreditStatus.Credited, (await Store.CreditAsync(new AdCreditClaim(Tx(), u, s.Nonce), T0.AddSeconds(5), Limits)).Status);
        // Outro transaction_id com o mesmo nonce (segundo vídeo sem sessão nova): recusado.
        Assert.Equal(AdCreditStatus.NonceUsed, (await Store.CreditAsync(new AdCreditClaim(Tx(), u, s.Nonce), T0.AddSeconds(50), Limits)).Status);
        Assert.Equal(AdCreditStatus.NoAccount, (await Store.CreditAsync(new AdCreditClaim(Tx(), Guid.NewGuid(), s.Nonce), T0, Limits)).Status);

        Assert.Equal((1300L, 1000L), (await Balance(u), await Balance(other)));
        Assert.Equal(1, await AdCredits(u));
    }

    [Fact]
    public async Task Seated_user_gets_no_session()
    {
        var u = await NewUserAsync();
        await pg.ExecAsync($"INSERT INTO table_escrow (table_id, seat, owner_type, user_id, tier, stack) VALUES ('T-ads', 0, 'user', '{u}', 'rookie', 500)");

        Assert.Equal(AdSessionStatus.Seated, (await Store.CreateSessionAsync(u, T0, Limits)).Status);
        Assert.Equal(0, await Long($"SELECT count(*) FROM ad_sessions WHERE user_id = '{u}'"));
        Assert.Equal(AdSessionStatus.NoAccount, (await Store.CreateSessionAsync(Guid.NewGuid(), T0, Limits)).Status);
    }

    [Fact]
    public async Task Thirty_seconds_between_videos_and_the_open_session_is_reused()
    {
        var u = await NewUserAsync();
        var a = await Store.CreateSessionAsync(u, T0, Limits);
        var again = await Store.CreateSessionAsync(u, T0.AddMinutes(10), Limits); // aberta, > metade da vida: a mesma
        Assert.Equal((a.Nonce, a.ExpiresAt), (again.Nonce, again.ExpiresAt));
        var fresh = await Store.CreateSessionAsync(u, T0.AddMinutes(16), Limits); // < metade da vida: nova
        Assert.NotEqual(a.Nonce, fresh.Nonce);

        await Store.CreditAsync(new AdCreditClaim(Tx(), u, fresh.Nonce), T0.AddMinutes(17), Limits);
        var cooldown = await Store.CreateSessionAsync(u, T0.AddMinutes(17).AddSeconds(29), Limits);
        Assert.Equal((AdSessionStatus.Cooldown, T0.AddMinutes(17).AddSeconds(30)), (cooldown.Status, cooldown.NextAvailableAt));
        var next = await Store.CreateSessionAsync(u, T0.AddMinutes(17).AddSeconds(30), Limits);
        Assert.Equal((AdSessionStatus.Created, 2), (next.Status, next.Slot));
        Assert.NotEqual(fresh.Nonce, next.Nonce); // a usada nunca volta
    }

    [Fact]
    public void Next_available_at_is_null_when_free_then_the_cooldown_end_then_midnight()
    {
        Assert.Null(PgAdsStore.NextAvailableAt(new AdsState(0, null), T0, Limits));
        Assert.Null(PgAdsStore.NextAvailableAt(new AdsState(1, T0.AddSeconds(-30)), T0, Limits));
        Assert.Equal(T0.AddSeconds(20), PgAdsStore.NextAvailableAt(new AdsState(1, T0.AddSeconds(-10)), T0, Limits));
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero), PgAdsStore.NextAvailableAt(new AdsState(3, T0.AddHours(-2)), T0, Limits));
    }
}
