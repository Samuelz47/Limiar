using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Wallet;

/// <summary>P-119 (SEC-M4L2-05 c): um saldo mais velho nunca fica por cima de um mais novo no cache de exibição.</summary>
public sealed class BalanceCacheTests
{
    private static readonly Guid User = Guid.NewGuid();

    /// <summary>O "banco": o saldo gravado e, se preciso, leituras que o teste solta à mão.</summary>
    private sealed class Db
    {
        public long Balance { get; set; }
        public int Reads { get; private set; }
        public Queue<Task<long>> Pending { get; } = new();

        public Task<long> ReadAsync(Guid _)
        {
            Reads++;
            return Pending.TryDequeue(out var t) ? t : Task.FromResult(Balance);
        }
    }

    private static long Cached(BalanceCache cache)
    {
        Assert.True(cache.TryGet(User, out var b));
        return b;
    }

    [Fact]
    public async Task Sequential_changes_apply_directly_without_reading_the_database()
    {
        var db = new Db();
        var cache = new BalanceCache(db.ReadAsync);
        Assert.False(cache.TryGet(User, out _));
        foreach (var balance in new long[] { 1_000, 700, 950 })
        {
            await cache.Changed(User, cache.Begin(), balance);
            Assert.Equal(balance, Cached(cache));
        }
        Assert.Equal(0, db.Reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Crossed_changes_end_with_the_committed_balance_in_any_order_of_arrival(bool olderArrivesLast)
    {
        // Compra 1.000 → 700 e depois buy-in 700 → 200, as duas em voo ao mesmo tempo.
        var db = new Db { Balance = 200 };
        var cache = new BalanceCache(db.ReadAsync);
        var purchase = cache.Begin();
        var buyIn = cache.Begin();
        var arrivals = olderArrivesLast ? new[] { (buyIn, 200L), (purchase, 700L) } : [(purchase, 700L), (buyIn, 200L)];
        foreach (var (start, balance) in arrivals) await cache.Changed(User, start, balance);

        Assert.Equal(200, Cached(cache));
        Assert.Equal(1, db.Reads);
    }

    [Fact]
    public async Task A_read_that_started_before_a_change_does_not_cover_it()
    {
        var cache = new BalanceCache(new Db().ReadAsync);
        var read = cache.Begin(); // leu 1.000 no banco, mas a resposta demorou
        await cache.Changed(User, cache.Begin(), 700);
        Assert.False(cache.Observed(User, read, 1_000));
        Assert.Equal(700, Cached(cache));
    }

    [Fact]
    public async Task A_reread_crossed_by_another_value_reads_again()
    {
        var db = new Db { Balance = 200 };
        var slow = new TaskCompletionSource<long>();
        db.Pending.Enqueue(slow.Task);
        var cache = new BalanceCache(db.ReadAsync);

        var purchase = cache.Begin();
        await cache.Changed(User, cache.Begin(), 500);
        var reread = cache.Changed(User, purchase, 700); // cruzou: relê, e a leitura fica presa
        Assert.False(reread.IsCompleted);
        Assert.Equal(500, Cached(cache)); // o valor incerto não apareceu
        await cache.Changed(User, cache.Begin(), 200);
        slow.SetResult(500); // retrato antigo

        await reread;
        Assert.Equal(200, Cached(cache));
        Assert.Equal(2, db.Reads);
    }

    [Fact]
    public async Task Without_a_mark_a_known_account_is_reread_and_an_unknown_one_takes_the_value()
    {
        var db = new Db { Balance = 1_300 };
        var cache = new BalanceCache(db.ReadAsync);
        await cache.Changed(User, 0, 1_000);
        Assert.Equal((1_000, 0), (Cached(cache), db.Reads));
        await cache.Changed(User, 0, 1_100);
        Assert.Equal((1_300, 1), (Cached(cache), db.Reads));
    }

    [Fact]
    public async Task A_failed_reread_does_not_throw_and_other_accounts_do_not_interfere()
    {
        var db = new Db();
        db.Pending.Enqueue(Task.FromException<long>(new TimeoutException("banco fora")));
        var cache = new BalanceCache(db.ReadAsync);
        var start = cache.Begin();
        await cache.Changed(User, cache.Begin(), 500);
        await cache.Changed(User, start, 700);
        Assert.Equal(500, Cached(cache));

        var other = Guid.NewGuid();
        await cache.Changed(other, start, 42); // marca antiga, mas nada entrou nesta conta
        Assert.True(cache.TryGet(other, out var b) && b == 42);
        Assert.Equal(1, db.Reads);
    }
}
