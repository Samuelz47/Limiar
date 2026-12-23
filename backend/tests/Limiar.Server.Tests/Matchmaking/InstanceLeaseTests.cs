using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// SEC-M4L2-06 (P-119, D-167): sem a trava de instância não há débito novo (entrada, fila, bot, recompra do humano e do bot),
/// o que começou com ela e termina sem ela é estornado, o que devolve fichas segue, e tudo volta quando ela é retomada.
/// </summary>
public sealed class InstanceLeaseTests
{
    /// <summary>Trava de mentira: <see cref="Session"/> nula = perdida. <see cref="Known"/> falso = perdida sem ninguém notar.</summary>
    private sealed class FakeLease : IInstanceLease
    {
        public long? Session { get; set; } = 1;
        public bool Known { get; set; } = true;
        public bool Held => Session is not null || !Known;
        public ValueTask<long?> ConfirmAsync() => new(Session);
    }

    /// <summary>Roda <see cref="AfterDebit"/> depois de cada débito gravado e conta os débitos pedidos.</summary>
    private sealed class DebitWallet(IWalletService inner) : IWalletService
    {
        public Action<string>? AfterDebit { get; set; }
        public List<string> Debits { get; } = [];

        public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) =>
            Debited(request.IdempotencyKey, await inner.BuyInAsync(request, ct));

        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) =>
            Debited(request.IdempotencyKey, await inner.TopUpAsync(request, ct));

        private WalletResult Debited(string key, WalletResult r)
        {
            Debits.Add(key);
            AfterDebit?.Invoke(key);
            return r;
        }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) => inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }

    private static (MatchmakerHarness H, FakeLease Lease, DebitWallet Wallet) Create(ulong seed = 1)
    {
        var lease = new FakeLease();
        DebitWallet? wallet = null;
        var h = new MatchmakerHarness(seed, wrapWallet: w => wallet = new DebitWallet(w), lease: lease);
        return (h, lease, wallet!);
    }

    private static int Seats(MatchmakerHarness h, string table) => h.Table(table).Seats.Count(s => s is not null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a queda ainda não foi notada: só a conferência no banco a vê
    public async Task Join_without_the_lock_is_refused_without_debit_and_works_again_when_it_is_retaken(bool known)
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        var a = await h.SeatAsync("a");
        (lease.Session, lease.Known) = (null, known);
        wallet.Debits.Clear();

        var b = h.User("b");
        var refused = await h.JoinAsync(b);
        Assert.Equal(ErrorCodes.ServerDraining, refused.ErrorCode);
        Assert.Empty(wallet.Debits);
        Assert.False(h.Matchmaker.IsDraining); // reversível: não é o modo drain
        Assert.True(h.Registry.TryGetSeat("a", out var still) && still.TableId == a.TableId);

        lease.Session = 2;
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(b)).Status);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // perdida e retomada no meio do débito: outra sessão não prova nada
    public async Task Buy_in_that_ends_without_the_lock_is_reverted_and_nobody_sits(bool retaken)
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        wallet.AfterDebit = _ => lease.Session = retaken ? 2 : null;

        var refused = await h.JoinAsync(h.User("a"));

        Assert.Equal(ErrorCodes.ServerDraining, refused.ErrorCode);
        Assert.Single(wallet.Debits);
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.DoesNotContain(h.Sink.Updates.SelectMany(u => u.Events), e => e is PlayerSeated);
        Assert.Empty(h.Registry.Tables);
    }

    [Fact]
    public async Task Rebuy_without_the_lock_is_refused_and_the_same_key_works_after_it_is_retaken()
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        var a = await h.SeatAsync("a", buyIn: 400);
        wallet.Debits.Clear();
        lease.Session = null;

        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).ErrorCode);
        Assert.Empty(wallet.Debits);

        lease.Session = 2;
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).Ok);
        await h.SettleAsync();
        Assert.Equal(500, (await h.Escrow.GetAsync(a.TableId, a.Seat))!.Stack);

        // Começa com a trava e termina sem ela: estornada, e a mesa não a recebe.
        wallet.AfterDebit = _ => lease.Session = null;
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k2"))).ErrorCode);
        await h.SettleAsync();
        Assert.Equal(500, (await h.Escrow.GetAsync(a.TableId, a.Seat))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 500, await h.Wallet.GetBalanceAsync("a"));
        Assert.Single(h.Sink.Updates.SelectMany(u => u.Events).OfType<PlayerRebought>());
        Assert.Equal(0, h.Matchmaker.RetainedSeats);
    }

    /// <summary>Os bots não entram sem a trava, e entram sozinhos depois que ela volta (a mesa à espera não gera eventos).</summary>
    [Fact]
    public async Task Bots_are_not_debited_without_the_lock_and_fill_the_table_when_it_is_retaken()
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        var a = await h.SeatAsync("a");
        lease.Session = null;
        await h.AdvanceAsync(Matchmaker.BotFillDelayMs + 5_000);
        Assert.Single(wallet.Debits); // só o buy-in de "a"
        Assert.Equal(1, Seats(h, a.TableId));

        lease.Session = 2;
        await h.AdvanceAsync(2_500);
        Assert.Equal(4, Seats(h, a.TableId));
    }

    [Fact]
    public async Task Bot_buy_in_that_ends_without_the_lock_goes_back_to_the_house()
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        var a = await h.SeatAsync("a");
        wallet.AfterDebit = _ => lease.Session = null;
        await h.AdvanceAsync(Matchmaker.BotFillDelayMs + 1_000);
        Assert.Equal(2, wallet.Debits.Count);
        Assert.Equal((1, 0L), (Seats(h, a.TableId), h.Wallet.TotalHouseBalance));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>A mesma partida de <c>BotRebuyUncertainScenarios</c>: um bot cai abaixo de 30% e recompraria.</summary>
    [Fact]
    public async Task Bot_rebuy_waits_for_the_lock_and_hands_go_on()
    {
        var (h, lease, wallet) = Create(seed: 27);
        await using var _ = h;
        await h.SeatAsync("a");
        await h.AdvanceAsync(Matchmaker.BotFillDelayMs + 100);
        lease.Session = null;
        wallet.Debits.Clear();
        var hands = Hands();
        await h.AdvanceAsync(600_000);
        Assert.True(Hands() > hands + 3, "as mãos não seguiram sem a trava");
        Assert.Empty(wallet.Debits);

        lease.Session = 2;
        await h.AdvanceUntilAsync(() => wallet.Debits.Any(k => k.StartsWith("botrebuy:", StringComparison.Ordinal)));
        Assert.Equal(0, h.Matchmaker.LedgerViolations);

        int Hands() => h.Sink.Updates.SelectMany(u => u.Events).OfType<PotsAwarded>().Count();
    }

    [Fact]
    public async Task Queued_player_is_refused_when_the_seat_opens_without_the_lock()
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        await h.SeatAsync("a");
        await h.AdvanceAsync(Matchmaker.BotFillDelayMs + 100);
        await h.SeatAsync("b");
        await h.SeatAsync("c");
        Assert.Equal(JoinStatus.Queued, (await h.JoinAsync(h.User("d"))).Status);
        lease.Session = null;
        wallet.Debits.Clear();

        await h.AdvanceUntilAsync(() => !h.Listener.QueueFailed.IsEmpty);

        Assert.Equal(("d", ErrorCodes.ServerDraining), Assert.Single(h.Listener.QueueFailed));
        Assert.Empty(wallet.Debits);
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("d"));
    }

    [Fact]
    public async Task Cash_out_goes_on_without_the_lock()
    {
        var (h, lease, _) = Create();
        await using var __ = h;
        await h.SeatAsync("a");
        lease.Session = null;
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(0, h.Escrow.TotalStack);
    }

    /// <summary>Sem a trava, a mesa do "órfão" pode estar viva em outra api: devolver o escrow dela criaria fichas.</summary>
    [Fact]
    public async Task Orphan_escrow_is_not_returned_without_the_lock()
    {
        var (h, lease, wallet) = Create();
        await using var _ = h;
        h.User("a");
        Assert.True((await wallet.BuyInAsync(new BuyInRequest("outra", 0, "rookie", EscrowOwner.User("a"), 600, "buyin:outra:0:x"))).Ok);
        (lease.Session, lease.Known) = (null, false);
        Assert.False(await h.Matchmaker.ReturnOrphanEscrowAsync("a"));
        Assert.Equal(600, (await h.Escrow.FindByUserAsync("a"))!.Stack);

        lease.Session = 2;
        Assert.True(await h.Matchmaker.ReturnOrphanEscrowAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
    }
}

/// <summary>SEC-M4L2-06 com a <see cref="InstanceLock"/> e o ledger no PostgreSQL real.</summary>
[Collection("pg")]
public sealed class PgInstanceLeaseTests(PgContainerFixture pg)
{
    /// <summary>O monitor só confere de hora em hora: o que os testes veem não vem do intervalo.</summary>
    private static readonly InstanceLockOptions Slow = new() { WaitSeconds = 0, CheckIntervalSeconds = 3600 };

    private const string Holder = "SELECT pid FROM pg_locks WHERE locktype = 'advisory' AND objsubid = 2 AND granted " +
        "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _stopping = new();
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() => _stopping.Cancel();
    }

    private static async Task<bool> WithinAsync(TimeSpan limit, Func<bool> condition)
    {
        var end = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow >= end) return false;
            await Task.Delay(20);
        }
        return true;
    }

    [Fact]
    public async Task Dropped_lock_connection_is_seen_at_once_and_the_lock_is_retaken_by_another_session()
    {
        await using var db = await pg.CreateAsync();
        var life = new Lifetime();
        await using var gate = new InstanceLock(db.DataSource, Slow, NullLogger<InstanceLock>.Instance, life);
        await gate.StartingAsync(CancellationToken.None);
        var first = await gate.ConfirmAsync();
        Assert.NotNull(first);
        Assert.Equal(first, await gate.ConfirmAsync());

        await db.ScalarAsync($"SELECT count(pg_terminate_backend(({Holder})))");

        Assert.True(await WithinAsync(TimeSpan.FromSeconds(15), () => gate.ConfirmAsync().AsTask().GetAwaiter().GetResult() is { } n && n != first),
            "a trava não foi retomada sem esperar o intervalo do monitor");
        Assert.True(gate.Held);
        Assert.False(life.ApplicationStopping.IsCancellationRequested); // a sessão antiga ainda soltando a trava não é "outra api"
    }

    /// <summary>A conferência vale o que o servidor sabe: a trava solta com a conexão ainda viva já dá <c>null</c>.</summary>
    [Fact]
    public async Task Confirm_right_after_the_drop_never_says_the_lock_is_held()
    {
        await using var db = await pg.CreateAsync();
        await using var gate = new InstanceLock(db.DataSource, Slow, NullLogger<InstanceLock>.Instance);
        await gate.StartingAsync(CancellationToken.None);
        var first = await gate.ConfirmAsync();
        // Espera no servidor o processo sumir, e confere em seguida.
        await db.ScalarAsync($"SELECT count(pg_terminate_backend(({Holder}), 5000))");
        Assert.NotEqual(first, await gate.ConfirmAsync());
    }

    /// <summary>
    /// O cenário do finding: a trava cai com mesas vivas e outra api a toma. Esta não debita mais ninguém (antes, até 10 s de
    /// entradas aceitas) e para; a mesa viva não perde nem cria fichas.
    /// </summary>
    [Fact]
    public async Task Buy_in_is_refused_from_the_moment_another_instance_has_the_lock()
    {
        await using var db = await pg.CreateAsync();
        var life = new Lifetime();
        await using var gate = new InstanceLock(db.DataSource, Slow, NullLogger<InstanceLock>.Instance, life);
        await gate.StartingAsync(CancellationToken.None);
        await using var h = new MatchmakerHarness(pg: db, lease: gate) { HumansPlay = false };
        var (a, b) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        await h.SeatAsync(a);
        var userB = h.User(b);

        // A outra api já espera na fila da trava: toma no instante em que a sessão desta cai.
        await using var other = new NpgsqlConnection(db.ConnectionString);
        await other.OpenAsync();
        await using var take = new NpgsqlCommand($"SELECT pg_advisory_lock({InstanceLock.LockSpace}, {InstanceLock.LockKey})", other);
        var taken = take.ExecuteNonQueryAsync();
        Assert.True(await WithinAsync(TimeSpan.FromSeconds(10), () =>
            db.ScalarAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted").GetAwaiter().GetResult() > 0));
        await db.ScalarAsync($"SELECT count(pg_terminate_backend(({Holder})))");
        await taken;

        Assert.Equal(ErrorCodes.ServerDraining, (await h.JoinAsync(userB)).ErrorCode);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{b}' AND reason = 'table_buyin'"));
        Assert.True(await WithinAsync(TimeSpan.FromSeconds(InstanceLock.TakenGraceSeconds + 10), () => life.ApplicationStopping.IsCancellationRequested),
            "outra api com a trava e esta não parou");
        Assert.False(gate.Held);
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }
}
