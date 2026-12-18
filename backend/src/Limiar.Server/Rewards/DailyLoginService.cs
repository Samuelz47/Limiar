using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Wallet;

namespace Limiar.Server.Rewards;

public sealed record RewardsStatus(
    bool ClaimedToday, int StreakDay, int NextAmount, int AdsUsedToday, int AdsMax, int AdsAmount,
    DateTimeOffset NextResetUtc, long Balance, DateTimeOffset? AdsNextAvailableAt = null);

public sealed record DailyClaimOutcome(bool Claimed, bool NoAccount, long Amount = 0, int StreakDay = 0, long Balance = 0);

/// <summary>
/// Login diário (02 §3.2): valores de <c>economy.json</c>, dia UTC do <see cref="TimeProvider"/> injetado (nunca
/// <c>DateTime.Now</c>), crédito pelo ledger numa transação só (<see cref="PgRewardsStore"/>).
/// </summary>
public sealed class DailyLoginService(
    PgRewardsStore store, EconomyConfig economy, TimeProvider time, PgWalletService? wallet = null, PgAdsStore? ads = null)
{
    private IReadOnlyList<int> Amounts => economy.DailyLogin.Amounts;

    private DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    public async Task<RewardsStatus> GetStatusAsync(Guid userId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var s = await store.GetStateAsync(userId, today, Amounts.Count, ct);
        // ads.nextAvailableAt (M4-T7, D-063): null = pode abrir sessão agora; senão o fim do intervalo ou a próxima meia-noite.
        DateTimeOffset? adsNext = null;
        if (ads is not null)
            adsNext = PgAdsStore.NextAvailableAt(await ads.GetStateAsync(userId, today, ct), now, Api.AdsEndpoints.Limits(economy));
        // streakDay = dia do resgate de hoje (se feito) ou do próximo; nextAmount = o que o próximo resgate paga.
        var nextDay = s.ClaimedToday ? (s.StreakDay % Amounts.Count) + 1 : s.StreakDay;
        var reset = new DateTimeOffset(today.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return new RewardsStatus(s.ClaimedToday, s.StreakDay, Amounts[nextDay - 1], s.AdsUsedToday,
            economy.Ads.MaxPerDay, economy.Ads.RewardAmount, reset, s.Balance, adsNext);
    }

    public async Task<DailyClaimOutcome> ClaimAsync(Guid userId, CancellationToken ct)
    {
        var r = await store.ClaimAsync(userId, Today, Amounts, ct);
        if (r.Status == DailyClaimStatus.Claimed) wallet?.NotifyBalance(userId, r.Balance); // cache de exibição da mesa
        return new DailyClaimOutcome(r.Status == DailyClaimStatus.Claimed, r.Status == DailyClaimStatus.NoAccount,
            r.Amount, r.StreakDay, r.Balance);
    }
}
