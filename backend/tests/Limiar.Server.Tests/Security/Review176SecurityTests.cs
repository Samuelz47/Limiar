using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #176 (P-03 e P-08), <c>docs/reviews/m4-174-176-security-review.md</c> (D-139): desistência do Matchmaker misturada, por sorteio, com carteira que falha
/// antes ou depois do commit e com repetição do mesmo <c>commandId</c>.
/// </summary>
public abstract class Review176Scenarios
{
    private protected abstract Task<PgDatabase?> DatabaseAsync();

    /// <summary>
    /// 60 pedidos sorteados (entrar, sair, recomprar, repetir uma recompra) de 5 jogadores. Em 2 de cada 3 uma mesa trava, antes
    /// do pedido ou no meio dele (dentro da chamada à carteira), e volta antes do prazo, no mesmo instante dele ou depois. Uma em
    /// 5 chamadas à carteira falha 1 a 3 vezes, antes ou depois do commit. Sempre: fichas conservadas, mesa = ledger, e cada
    /// recompra aplicada no máximo uma vez, exatamente quando alguma resposta dela foi "ok". Como os prazos do sorteio dependem
    /// do tempo real, ele pode não aceitar recompra nenhuma (P-447): no fim, sem falhas nem travas, uma recompra repetida com
    /// o mesmo <c>commandId</c> garante que a conferência de recompra única não passa vazia.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SEC_R176_random_stalls_and_wallet_failures_conserve_chips_and_apply_each_rebuy_once(int seed)
    {
        await using var db = await DatabaseAsync();
        var random = new Random(seed);
        ChaosWallet wallet = null!;
        await using var h = new MatchmakerHarness((ulong)seed, pg: db, wrapWallet: w => wallet = new ChaosWallet(w, seed));
        var users = Enumerable.Range(0, 5).Select(_ => h.User(Guid.NewGuid().ToString())).ToArray();
        var rebuys = new List<(string User, long Amount, Guid Id, List<bool> Answers)>();

        for (var step = 0; step < 60; step++)
        {
            var user = users[random.Next(users.Length)];
            StalledTableScenarios.Stall? stall = null;
            var release = random.Next(3); // 0: antes do prazo, 1: junto com ele, 2: depois
            var over = false;
            var gate = new SemaphoreSlim(1); // a carteira também é chamada fora do pedido (cash-out de quem saiu)
            async Task StallAsync()
            {
                await gate.WaitAsync();
                try { if (stall is null && !over) await StallCoreAsync(); }
                finally { gate.Release(); }
            }
            async Task StallCoreAsync()
            {
                var table = h.Registry.TryGetSeat(user.UserId, out var at) ? at.TableId : h.Registry.Tables.LastOrDefault()?.TableId;
                if (table is not null && h.Registry.TryGetTable(table, out var t)) stall = await StalledTableScenarios.Stall.OfAsync(t.Actor);
            }
            switch (random.Next(3))
            {
                case 0: await StallAsync(); break;
                case 1: wallet.OnCall = StallAsync; break;
            }

            Task op;
            var seated = h.Registry.TryGetSeat(user.UserId, out _);
            var kind = random.Next(10);
            if (!seated) op = h.Matchmaker.JoinAsync(new JoinRequest(user, "rookie", 400));
            else if (kind < 2) op = h.Matchmaker.LeaveAsync(user.UserId);
            else
            {
                var again = kind < 5 ? rebuys.FindIndex(r => r.User == user.UserId) : -1;
                if (again < 0)
                {
                    again = rebuys.Count;
                    rebuys.Add((user.UserId, 1 + again, Guid.NewGuid(), []));
                }
                op = RebuyAsync(rebuys[again]);
            }

            for (var spins = 0; !op.IsCompleted; spins++)
            {
                await Task.WhenAny(op, Task.Delay(10));
                if (op.IsCompleted || stall is null || spins < 3) continue;
                var due = h.Clock.NowMs + 2_000;
                if (release == 0) stall.Release();
                else if (release == 1) await Task.WhenAll(Task.Run(stall.Release), Task.Run(() => h.Clock.AdvanceTo(due)));
                else h.Clock.AdvanceTo(due);
                Assert.True(spins < 1_500, $"passo {step}: o pedido não terminou");
            }
            try { await op; }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { } // carteira fora do ar: erro genérico do hub
            wallet.OnCall = null;
            await gate.WaitAsync();
            over = true;
            stall?.Release();
            gate.Release();
            await h.SettleAsync();
            if (random.Next(4) == 0) await h.AdvanceAsync(random.Next(1, 20_000));
        }

        wallet.Off = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0 && h.Matchmaker.RetainedSeats == 0);
        foreach (var u in users) await h.Matchmaker.CancelAsync(u.UserId); // quem espera a troca de um bot sentaria depois
        foreach (var u in users)
            if (h.Registry.TryGetSeat(u.UserId, out _)) await h.Matchmaker.LeaveAsync(u.UserId);
        await h.AdvanceUntilAsync(() => h.Registry.Tables.Count == 0);

        // P-447: mesa nova, sem mão em curso (um humano só), carteira sem falhas: a recompra e a repetição dela respondem "ok",
        // com um débito só no ledger.
        var last = (User: users[0].UserId, Amount: 1L + rebuys.Count, Id: Guid.NewGuid(), Answers: new List<bool>());
        rebuys.Add(last);
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(users[0], 400)).Status);
        for (var i = 0; i < 2; i++)
        {
            await RebuyAsync(last);
            await h.SettleAsync();
        }
        Assert.Equal([true, true], last.Answers);
        var key = Matchmaker.RebuyKey(last.User, last.Id);
        var ledger = db is null ? h.Wallet.Ledger : await db.TableLedgerAsync();
        Assert.Equal(-last.Amount, Assert.Single(ledger, l => l.IdempotencyKey == key || l.IdempotencyKey == "revert:" + key).Delta);
        Assert.True((await h.Matchmaker.LeaveAsync(last.User)).Ok);
        await h.AdvanceUntilAsync(() => h.Registry.Tables.Count == 0);

        if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
        else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal((0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.ConservationViolations));
        Assert.True(h.Matchmaker.TableTimeouts > 0 && wallet.Failures > 0, "o sorteio não exercitou nada");
        var applied = h.Sink.Updates.SelectMany(u => u.Events).OfType<PlayerRebought>().ToList();
        Assert.All(rebuys, r => Assert.Equal(r.Answers.Contains(true) ? 1 : 0, applied.Count(e => e.Amount == r.Amount)));

        async Task RebuyAsync((string User, long Amount, Guid Id, List<bool> Answers) r) =>
            r.Answers.Add((await h.Matchmaker.RebuyAsync(r.User, r.Amount, r.Id)).Ok);
    }

    /// <summary>
    /// Entrada abandonada depois do débito, com a carteira sem responder ao estorno: o assento vai para a quarentena, a mesa volta
    /// e não senta ninguém, e o buy-in volta uma vez só quando a carteira responde.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SEC_R176_abandoned_sit_with_the_refund_unanswered_is_paid_back_once(bool committed)
    {
        await using var db = await DatabaseAsync();
        ChaosWallet wallet = null!;
        await using var h = new MatchmakerHarness(5, pg: db, wrapWallet: w => wallet = new ChaosWallet(w, 0) { Off = true }) { HumansPlay = false };
        var a = await h.SeatAsync(Guid.NewGuid().ToString(), 400);
        var b = h.User(Guid.NewGuid().ToString());
        using var stall = await StalledTableScenarios.Stall.OfAsync(h.Table(a.TableId).Actor);
        wallet.FailCashOuts(3, committed);

        var op = h.Matchmaker.JoinAsync(new JoinRequest(b, "rookie", 500));
        while (!op.IsCompleted)
        {
            await Task.WhenAny(op, Task.Delay(20));
            if (!op.IsCompleted && h.Clock.NextDueMs == h.Clock.NowMs + 2_000) h.Clock.AdvanceTo(h.Clock.NowMs + 2_000);
        }
        Assert.Equal(ErrorCodes.ServerDraining, (await op).ErrorCode);
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);

        stall.Release();
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        Assert.Equal(MatchmakerHarness.Balance, await wallet.GetBalanceAsync(b.UserId));
        Assert.DoesNotContain(h.Sink.Updates.SelectMany(u => u.Events).OfType<PlayerSeated>(), e => !e.IsBot && e.Seat != a.Seat);
        if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
        else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }
}

/// <summary>Com a carteira em memória, mais o que não depende da carteira.</summary>
public sealed class Review176SecurityTests : Review176Scenarios
{
    private protected override Task<PgDatabase?> DatabaseAsync() => Task.FromResult<PgDatabase?>(null);

    /// <summary>
    /// P-362: a mesa já pegou o comando e trava <b>enquanto o aplica</b>. O prazo vence, mas o Matchmaker não pode desistir (o
    /// estorno criaria fichas): espera a resposta, sem estornar. O preço, aceito, é o laço parado para as outras mesas.
    /// </summary>
    [Fact]
    public async Task SEC_R176_a_table_stuck_while_applying_is_waited_for_and_never_refunded()
    {
        BlockingSink sink = null!;
        await using var h = new MatchmakerHarness(historySink: (inner, _) => sink = new BlockingSink(inner)) { HumansPlay = false };
        var a = await h.SeatAsync("a", 400);
        sink.Arm();
        var rebuy = h.Matchmaker.RebuyAsync("a", 100, Guid.NewGuid());
        await sink.Inside.WaitAsync(TimeSpan.FromSeconds(10)); // a mesa está publicando o PlayerRebought
        while (h.Clock.NextDueMs != h.Clock.NowMs + 2_000) await Task.Delay(1);
        h.Clock.AdvanceTo(h.Clock.NowMs + 2_000);
        var other = h.Matchmaker.JoinAsync(new JoinRequest(h.User("b"), "mid", 2_000));
        await Task.Delay(200);
        Assert.False(rebuy.IsCompleted || other.IsCompleted);

        sink.Release();
        Assert.True((await rebuy.WaitAsync(TimeSpan.FromSeconds(10))).Ok);
        Assert.Equal(JoinStatus.Seated, (await other.WaitAsync(TimeSpan.FromSeconds(10))).Status);
        await h.SettleAsync();
        Assert.Equal((500L, 0L), (h.StateOf(a.TableId).Seats[a.Seat]!.Stack, h.Matchmaker.TableTimeouts));
        Assert.Equal(500, (await h.Escrow.GetAsync(a.TableId, a.Seat))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>Prende a thread da mesa dentro da publicação do próximo <see cref="PlayerRebought"/>.</summary>
    private sealed class BlockingSink(ITableEventSink inner) : ITableEventSink
    {
        private readonly ManualResetEventSlim _gate = new(true);
        private readonly TaskCompletionSource _inside = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Inside => _inside.Task;
        public void Arm() => _gate.Reset();
        public void Release() => _gate.Set();

        public void Publish(TableUpdate update)
        {
            inner.Publish(update);
            if (!update.Events.Any(e => e is PlayerRebought)) return;
            _inside.TrySetResult();
            _gate.Wait(TimeSpan.FromSeconds(20));
        }
    }

    /// <summary>
    /// SEC-R176-01 (P-377), corrigido: o teto total da idempotência era um só para todos, e 167 contas a 5 comandos/s o enchiam e
    /// travavam os comandos novos de qualquer jogador. Com a reserva por usuário, nem 1.000 contas no máximo do próprio limite
    /// recusam quem joga a 1 comando/s, e o total continua com teto.
    /// </summary>
    [Theory]
    [InlineData(167, 5)]
    [InlineData(1_000, 10)]
    public async Task SEC_R176_01_accounts_within_their_limits_never_block_another_player(int accounts, int perSecond)
    {
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch.AddYears(56));
        var defaults = new LimiarHubOptions();
        var options = Options.Create(defaults);
        var cache = new CommandIdempotencyCache(time, options);
        var limits = new HubLimits(time, options);
        Task<CommandAck> Run() => Task.FromResult(new CommandAck(true, Guid.Empty));
        async Task<bool> SendAsync(string user) =>
            limits.Commands.TryAcquire(user).Allowed && (await cache.GetOrExecuteAsync(user, Guid.NewGuid(), Run)).Ok;

        int refused = 0, peak = 0;
        for (var second = 0; second < 180; second++)
        {
            for (var i = 0; i < accounts * perSecond; i++) await SendAsync($"conta{i % accounts}");
            if (!await SendAsync("vítima")) refused++;
            peak = Math.Max(peak, cache.Count);
            time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(0, refused);
        Assert.InRange(peak, defaults.IdempotencyMaxTotal, defaults.IdempotencyMaxTotal + defaults.IdempotencyReservedTotal);
    }
}

/// <summary>Os mesmos cenários com carteira, escrow e ledger no PostgreSQL.</summary>
[Collection("pg")]
public sealed class PgReview176SecurityTests(PgContainerFixture pg) : Review176Scenarios
{
    private protected override async Task<PgDatabase?> DatabaseAsync() => await pg.CreateAsync();
}

/// <summary>Carteira que falha por sorteio, antes ou depois do commit, 1 a 3 vezes seguidas.</summary>
internal sealed class ChaosWallet(IWalletService inner, int seed) : IWalletService
{
    private readonly Lock _gate = new();
    private readonly Random _random = new(seed * 7919);
    private int _failing, _cashOuts;
    private bool _committed;

    public bool Off { get; set; }
    public int Failures { get; private set; }
    public Func<Task>? OnCall { get; set; }

    public void FailCashOuts(int times, bool committed) => (_cashOuts, _committed) = (times, committed);

    private async ValueTask<WalletResult> CallAsync(Func<ValueTask<WalletResult>> op, bool cashOut = false)
    {
        if (OnCall is { } hook) await hook();
        bool fail, committed;
        lock (_gate)
        {
            if (cashOut && _cashOuts > 0) (_cashOuts, fail, committed) = (_cashOuts - 1, true, _committed);
            else
            {
                if (!Off && _failing == 0 && _random.Next(5) == 0) (_failing, _committed) = (_random.Next(1, 4), _random.Next(2) == 0);
                (fail, committed) = (!Off && _failing > 0, _committed);
                if (fail) _failing--;
            }
            if (fail) Failures++;
        }
        if (!fail) return await op();
        if (committed) await op();
        throw new TimeoutException("carteira sem resposta (teste)");
    }

    public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => CallAsync(() => inner.BuyInAsync(request, ct));
    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => CallAsync(() => inner.TopUpAsync(request, ct));
    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
        CallAsync(() => inner.RevertTopUpAsync(original, refusalCode, ct));
    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => CallAsync(() => inner.CashOutAsync(request, ct), cashOut: true);
    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
}
