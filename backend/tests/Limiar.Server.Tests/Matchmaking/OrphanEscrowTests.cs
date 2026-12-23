using Limiar.Contracts;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// P-402 (SEC-R180-01, D-147): o escrow que um processo morto deixou depois do crash recovery volta ao jogador no pedido
/// seguinte dele, uma vez só; o escrow de uma mesa deste processo nunca é tocado por esse caminho.
/// </summary>
public abstract class OrphanEscrowScenarios
{
    private const string Dead = "morta"; // id que este processo nunca criou

    private protected abstract Task<PgDatabase?> DatabaseAsync();

    private sealed class Rig(MatchmakerHarness h, FaultyCashOutWallet wallet, PgDatabase? db) : IAsyncDisposable
    {
        public MatchmakerHarness H => h;
        public FaultyCashOutWallet Wallet => wallet;
        public IEscrowStore Escrow => db?.Escrow ?? (IEscrowStore)h.Escrow;

        public MatchmakingPlayer User(long balance = 10_000) => h.User(Guid.NewGuid().ToString(), balance: balance);

        /// <summary>O que o processo morto gravou: débito + escrow.</summary>
        public async Task OrphanAsync(string user, long amount, int seat = 0) => Assert.True((await wallet.BuyInAsync(
            new BuyInRequest(Dead, seat, "rookie", EscrowOwner.User(user), amount, $"buyin:{Dead}:{seat}:{user[..8]}"))).Ok);

        public async Task<int> CrashPaymentsAsync() =>
            (db is null ? h.Wallet.Ledger : await db.TableLedgerAsync()).Count(e => e.IdempotencyKey.StartsWith("crash:", StringComparison.Ordinal));

        public async Task AssertConservedAsync()
        {
            await h.SettleAsync();
            if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
            else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
            foreach (var table in h.Registry.Tables.Select(t => t.TableId).Append(Dead))
            {
                var audit = await wallet.AuditTableAsync(table);
                Assert.Equal(audit.EscrowTotal, audit.LedgerNet);
            }
        }

        public int Alerts(string text) => h.Log.Entries.Count(e => e.Message.Contains(text, StringComparison.Ordinal));

        public async ValueTask DisposeAsync()
        {
            await h.DisposeAsync();
            if (db is not null) await db.DisposeAsync();
        }
    }

    private async Task<Rig> CreateAsync()
    {
        var db = await DatabaseAsync();
        FaultyCashOutWallet? wallet = null;
        var h = new MatchmakerHarness(pg: db, wrapWallet: w => wallet = new FaultyCashOutWallet(w)) { HumansPlay = false };
        return new Rig(h, wallet!, db);
    }

    [Fact]
    public async Task P_402_orphan_escrow_is_returned_and_the_player_sits()
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        await rig.OrphanAsync(a.UserId, 600);

        var r = await rig.H.JoinAsync(a, 400);

        Assert.Equal(JoinStatus.Seated, r.Status);
        Assert.Equal((r.Seat!.TableId, 400L), ((await rig.Escrow.FindByUserAsync(a.UserId))!.TableId, (await rig.Escrow.FindByUserAsync(a.UserId))!.Stack));
        Assert.Equal(9_600, await rig.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal((1, 0), (await rig.CrashPaymentsAsync(), rig.Alerts("ALERTA")));
        await rig.AssertConservedAsync();
    }

    /// <summary>Quem tinha quase tudo no escrow órfão era recusado antes do buy-in, por saldo.</summary>
    [Fact]
    public async Task P_402_player_whose_balance_is_in_the_orphan_escrow_sits()
    {
        await using var rig = await CreateAsync();
        var a = rig.User(1_000);
        await rig.OrphanAsync(a.UserId, 1_000);

        Assert.Equal(JoinStatus.Seated, (await rig.H.JoinAsync(a, 1_000)).Status);
        Assert.Equal((0L, 1), (await rig.Wallet.GetBalanceAsync(a.UserId), await rig.CrashPaymentsAsync()));
        await rig.AssertConservedAsync();

        var poor = rig.User(100); // sem escrow órfão, a recusa por saldo é a de sempre
        Assert.Equal(ErrorCodes.InsufficientBalance, (await rig.H.JoinAsync(poor, 400)).ErrorCode);
    }

    /// <summary>O escrow guarda o fim da última mão: é esse valor que volta, e o assento de outra pessoa na mesma mesa fica.</summary>
    [Fact]
    public async Task P_402_pays_the_persisted_stack_and_only_the_escrow_of_the_player()
    {
        await using var rig = await CreateAsync();
        var (a, b) = (rig.User(), rig.User());
        await rig.OrphanAsync(a.UserId, 600);
        await rig.OrphanAsync(b.UserId, 600, seat: 1);
        await rig.Escrow.PersistHandAsync(Dead, 7, [new(0, 900), new(1, 300)]);

        Assert.Equal(JoinStatus.Seated, (await rig.H.JoinAsync(a, 400)).Status);
        Assert.Equal(10_000 - 600 + 900 - 400, await rig.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal((Dead, 300L), ((await rig.Escrow.FindByUserAsync(b.UserId))!.TableId, (await rig.Escrow.FindByUserAsync(b.UserId))!.Stack));
        Assert.Equal(0, rig.Alerts("ALERTA"));
        await rig.AssertConservedAsync();
    }

    /// <summary>Fichas debitadas que o escrow não tem não somem caladas: 4404 da mesa, como no crash recovery.</summary>
    [Fact]
    public async Task P_402_ledger_that_does_not_match_the_remaining_escrow_is_alerted()
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        await rig.OrphanAsync(a.UserId, 600);
        await rig.Escrow.PersistHandAsync(Dead, 7, [new(0, 500)]);

        Assert.Equal(JoinStatus.Seated, (await rig.H.JoinAsync(a, 400)).Status);
        Assert.Equal(1, rig.Alerts($"mesa {Dead}: 100 fichas para ajuste manual"));
    }

    /// <summary>A devolução fica sem resposta, com ou sem commit: o pedido é recusado e o seguinte senta. Um pagamento só.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    public async Task P_402_unanswered_refund_is_paid_once(bool commits, int failures)
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        await rig.OrphanAsync(a.UserId, 600);
        rig.Wallet.OnCashOut = async (request, inner) =>
        {
            if (failures-- <= 0) return await inner(request);
            if (commits) await inner(request);
            throw new TimeoutException("devolução sem resposta (teste)");
        };

        var exhausted = failures == Matchmaker.WalletAttempts;
        var r = await rig.H.JoinAsync(a, 400);
        Assert.Equal(exhausted ? ErrorCodes.AlreadySeated : null, r.ErrorCode);
        if (exhausted) Assert.Equal(JoinStatus.Seated, (await rig.H.JoinAsync(a, 400)).Status);

        Assert.Equal((9_600L, 1), (await rig.Wallet.GetBalanceAsync(a.UserId), await rig.CrashPaymentsAsync()));
        await rig.AssertConservedAsync();
    }

    [Fact]
    public async Task P_402_concurrent_requests_pay_once_and_seat_once()
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        await rig.OrphanAsync(a.UserId, 600);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            Task.Run(() => rig.H.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 400)))));

        Assert.Single(results, r => r.Status == JoinStatus.Seated);
        Assert.Equal(7, results.Count(r => r.ErrorCode == ErrorCodes.AlreadySeated));
        Assert.Equal((9_600L, 1), (await rig.Wallet.GetBalanceAsync(a.UserId), await rig.CrashPaymentsAsync()));
        await rig.AssertConservedAsync();
    }

    /// <summary>
    /// P-418 (SEC-R187-01): o stack muda depois da leitura <b>e</b> a resposta da devolução se perde com o pagamento gravado. A
    /// repetição reconhece o próprio efeito, mesmo com o valor pago diferente do lido antes.
    /// </summary>
    [Fact]
    public async Task P_418_changed_stack_with_the_reply_lost_is_paid_once()
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        await rig.OrphanAsync(a.UserId, 600);
        var lost = false;
        rig.Wallet.OnCashOut = async (request, inner) =>
        {
            if (lost) return await inner(request);
            lost = true;
            Assert.True((await rig.Wallet.TopUpAsync(new TopUpRequest(Dead, 0, 100, "rebuy:tarde"))).Ok);
            Assert.True((await inner(request)).Ok);
            throw new TimeoutException("devolução sem resposta (teste)");
        };

        Assert.Equal(JoinStatus.Seated, (await rig.H.JoinAsync(a, 400)).Status);
        Assert.Equal((9_600L, 1, 0), (await rig.Wallet.GetBalanceAsync(a.UserId), await rig.CrashPaymentsAsync(), rig.Alerts("ALERTA")));
        await rig.AssertConservedAsync();
    }

    // ------------------------------------------------ devolução pedida fora do matchmaking (P-417, sessão de anúncio)

    [Fact]
    public async Task P_417_orphan_escrow_is_returned_once_without_joining()
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        await rig.OrphanAsync(a.UserId, 600);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => rig.H.Matchmaker.ReturnOrphanEscrowAsync(a.UserId))));

        Assert.Single(results, r => r);
        Assert.Null(await rig.Escrow.FindByUserAsync(a.UserId));
        Assert.Equal((10_000L, 1, 0), (await rig.Wallet.GetBalanceAsync(a.UserId), await rig.CrashPaymentsAsync(), rig.Alerts("ALERTA")));
        await rig.AssertConservedAsync();
    }

    /// <summary>Quem está numa mesa deste processo (sentado, em quarentena com a mesa sã ou suspensa) não tem o escrow tocado.</summary>
    [Theory]
    [InlineData("sentado")]
    [InlineData("quarentena")]
    [InlineData("suspensa")]
    public async Task P_417_escrow_of_a_table_of_this_process_is_not_returned(string state)
    {
        await using var rig = await CreateAsync();
        var a = rig.User();
        var seat = (await rig.H.JoinAsync(a, 600)).Seat!;
        if (state != "sentado")
        {
            rig.Wallet.OnCashOut = (request, inner) => request.IdempotencyKey.StartsWith("crash:", StringComparison.Ordinal)
                ? inner(request) // a carteira pagaria: só a guarda do Matchmaker impede
                : state == "suspensa" && !request.IdempotencyKey.EndsWith(":e", StringComparison.Ordinal)
                ? new(WalletResult.Fail(ErrorCodes.InvalidAmount, 0))
                : throw new TimeoutException("carteira sem resposta (teste)");
            Assert.True((await rig.H.Matchmaker.LeaveAsync(a.UserId)).Ok);
            await rig.H.SettleAsync();
            Assert.Equal((1, state == "suspensa" ? 1L : 0L), (rig.H.Matchmaker.QuarantinedSeats, rig.H.Matchmaker.SuspendedTables));
        }

        Assert.False(await rig.H.Matchmaker.ReturnOrphanEscrowAsync(a.UserId));
        Assert.Equal(600, (await rig.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);
        Assert.Equal(0, await rig.CrashPaymentsAsync());
    }

    // ------------------------------------------------ mesa deste processo: nunca

    /// <summary>Mesa viva: um escrow do jogador nela que o Matchmaker não conhece continua lá, nos dois caminhos.</summary>
    [Theory]
    [InlineData(10_000)]
    [InlineData(600)] // saldo 0: o caminho do saldo insuficiente
    public async Task P_402_escrow_of_a_live_table_is_never_returned(long balance)
    {
        await using var rig = await CreateAsync();
        var live = await rig.H.SeatAsync(Guid.NewGuid().ToString(), 400);
        var a = rig.User(balance);
        Assert.True((await rig.Wallet.BuyInAsync(new BuyInRequest(live.TableId, 5, "rookie", EscrowOwner.User(a.UserId), 600, "buyin:x"))).Ok);

        Assert.False((await rig.H.JoinAsync(a, 400)).Ok);
        Assert.Equal(600, (await rig.Escrow.GetAsync(live.TableId, 5))!.Stack);
        Assert.Equal(0, await rig.CrashPaymentsAsync());
    }

    /// <summary>
    /// Assento em quarentena, com a mesa sã (<paramref name="suspended"/> falso) ou suspensa: a operação está em andamento e
    /// só ela paga. O jogador entra de novo quando ela termina.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P_402_escrow_in_quarantine_is_never_returned(bool suspended)
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = rig.User();
        var seat = (await h.JoinAsync(a, 600)).Seat!;
        rig.Wallet.OnCashOut = (request, inner) => request.IdempotencyKey.StartsWith("crash:", StringComparison.Ordinal)
            ? inner(request) // a carteira pagaria: só a guarda do Matchmaker impede
            : suspended && !request.IdempotencyKey.EndsWith(":e", StringComparison.Ordinal) ? new(WalletResult.Fail(ErrorCodes.InvalidAmount, 0)) // gatilho 3 de 04 A7: suspende, e a devolução fica sem resposta
            : throw new TimeoutException("carteira sem resposta (teste)");
        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();
        Assert.Equal((1, suspended ? 1L : 0L), (h.Matchmaker.QuarantinedSeats, h.Matchmaker.SuspendedTables));

        for (var i = 0; i < 2; i++) Assert.Equal(ErrorCodes.AlreadySeated, (await h.JoinAsync(a, 400)).ErrorCode);
        Assert.Equal(600, (await rig.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);

        rig.Wallet.OnCashOut = null;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(a, 400)).Status);
        Assert.Equal((9_600L, 0), (await rig.Wallet.GetBalanceAsync(a.UserId), await rig.CrashPaymentsAsync()));
        await rig.AssertConservedAsync();
    }

    /// <summary>
    /// Mesa suspensa já encerrada cuja devolução a carteira recusou: o 4404 já mandou para o ajuste manual, e o escrow
    /// continua reservado ao crash recovery.
    /// </summary>
    [Fact]
    public async Task P_402_escrow_left_by_a_suspended_and_closed_table_of_this_process_is_never_returned()
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = rig.User();
        var seat = (await h.JoinAsync(a, 600)).Seat!;
        rig.Wallet.OnCashOut = (_, _) => new(WalletResult.Fail(ErrorCodes.InvalidAmount, 0));
        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();
        Assert.Empty(h.Registry.Tables);
        rig.Wallet.OnCashOut = null;

        Assert.Equal(ErrorCodes.AlreadySeated, (await h.JoinAsync(a, 400)).ErrorCode);
        Assert.Equal(600, (await rig.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);
        Assert.Equal(0, await rig.CrashPaymentsAsync());
    }
}

/// <summary>Com a carteira em memória.</summary>
public sealed class OrphanEscrowTests : OrphanEscrowScenarios
{
    private protected override Task<PgDatabase?> DatabaseAsync() => Task.FromResult<PgDatabase?>(null);
}

/// <summary>Os mesmos cenários no PostgreSQL. A queda com o commit em voo está em <c>PgReview180SecurityTests</c>.</summary>
[Collection("pg")]
public sealed class PgOrphanEscrowTests(PgContainerFixture pg) : OrphanEscrowScenarios
{
    private protected override async Task<PgDatabase?> DatabaseAsync() => await pg.CreateAsync();
}

/// <summary>Carteira com o cash-out e o buy-in trocáveis pelo teste.</summary>
internal sealed class FaultyCashOutWallet(IWalletService inner) : IWalletService
{
    public Func<CashOutRequest, Func<CashOutRequest, ValueTask<WalletResult>>, ValueTask<WalletResult>>? OnCashOut { get; set; }

    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
        OnCashOut is { } hook ? hook(request, r => inner.CashOutAsync(r, ct)) : inner.CashOutAsync(request, ct);

    public Func<BuyInRequest, Func<BuyInRequest, ValueTask<WalletResult>>, ValueTask<WalletResult>>? OnBuyIn { get; set; }

    public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) =>
        OnBuyIn is { } hook ? hook(request, r => inner.BuyInAsync(r, ct)) : inner.BuyInAsync(request, ct);
    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
        inner.RevertTopUpAsync(original, refusalCode, ct);
    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
}
