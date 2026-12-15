using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Limiar.Persistence.Tests;

/// <summary>O banco recusa de fato (SQLSTATE 23514 = check_violation, 23505 = unique_violation, 23503 = FK).</summary>
public sealed class BehaviorTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static async Task<Guid> AddUser(LimiarDbContext db)
    {
        var u = new User { DisplayName = "Teste_" + Guid.NewGuid().ToString("N")[..6], DeviceHash = Guid.NewGuid().ToByteArray() };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u.Id; // gen_random_uuid() do banco
    }

    private static async Task<string> Sqlstate(Func<Task> act)
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(act);
        var pgEx = ex as PostgresException ?? ex.InnerException as PostgresException;
        Assert.NotNull(pgEx);
        return pgEx!.SqlState;
    }

    [Fact]
    public async Task Negative_wallet_balance_is_refused_by_the_database()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        db.Wallets.Add(new Wallet { UserId = uid, Balance = -1 });
        Assert.Equal("23514", await Sqlstate(() => db.SaveChangesAsync()));
    }

    [Fact]
    public async Task Wallet_update_below_zero_is_refused()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        db.Wallets.Add(new Wallet { UserId = uid, Balance = 100 });
        await db.SaveChangesAsync();
        Assert.Equal("23514", await Sqlstate(() => pg.ExecAsync($"UPDATE wallets SET balance = balance - 101 WHERE user_id = '{uid}'")));
    }

    [Fact]
    public async Task Repeated_idempotency_key_is_refused()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        var key = "test:" + Guid.NewGuid();
        db.ChipLedger.Add(new ChipLedgerEntry { UserId = uid, Delta = 100, BalanceAfter = 100, Reason = LedgerReason.SignupGrant, IdempotencyKey = key });
        await db.SaveChangesAsync();

        await using var db2 = pg.NewContext();
        db2.ChipLedger.Add(new ChipLedgerEntry { UserId = uid, Delta = 100, BalanceAfter = 200, Reason = LedgerReason.SignupGrant, IdempotencyKey = key });
        Assert.Equal("23505", await Sqlstate(() => db2.SaveChangesAsync()));
    }

    [Fact]
    public async Task Ledger_zero_delta_and_negative_balance_after_are_refused()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        db.ChipLedger.Add(new ChipLedgerEntry { UserId = uid, Delta = 0, BalanceAfter = 0, Reason = LedgerReason.AdminAdjust, IdempotencyKey = "z:" + Guid.NewGuid() });
        Assert.Equal("23514", await Sqlstate(() => db.SaveChangesAsync()));
        await using var db2 = pg.NewContext();
        db2.ChipLedger.Add(new ChipLedgerEntry { UserId = uid, Delta = -5, BalanceAfter = -5, Reason = LedgerReason.TableBuyin, IdempotencyKey = "n:" + Guid.NewGuid() });
        Assert.Equal("23514", await Sqlstate(() => db2.SaveChangesAsync()));
    }

    [Fact]
    public async Task Ledger_enum_roundtrips_through_the_postgres_type()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        db.ChipLedger.Add(new ChipLedgerEntry { UserId = uid, Delta = 7, BalanceAfter = 7, Reason = LedgerReason.CrashRefund, IdempotencyKey = "e:" + Guid.NewGuid() });
        await db.SaveChangesAsync();
        await using var read = pg.NewContext();
        Assert.Equal(LedgerReason.CrashRefund, await read.ChipLedger.Where(x => x.UserId == uid).Select(x => x.Reason).SingleAsync());
    }

    [Fact]
    public async Task Daily_login_twice_the_same_day_and_fourth_ad_are_refused()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        var day = new DateOnly(2026, 12, 15);
        db.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = day, Kind = RewardKind.Login, Slot = 1, Amount = 500, StreakDay = 1 });
        await db.SaveChangesAsync();

        await using var dup = pg.NewContext();
        dup.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = day, Kind = RewardKind.Login, Slot = 1, Amount = 500, StreakDay = 1 });
        Assert.Equal("23505", await Sqlstate(() => dup.SaveChangesAsync())); // LED: login 2x

        await using var s4 = pg.NewContext();
        s4.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = day, Kind = RewardKind.Ad, Slot = 4, Amount = 100, AdTransactionId = "tx-" + Guid.NewGuid() });
        Assert.Equal("23514", await Sqlstate(() => s4.SaveChangesAsync())); // LED-03: 4º anúncio

        await using var loginSlot2 = pg.NewContext();
        loginSlot2.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = day, Kind = RewardKind.Login, Slot = 2, Amount = 1 });
        Assert.Equal("23514", await Sqlstate(() => loginSlot2.SaveChangesAsync())); // CHECK (kind = 'ad' OR slot = 1)
    }

    [Fact]
    public async Task Ad_transaction_replay_is_refused_but_logins_without_transaction_coexist()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        var tx = "ssv-" + Guid.NewGuid();
        db.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = new DateOnly(2026, 12, 15), Kind = RewardKind.Ad, Slot = 1, Amount = 100, AdTransactionId = tx });
        await db.SaveChangesAsync();

        await using var replay = pg.NewContext();
        replay.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = new DateOnly(2026, 12, 16), Kind = RewardKind.Ad, Slot = 1, Amount = 100, AdTransactionId = tx });
        Assert.Equal("23505", await Sqlstate(() => replay.SaveChangesAsync()));

        await using var logins = pg.NewContext();   // vários NULL em ad_transaction_id não colidem
        logins.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = new DateOnly(2026, 12, 17), Kind = RewardKind.Login, Slot = 1, Amount = 500 });
        logins.DailyRewardsLog.Add(new DailyRewardLog { UserId = uid, RewardDate = new DateOnly(2026, 12, 18), Kind = RewardKind.Login, Slot = 1, Amount = 500 });
        await logins.SaveChangesAsync();
    }

    [Fact]
    public async Task Escrow_one_seat_per_user_owner_consistency_and_seat_range()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        var table = "T" + Guid.NewGuid().ToString("N")[..8];
        db.TableEscrow.Add(new TableEscrow { TableId = table, Seat = 0, OwnerType = "user", UserId = uid, Tier = RoomTier.Rookie, Stack = 100 });
        await db.SaveChangesAsync();

        await using var second = pg.NewContext();   // mesmo usuário em outro assento/mesa
        second.TableEscrow.Add(new TableEscrow { TableId = table + "x", Seat = 1, OwnerType = "user", UserId = uid, Tier = RoomTier.Rookie, Stack = 100 });
        Assert.Equal("23505", await Sqlstate(() => second.SaveChangesAsync()));

        await using var botWithUser = pg.NewContext();
        botWithUser.TableEscrow.Add(new TableEscrow { TableId = table, Seat = 2, OwnerType = "bot", UserId = uid, Tier = RoomTier.Rookie, Stack = 1 });
        Assert.Equal("23514", await Sqlstate(() => botWithUser.SaveChangesAsync()));

        await using var seat6 = pg.NewContext();
        seat6.TableEscrow.Add(new TableEscrow { TableId = table, Seat = 6, OwnerType = "bot", Tier = RoomTier.Rookie, Stack = 1 });
        Assert.Equal("23514", await Sqlstate(() => seat6.SaveChangesAsync()));

        await using var bots = pg.NewContext();     // vários bots (user_id NULL) coexistem
        bots.TableEscrow.Add(new TableEscrow { TableId = table, Seat = 3, OwnerType = "bot", Tier = RoomTier.Rookie, Stack = 1 });
        bots.TableEscrow.Add(new TableEscrow { TableId = table, Seat = 4, OwnerType = "bot", Tier = RoomTier.Rookie, Stack = 1 });
        await bots.SaveChangesAsync();
    }

    [Fact]
    public async Task Defaults_and_house_account_may_go_negative()
    {
        await using var db = pg.NewContext();
        var uid = await AddUser(db);
        var u = await db.Users.SingleAsync(x => x.Id == uid);
        Assert.Equal("active", u.Status);
        db.HouseAccounts.Add(new HouseAccount { Tier = RoomTier.High, Balance = -50 }); // banca dos bots pode ser negativa
        db.Cosmetics.Add(new Cosmetic { Sku = "sku-" + Guid.NewGuid().ToString("N")[..8], Type = CosmeticType.Avatar, Name = "x", Rarity = "common", Price = 0 });
        await db.SaveChangesAsync();
        Assert.True(await db.Cosmetics.AnyAsync(c => c.Active)); // DEFAULT true preservado
    }

    [Fact]
    public async Task Foreign_key_without_user_is_refused()
    {
        await using var db = pg.NewContext();
        db.Wallets.Add(new Wallet { UserId = Guid.NewGuid(), Balance = 0 });
        Assert.Equal("23503", await Sqlstate(() => db.SaveChangesAsync()));
    }
}
