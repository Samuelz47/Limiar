using System.Security.Cryptography;

namespace Limiar.Persistence.Tests;

/// <summary>
/// M4-T5 no PostgreSQL real: login diário (02 §3.2, LED-04). O dia UTC é passado pelo teste (relógio fake): sequência
/// de 7 dias, reset ao pular dia, 1 resgate por dia, crédito pelo ledger com chave por usuário e dia.
/// </summary>
public sealed class RewardsStoreTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly int[] Amounts = [200, 250, 300, 400, 500, 650, 1000];
    private static readonly DateOnly D0 = new(2026, 12, 1);

    private PgRewardsStore Store => new(pg.DataSource);

    private async Task<Guid> NewUserAsync(long bonus = 0)
    {
        var r = await new PgAuthStore(pg.DataSource).CreateGuestAsync(new GuestSignup(
            RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32), null, "Veloz_Lobo_123", bonus, 1000,
            TimeSpan.FromHours(24), RandomNumberGenerator.GetBytes(32), TimeSpan.FromDays(180)));
        return r.UserId;
    }

    private async Task<long> Long(string sql) => (await pg.QueryAsync(sql, r => r.GetInt64(0))).Single();

    [Fact]
    public async Task LED_04_claims_on_both_sides_of_midnight_UTC_are_two_valid_claims_and_the_streak_grows()
    {
        var u = await NewUserAsync();
        var d = new DateOnly(2026, 12, 10);
        // 23:59:59Z e 00:00:01Z caem em dias UTC diferentes: o servidor converte o instante para o dia UTC.
        var before = DateOnly.FromDateTime(new DateTime(2026, 12, 10, 23, 59, 59, DateTimeKind.Utc));
        var after = DateOnly.FromDateTime(new DateTime(2026, 12, 11, 0, 0, 1, DateTimeKind.Utc));
        Assert.Equal(d, before);
        Assert.Equal(d.AddDays(1), after);

        var a = await Store.ClaimAsync(u, before, Amounts);
        var b = await Store.ClaimAsync(u, after, Amounts);

        Assert.Equal((DailyClaimStatus.Claimed, 200L, 1, 200L), (a.Status, a.Amount, a.StreakDay, a.Balance));
        Assert.Equal((DailyClaimStatus.Claimed, 250L, 2, 450L), (b.Status, b.Amount, b.StreakDay, b.Balance));
        Assert.Equal(2, await Long($"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND reason = 'daily_login'"));
    }

    [Fact]
    public async Task Second_claim_on_the_same_day_is_refused_and_credits_nothing()
    {
        var u = await NewUserAsync();
        await Store.ClaimAsync(u, D0, Amounts);
        var again = await Store.ClaimAsync(u, D0, Amounts);

        Assert.Equal(DailyClaimStatus.AlreadyClaimed, again.Status);
        Assert.Equal(200, await Long($"SELECT balance FROM wallets WHERE user_id = '{u}'"));
        Assert.Equal(1, await Long($"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND reason = 'daily_login'"));
    }

    [Fact]
    public async Task Seven_day_streak_pays_the_table_then_restarts_at_day_one()
    {
        var u = await NewUserAsync();
        var paid = new List<(long Amount, int Day)>();
        for (var i = 0; i < 8; i++)
        {
            var r = await Store.ClaimAsync(u, D0.AddDays(i), Amounts);
            paid.Add((r.Amount, r.StreakDay));
        }
        Assert.Equal(
            [(200L, 1), (250L, 2), (300L, 3), (400L, 4), (500L, 5), (650L, 6), (1000L, 7), (200L, 1)], paid);
        Assert.Equal(3_500, await Long($"SELECT balance FROM wallets WHERE user_id = '{u}'")); // 3.300 + 200
    }

    [Fact]
    public async Task Skipping_a_day_resets_the_streak_to_day_one()
    {
        var u = await NewUserAsync();
        await Store.ClaimAsync(u, D0, Amounts);
        await Store.ClaimAsync(u, D0.AddDays(1), Amounts);
        var skipped = await Store.ClaimAsync(u, D0.AddDays(3), Amounts); // pulou o dia 2

        Assert.Equal((1, 200L), (skipped.StreakDay, skipped.Amount));
    }

    [Fact]
    public async Task Claim_is_one_ledger_entry_with_a_deterministic_key_and_consistent_balance_after()
    {
        var u = await NewUserAsync(bonus: 2_000);
        await Store.ClaimAsync(u, D0, Amounts);

        Assert.Equal(1, await Long(
            $"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND reason = 'daily_login' AND delta = 200 AND balance_after = 2200 " +
            $"AND idempotency_key = '{PgRewardsStore.DailyLoginKey(u, D0)}'"));
        Assert.Equal($"daily:{u}:2026-12-01", PgRewardsStore.DailyLoginKey(u, D0));
        Assert.Equal(1, await Long($"SELECT count(*) FROM daily_rewards_log WHERE user_id = '{u}' AND kind = 'login' AND slot = 1 AND amount = 200 AND streak_day = 1"));
        // Σ ledger = saldo da carteira
        Assert.Equal(
            await Long($"SELECT balance FROM wallets WHERE user_id = '{u}'"),
            await Long($"SELECT sum(delta) FROM chip_ledger WHERE user_id = '{u}'"));
    }

    [Fact]
    public async Task Concurrent_claims_of_the_same_day_credit_exactly_once()
    {
        var u = await NewUserAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Store.ClaimAsync(u, D0, Amounts))));

        Assert.Equal(1, results.Count(r => r.Status == DailyClaimStatus.Claimed));
        Assert.Equal(11, results.Count(r => r.Status == DailyClaimStatus.AlreadyClaimed));
        Assert.Equal(200, await Long($"SELECT balance FROM wallets WHERE user_id = '{u}'"));
        Assert.Equal(1, await Long($"SELECT count(*) FROM chip_ledger WHERE user_id = '{u}' AND reason = 'daily_login'"));
    }

    [Fact]
    public async Task Unknown_account_gets_nothing()
    {
        var r = await Store.ClaimAsync(Guid.NewGuid(), D0, Amounts);
        Assert.Equal(DailyClaimStatus.NoAccount, r.Status);
    }

    [Fact]
    public async Task State_reports_next_streak_day_and_claimed_flag()
    {
        var u = await NewUserAsync();
        Assert.Equal((false, 1), Pair(await Store.GetStateAsync(u, D0, 7)));
        await Store.ClaimAsync(u, D0, Amounts);
        Assert.Equal((true, 1), Pair(await Store.GetStateAsync(u, D0, 7)));
        Assert.Equal((false, 2), Pair(await Store.GetStateAsync(u, D0.AddDays(1), 7)));
        Assert.Equal((false, 1), Pair(await Store.GetStateAsync(u, D0.AddDays(2), 7))); // pulou: volta ao 1

        static (bool, int) Pair(DailyLoginState s) => (s.ClaimedToday, s.StreakDay);
    }
}
