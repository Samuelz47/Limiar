using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// P-08 (SEC-T8-04, D-136): a mesa trava e o Matchmaker desiste de esperar. Em todo caminho com débito, a mesa volta mais
/// tarde e a mensagem abandonada <b>não</b> é aplicada: as fichas são conservadas (INV-01, INV-02) e o harness falha qualquer
/// teste que deixe violação da <c>INV-02-LEDGER</c>. Relógio virtual; a mesa trava num sinal, nunca por tempo.
/// </summary>
public abstract class StalledTableScenarios
{
    private const long WaitMs = 2_000; // MatchmakingOptions.TableWaitMs

    private protected abstract Task<PgDatabase?> DatabaseAsync();

    private static string NewUser() => Guid.NewGuid().ToString();

    /// <summary>Harness, carteira com ganchos e a soma das fichas do sistema.</summary>
    private sealed class Rig(MatchmakerHarness h, HookWallet wallet, PgDatabase? db) : IAsyncDisposable
    {
        public MatchmakerHarness H => h;
        public HookWallet Wallet => wallet;

        public async Task AssertConservedAsync()
        {
            await h.SettleAsync();
            foreach (var t in h.Registry.Tables) Assert.True((await t.Actor.ReadCashAsync()).Conserved);
            if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
            else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
            Assert.Equal((0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.ConservationViolations));
        }

        public async Task<long> BalanceAsync(string user) => await wallet.GetBalanceAsync(user);

        public async Task<long?> EscrowAsync(SeatAssignment seat) =>
            (await (db?.Escrow ?? (IEscrowStore)h.Escrow).GetAsync(seat.TableId, seat.Seat))?.Stack;

        public async ValueTask DisposeAsync()
        {
            await h.DisposeAsync();
            if (db is not null) await db.DisposeAsync();
        }
    }

    private async Task<Rig> CreateAsync(ulong seed = 1, MatchmakingOptions? options = null)
    {
        var db = await DatabaseAsync();
        HookWallet? wallet = null;
        var h = new MatchmakerHarness(seed, options, pg: db, wrapWallet: w => wallet = new HookWallet(w)) { HumansPlay = false };
        return new Rig(h, wallet!, db);
    }

    /// <summary>Prende a thread da mesa até o <c>Release</c>. Volta com a mesa já presa.</summary>
    internal sealed class Stall : IDisposable
    {
        private readonly ManualResetEventSlim _gate = new();

        public static async Task<Stall> OfAsync(TableActor actor)
        {
            var stall = new Stall();
            var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = actor.InvokeAsync(_ => { inside.SetResult(); return stall._gate.Wait(TimeSpan.FromSeconds(20)); });
            await inside.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return stall;
        }

        public void Release() => _gate.Set();
        public void Dispose() => _gate.Set();
    }

    /// <summary>Espera o Matchmaker começar a esperar a mesa (o prazo dele no relógio) e o vence.</summary>
    /// <param name="stalled">Quando a mesa só trava no meio do pedido: antes disso o prazo no relógio é o de uma espera anterior
    /// (a pré-checagem), que a mesa ainda responde.</param>
    private static async Task<T> GiveUpAsync<T>(MatchmakerHarness h, Task<T> pending, Func<bool>? stalled = null)
    {
        var due = h.Clock.NowMs + WaitMs;
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (stalled?.Invoke() == false || h.Clock.NextDueMs != due)
        {
            Assert.False(pending.IsCompleted, "respondeu sem esperar a mesa");
            Assert.True(DateTime.UtcNow < limit, "o Matchmaker não chegou a esperar a mesa");
            await Task.Delay(1);
        }
        h.Clock.AdvanceTo(due - 1);
        await Task.Delay(20);
        Assert.False(pending.IsCompleted, "desistiu antes do prazo");
        h.Clock.AdvanceTo(due);
        return await pending.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static int Count<T>(MatchmakerHarness h, Func<T, bool> match) where T : DomainEvent =>
        h.Sink.Updates.SelectMany(u => u.Events).OfType<T>().Count(match);

    [Fact]
    public async Task SitDown_given_up_after_the_debit_is_refunded_and_never_applied()
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = await h.SeatAsync(NewUser());
        var b = h.User(NewUser());
        using var stall = await Stall.OfAsync(h.Table(a.TableId).Actor);

        var r = await GiveUpAsync(h, h.Matchmaker.JoinAsync(new JoinRequest(b, "rookie", 500)));

        Assert.Equal(ErrorCodes.ServerDraining, r.ErrorCode);
        Assert.Equal(1, rig.Wallet.BuyIns(500)); // o débito aconteceu mesmo
        Assert.Equal(MatchmakerHarness.Balance, await rig.BalanceAsync(b.UserId));
        Assert.False(h.Registry.TryGetSeat(b.UserId, out _));
        Assert.Equal(1, h.Matchmaker.TableTimeouts);

        stall.Release();
        await rig.AssertConservedAsync();
        Assert.Equal(1, h.StateOf(a.TableId).Seats.Count(s => s is not null)); // o SitDown abandonado não sentou ninguém
        Assert.Equal(1, Count<PlayerSeated>(h, _ => true));

        // A mesa voltou ao matchmaking: agora ele senta nela.
        var again = await h.JoinAsync(b, 500);
        Assert.Equal((JoinStatus.Seated, a.TableId), (again.Status, again.Seat!.TableId));
        Assert.Equal(500, await rig.EscrowAsync(again.Seat));
        await rig.AssertConservedAsync();
    }

    /// <summary>Mesa nova que trava ao sentar o 1º: estorno, e a mesa vazia é encerrada fora do laço.</summary>
    [Fact]
    public async Task SitDown_given_up_on_a_new_table_closes_it_without_holding_the_loop()
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = h.User(NewUser());
        Stall? stall = null;
        rig.Wallet.BeforeBuyIn = async _ => stall ??= await Stall.OfAsync(Assert.Single(h.Registry.Tables).Actor);

        var r = await GiveUpAsync(h, h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 500)), () => stall is not null);
        Assert.Equal(ErrorCodes.ServerDraining, r.ErrorCode);
        await h.Matchmaker.SyncAsync().WaitAsync(TimeSpan.FromSeconds(10)); // o laço não espera a mesa encerrar
        Assert.Empty(h.Registry.Tables);

        var other = await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 500)).WaitAsync(TimeSpan.FromSeconds(10)); // mesa nova, sã
        Assert.Equal(JoinStatus.Seated, other.Status);
        stall!.Release();
        await rig.AssertConservedAsync();
        Assert.Equal(MatchmakerHarness.Balance - 500, await rig.BalanceAsync(a.UserId));
        Assert.Equal(1, Count<PlayerSeated>(h, _ => true));
    }

    [Fact]
    public async Task Rebuy_given_up_after_the_debit_is_reverted_never_applied_and_its_replay_is_the_refusal()
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = await h.SeatAsync(NewUser(), buyIn: 400);
        Stall? stall = null;
        rig.Wallet.BeforeTopUp = async _ => stall ??= await Stall.OfAsync(h.Table(a.TableId).Actor); // depois da pré-checagem

        var r = await GiveUpAsync(h, h.Matchmaker.RebuyAsync(a.UserId, 100, Cmd.Id("k")), () => stall is not null);

        Assert.Equal(ErrorCodes.WrongPhase, r.ErrorCode);
        Assert.Equal((1, 1), (rig.Wallet.TopUps, rig.Wallet.Reverts));
        Assert.Equal(MatchmakerHarness.Balance - 400, await rig.BalanceAsync(a.UserId));
        Assert.Equal(400, await rig.EscrowAsync(a));
        // Mesa ainda presa: a repetição devolve a recusa gravada; comando novo é recusado na hora e sem débito.
        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync(a.UserId, 100, Cmd.Id("k")).WaitAsync(TimeSpan.FromSeconds(10))).ErrorCode);
        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync(a.UserId, 100, Cmd.Id("k2")).WaitAsync(TimeSpan.FromSeconds(10))).ErrorCode);
        Assert.Equal(1, rig.Wallet.TopUps);

        stall!.Release();
        await rig.AssertConservedAsync();
        Assert.Equal(0, Count<PlayerRebought>(h, _ => true));
        Assert.Equal(400, h.StateOf(a.TableId).Seats[a.Seat]!.Stack);
        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync(a.UserId, 100, Cmd.Id("k"))).ErrorCode);

        Assert.True((await h.Matchmaker.RebuyAsync(a.UserId, 100, Cmd.Id("k2"))).Ok);
        await rig.AssertConservedAsync();
        Assert.Equal((500L, 1), (await rig.EscrowAsync(a), Count<PlayerRebought>(h, _ => true)));
    }

    /// <summary>Desistência e carteira fora do ar juntas: cai na recompra incerta que já existe, e o estorno acerta tudo depois.</summary>
    [Fact]
    public async Task Rebuy_given_up_with_the_revert_failing_becomes_an_uncertain_rebuy_and_settles()
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = await h.SeatAsync(NewUser(), buyIn: 400);
        Stall? stall = null;
        rig.Wallet.BeforeTopUp = async _ => stall ??= await Stall.OfAsync(h.Table(a.TableId).Actor);
        rig.Wallet.RevertThrows = 3;

        var r = await GiveUpAsync(h, h.Matchmaker.RebuyAsync(a.UserId, 100, Cmd.Id("k")), () => stall is not null);
        Assert.Equal(ErrorCodes.WrongPhase, r.ErrorCode);
        Assert.Equal((1L, 1), (h.Matchmaker.UncertainRebuys, h.Matchmaker.RetainedSeats));

        stall!.Release();
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        await rig.AssertConservedAsync();
        Assert.Equal(0, Count<PlayerRebought>(h, _ => true));
        Assert.Equal(MatchmakerHarness.Balance - 400, await rig.BalanceAsync(a.UserId));
    }

    [Fact]
    public async Task Leave_given_up_keeps_the_player_seated_and_the_next_one_cashes_out_once()
    {
        await using var rig = await CreateAsync();
        var h = rig.H;
        var a = await h.SeatAsync(NewUser(), buyIn: 400);
        using var stall = await Stall.OfAsync(h.Table(a.TableId).Actor);

        var r = await GiveUpAsync(h, h.Matchmaker.LeaveAsync(a.UserId));
        Assert.Equal(ErrorCodes.WrongPhase, r.ErrorCode);
        stall.Release();
        await rig.AssertConservedAsync();
        Assert.True(h.Registry.TryGetSeat(a.UserId, out _)); // a saída cancelada não aconteceu depois
        Assert.Equal(0, Count<PlayerRemoved>(h, _ => true));

        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await rig.AssertConservedAsync();
        Assert.Equal(1, Count<PlayerRemoved>(h, _ => true));
        Assert.Equal(MatchmakerHarness.Balance, await rig.BalanceAsync(a.UserId));
        Assert.Null(await rig.EscrowAsync(a));
    }

    /// <summary>
    /// Corrida de verdade: a mesa volta no mesmo instante em que o prazo vence. Quem ganha varia; o desfecho é sempre um só, igual
    /// para a mesa, o registro e a carteira.
    /// </summary>
    [Fact]
    public async Task Table_coming_back_exactly_at_the_deadline_has_one_outcome()
    {
        // espera curta: as 12 voltas terminam antes de os bots entrarem (`Matchmaker.BotFillDelayMs` = 3 s)
        const long shortWaitMs = 200;
        await using var rig = await CreateAsync(options: new MatchmakingOptions { TableWaitMs = (int)shortWaitMs });
        var h = rig.H;
        var a = await h.SeatAsync(NewUser(), buyIn: 200);
        var applied = 0;
        for (var i = 0; i < 12; i++)
        {
            Stall? stall = null;
            rig.Wallet.BeforeTopUp = async _ => stall ??= await Stall.OfAsync(h.Table(a.TableId).Actor);
            var pending = h.Matchmaker.RebuyAsync(a.UserId, 10, Guid.NewGuid());
            var due = h.Clock.NowMs + shortWaitMs;
            while (stall is null || h.Clock.NextDueMs != due)
            {
                Assert.False(pending.IsCompleted);
                await Task.Delay(1);
            }
            await Task.WhenAll(Task.Run(() => stall!.Release()), Task.Run(() => h.Clock.AdvanceTo(due)));
            if ((await pending.WaitAsync(TimeSpan.FromSeconds(10))).Ok) applied++;
            await rig.AssertConservedAsync();
            Assert.Equal(applied, Count<PlayerRebought>(h, _ => true));
            if (h.StateOf(a.TableId).Phase != TablePhase.WaitingForPlayers) break; // os bots chegaram: o stack passa a variar
            Assert.Equal(200 + 10 * applied, await rig.EscrowAsync(a));
            Assert.Equal(200 + 10 * applied, h.StateOf(a.TableId).Seats[a.Seat]!.Stack);
        }
    }
}

/// <summary><see cref="StalledTableScenarios"/> com a carteira em memória, mais o que não depende da carteira.</summary>
public sealed class StalledTableTests : StalledTableScenarios
{
    private protected override Task<PgDatabase?> DatabaseAsync() => Task.FromResult<PgDatabase?>(null);

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static async Task ExpireAsync(MatchmakerHarness h, Task pending)
    {
        var due = h.Clock.NowMs + 2_000;
        while (h.Clock.NextDueMs != due && !pending.IsCompleted) await Task.Delay(1);
        h.Clock.AdvanceTo(due);
        await pending.WaitAsync(Soon);
    }

    /// <summary>Depois da 1ª espera, nada mais espera pela mesa presa, e as outras são atendidas sem o relógio andar.</summary>
    [Fact]
    public async Task A_stalled_table_costs_the_loop_one_wait_and_the_others_go_on()
    {
        await using var h = new MatchmakerHarness { HumansPlay = false };
        var a = await h.SeatAsync("a", 400);
        var b = (await h.JoinAsync(h.User("b"), 2_000, "mid")).Seat!;
        using var stall = await Stall.OfAsync(h.Table(a.TableId).Actor);
        await ExpireAsync(h, h.Matchmaker.LeaveAsync("a"));
        var now = h.Clock.NowMs;

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.LeaveAsync("a").WaitAsync(Soon)).ErrorCode);
            Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync("a", 100, Guid.NewGuid()).WaitAsync(Soon)).ErrorCode);
        }
        Assert.True((await h.Matchmaker.RebuyAsync("b", 100, Guid.NewGuid()).WaitAsync(Soon)).Ok);
        var c = await h.Matchmaker.JoinAsync(new JoinRequest(h.User("c"), "rookie", 400)).WaitAsync(Soon);
        Assert.Equal(JoinStatus.Seated, c.Status);
        Assert.NotEqual(a.TableId, c.Seat!.TableId); // a presa está fora do matchmaking
        Assert.True((await h.Matchmaker.LeaveAsync("b").WaitAsync(Soon)).Ok);
        Assert.Equal((now, 1L), (h.Clock.NowMs, h.Matchmaker.TableTimeouts));

        stall.Release();
        await h.SettleAsync();
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync(b.UserId));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
    }

    /// <summary>O preenchimento com bots que venceu com a mesa presa acontece quando ela volta (nenhum evento dela o chamaria).</summary>
    [Fact]
    public async Task Bot_fill_skipped_while_stalled_happens_when_the_table_is_back()
    {
        await using var h = new MatchmakerHarness { HumansPlay = false };
        var a = await h.SeatAsync("a", 400);
        var stall = await Stall.OfAsync(h.Table(a.TableId).Actor);
        await ExpireAsync(h, h.Matchmaker.LeaveAsync("a"));
        h.Clock.AdvanceTo(MatchmakerHarness.StartMs + Matchmaker.BotFillDelayMs);
        await h.Matchmaker.SyncAsync().WaitAsync(Soon);
        Assert.Equal(0, h.Table(a.TableId).Bots);

        stall.Release();
        await h.SettleAsync();
        Assert.Equal(3, h.Table(a.TableId).Bots);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>Drain nunca é cancelado: as outras mesas esvaziam já, e a presa esvazia quando volta.</summary>
    [Fact]
    public async Task Drain_waits_once_for_a_stalled_table_and_it_still_empties_later()
    {
        await using var h = new MatchmakerHarness { HumansPlay = false };
        var a = await h.SeatAsync("a", 400);
        await h.JoinAsync(h.User("b"), 2_000, "mid");
        var stall = await Stall.OfAsync(h.Table(a.TableId).Actor);
        var drain = h.Matchmaker.DrainAsync();
        while (!h.Sink.Updates.Any(u => u.TableId != a.TableId && u.Events.Any(e => e is PlayerRemoved))) await Task.Delay(1); // a sã já saiu
        await ExpireAsync(h, drain);
        await h.Matchmaker.SyncAsync().WaitAsync(Soon);
        Assert.False(h.Registry.TryGetSeat("b", out _));
        Assert.True(h.Registry.TryGetSeat("a", out _));

        stall.Release();
        await h.SettleAsync();
        Assert.Empty(h.Registry.Tables);
        Assert.Equal(h.Granted, h.Wallet.TotalUserBalance);
    }

    [Fact]
    public async Task Claim_has_exactly_one_winner()
    {
        for (var i = 0; i < 2_000; i++)
        {
            var claim = new TableClaim();
            var wins = await Task.WhenAll(Task.Run(claim.TryTake), Task.Run(claim.TryCancel));
            Assert.Single(wins, w => w);
            Assert.Equal(wins[1], claim.IsCancelled);
            Assert.False(claim.TryTake() || claim.TryCancel());
        }
    }
}

/// <summary>Os mesmos cenários com carteira, escrow e ledger no PostgreSQL.</summary>
[Collection("pg")]
public sealed class PgStalledTableTests(PgContainerFixture pg) : StalledTableScenarios
{
    private protected override async Task<PgDatabase?> DatabaseAsync() => await pg.CreateAsync();
}

/// <summary>Carteira com ganchos antes do débito (para travar a mesa entre a pré-checagem e o comando) e estorno que falha.</summary>
internal sealed class HookWallet(IWalletService inner) : IWalletService
{
    private readonly List<long> _buyIns = [];

    public Func<BuyInRequest, Task>? BeforeBuyIn { get; set; }
    public Func<TopUpRequest, Task>? BeforeTopUp { get; set; }
    public int RevertThrows { get; set; }
    public int TopUps { get; private set; }
    public int Reverts { get; private set; }

    public int BuyIns(long amount)
    {
        lock (_buyIns) return _buyIns.Count(b => b == amount);
    }

    public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        if (BeforeBuyIn is { } hook) await hook(request);
        lock (_buyIns) _buyIns.Add(request.Amount);
        return await inner.BuyInAsync(request, ct);
    }

    public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        if (BeforeTopUp is { } hook) await hook(request);
        TopUps++;
        return await inner.TopUpAsync(request, ct);
    }

    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
    {
        Reverts++;
        return RevertThrows-- > 0 ? throw new TimeoutException("carteira sem resposta (teste)") : inner.RevertTopUpAsync(original, refusalCode, ct);
    }

    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
}
