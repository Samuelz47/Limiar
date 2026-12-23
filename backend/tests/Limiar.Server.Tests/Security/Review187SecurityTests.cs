using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #187 (P-402 e P-362), <c>docs/reviews/m4-185-187-security-review.md</c> (D-150): escrows de processos
/// mortos que aparecem a qualquer momento, no meio de entradas, saídas, recompras e buy-ins sem resposta.
/// </summary>
public abstract class Review187Scenarios
{
    private protected abstract Task<PgDatabase?> DatabaseAsync();

    /// <summary>
    /// 50 passos com 4 jogadores e os bots. Commits de mesas mortas aparecem em momentos sorteados, às vezes junto com o pedido do
    /// próprio jogador e às vezes com uma mão gravada entre dois deles; buy-ins deste processo se perdem e chegam depois, e cash-outs ficam sem resposta e vão para a quarentena. Sempre:
    /// cada escrow órfão é pago uma vez, a devolução só alcança mesa morta, fichas conservadas, nenhum 4404.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SEC_R187_orphans_landing_at_any_time_are_paid_once_and_live_tables_are_never_touched(int seed)
    {
        await using var db = await DatabaseAsync();
        var random = new Random(seed);
        LostReplyWallet late = null!;
        var blocked = 0;
        await using var h = new MatchmakerHarness((ulong)seed, pg: db, wrapWallet: w => late = new LostReplyWallet(w, seed));
        IWalletService dead = db is null ? h.Wallet : db.Wallet;
        IEscrowStore escrow = db is null ? h.Escrow : db.Escrow;
        var users = Enumerable.Range(0, 4).Select(_ => h.User(Guid.NewGuid().ToString())).ToArray();
        var orphans = 0;

        async Task LandOrphansAsync(int step)
        {
            var pair = users.OrderBy(_ => random.Next()).Take(2).ToArray();
            var table = $"morta{step}";
            var ok = new bool[2];
            for (var i = 0; i < 2; i++)
                ok[i] = (await dead.BuyInAsync(new BuyInRequest(table, i, "rookie", EscrowOwner.User(pair[i].UserId), 500, $"buyin:{table}:{i}:x"))).Ok;
            orphans += ok.Count(o => o);
        }

        for (var step = 0; step < 50; step++)
        {
            var user = users[random.Next(users.Length)];
            if (random.Next(4) == 0)
            {
                // Mesa morta com uma mão gravada: 200 fichas de um assento para o outro.
                var free = new List<MatchmakingPlayer>();
                foreach (var u in users) if (await escrow.FindByUserAsync(u.UserId) is null && !h.Registry.TryGetSeat(u.UserId, out _)) free.Add(u);
                if (free.Count >= 2)
                {
                    var table = $"mao{step}";
                    var ok = true;
                    for (var i = 0; i < 2; i++)
                        if ((await dead.BuyInAsync(new BuyInRequest(table, i, "rookie", EscrowOwner.User(free[i].UserId), 500, $"buyin:{table}:{i}:x"))).Ok) orphans++;
                        else ok = false;
                    if (ok) await escrow.PersistHandAsync(table, 3, [new(0, 700), new(1, 300)]);
                }
            }
            var landing = random.Next(3) == 0 ? LandOrphansAsync(step) : Task.CompletedTask; // junto com o pedido
            try
            {
                if (!h.Registry.TryGetSeat(user.UserId, out _))
                {
                    // Escrow do jogador preso numa mesa deste processo (quarentena): é o que a devolução não pode alcançar.
                    foreach (var u in users)
                        if (!h.Registry.TryGetSeat(u.UserId, out _) && await escrow.FindByUserAsync(u.UserId) is { } held && IsLive(held.TableId))
                        {
                            (user, blocked) = (u, blocked + 1);
                            break;
                        }
                    await h.Matchmaker.JoinAsync(new JoinRequest(user, "rookie", 400));
                }
                else if (random.Next(3) == 0) await h.Matchmaker.LeaveAsync(user.UserId);
                else await h.Matchmaker.RebuyAsync(user.UserId, 10 + step, Guid.NewGuid());
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { } // carteira sem resposta: erro genérico do hub
            await landing;
            if (random.Next(2) == 0) await late.LandAsync(random.Next(1, 3));
            await h.SettleAsync();
            if (random.Next(2) == 0) await h.AdvanceAsync(random.Next(1, 12_000));
        }

        await late.LandAsync(int.MaxValue);
        late.Off = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0 && h.Matchmaker.RetainedSeats == 0);
        foreach (var u in users) // quem ainda tem escrow órfão entra e o recebe
        {
            await h.Matchmaker.CancelAsync(u.UserId);
            if (h.Registry.TryGetSeat(u.UserId, out _)) continue;
            var r = await h.JoinAsync(u, 400);
            Assert.True(r.Ok, $"{r.ErrorCode}");
            await h.Matchmaker.CancelAsync(u.UserId);
        }
        foreach (var u in users)
            if (h.Registry.TryGetSeat(u.UserId, out _)) await h.Matchmaker.LeaveAsync(u.UserId);
        await h.AdvanceUntilAsync(() => h.Registry.Tables.Count == 0);

        // Quem ficou na fila não passou pelo buy-in: o escrow órfão dele ainda está lá, inteiro.
        var left = await escrow.ListAsync();
        Assert.All(left, e => Assert.False(IsLive(e.TableId)));
        Assert.All(late.CrashRefunds, r => Assert.False(IsLive(r.TableId), $"devolveu o escrow da mesa viva {r.TableId}"));
        Assert.Equal(orphans, late.CrashRefunds.Select(r => r.IdempotencyKey).Distinct().Count() + left.Count);
        Assert.True(orphans > 0 && blocked > 0, $"o sorteio não exercitou nada ({orphans} órfãos, {blocked} pedidos com escrow em quarentena)");
        if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
        else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal((0L, 0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.ConservationViolations, h.Matchmaker.SuspendedTables));
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("ALERTA", StringComparison.Ordinal));

        static bool IsLive(string table) => !table.StartsWith("morta", StringComparison.Ordinal) && !table.StartsWith("mao", StringComparison.Ordinal);
    }

    /// <summary>
    /// SEC-R187-01, corrigido (P-418): o escrow muda entre a leitura e a trava, e o que volta é o stack lido sob a trava, já no
    /// primeiro pedido. A mais (recompra): tudo volta e nada é alertado. A menos (fim de mão que grava 100 a menos do que entrou
    /// na mesa): paga o que há, e as 100 que o escrow não tem saem no 4404.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    public async Task SEC_R187_01_escrow_changed_between_the_read_and_the_lock_never_creates_chips(int change)
    {
        await using var db = await DatabaseAsync();
        FaultyCashOutWallet wallet = null!;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => wallet = new FaultyCashOutWallet(w)) { HumansPlay = false };
        IEscrowStore escrow = db is null ? h.Escrow : db.Escrow;
        var a = h.User(Guid.NewGuid().ToString(), balance: 10_000);
        Assert.True((await wallet.BuyInAsync(new BuyInRequest("morta", 0, "rookie", EscrowOwner.User(a.UserId), 600, "buyin:morta:0:x"))).Ok);
        wallet.OnCashOut = async (r, inner) =>
        {
            wallet.OnCashOut = null;
            if (change > 0) Assert.True((await wallet.TopUpAsync(new TopUpRequest("morta", 0, change, "rebuy:tarde"))).Ok);
            else Assert.Equal(1, await escrow.PersistHandAsync("morta", 1, [new(0, 600 + change)]));
            return await inner(r);
        };

        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(a, 400)).Status);
        var lost = change > 0 ? 0 : 100;
        Assert.Equal(10_000 - lost - 400, await wallet.GetBalanceAsync(a.UserId));
        Assert.Equal(lost > 0 ? 1 : 0, h.Log.Entries.Count(e => e.Message.Contains("ALERTA", StringComparison.Ordinal)));
        Assert.Equal(lost > 0 ? 1 : 0, h.Log.Entries.Count(e => e.Message.Contains("mesa morta: 100 fichas para ajuste manual", StringComparison.Ordinal)));
        var (granted, chips) = db is null ? (h.Granted, h.ChipsInSystem) : (await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal(granted - lost, chips);
    }
}

/// <summary>Com a carteira em memória.</summary>
public sealed class Review187SecurityTests : Review187Scenarios
{
    private protected override Task<PgDatabase?> DatabaseAsync() => Task.FromResult<PgDatabase?>(null);
}

/// <summary>Os mesmos cenários no PostgreSQL, mais os que dependem das travas e do COMMIT dele.</summary>
[Collection("pg")]
public sealed class PgReview187SecurityTests(PgContainerFixture pg) : Review187Scenarios
{
    private const int Gate = 187;

    private protected override async Task<PgDatabase?> DatabaseAsync() => await pg.CreateAsync();

    /// <summary>Prende no servidor o COMMIT de quem mexe (<paramref name="on"/>) num escrow que casa com <paramref name="when"/>.</summary>
    private static async Task<NpgsqlConnection> HoldCommitsAsync(PgDatabase db, string on, string when)
    {
        await db.ExecAsync($"""
            CREATE FUNCTION r187_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              LOOP
                BEGIN
                  PERFORM pg_advisory_xact_lock_shared({Gate}, 1);
                  RETURN NULL;
                EXCEPTION WHEN query_canceled THEN NULL;
                END;
              END LOOP;
            END $$;
            CREATE CONSTRAINT TRIGGER r187_gate AFTER {on} ON table_escrow DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW WHEN ({when}) EXECUTE FUNCTION r187_gate();
            """);
        var c = await db.DataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand($"SELECT pg_advisory_lock({Gate}, 1)", c);
        await cmd.ExecuteNonQueryAsync();
        return c;
    }

    private static async Task ReleaseAsync(NpgsqlConnection gate)
    {
        await using var cmd = new NpgsqlCommand($"SELECT pg_advisory_unlock({Gate}, 1)", gate);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task WaitForLocksAsync(PgDatabase db, int waiting)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (await db.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < waiting)
        {
            Assert.True(DateTime.UtcNow < limit, "ninguém esperou a trava em 20 s");
            await Task.Delay(5);
        }
    }

    /// <summary>
    /// SEC-R187-02, corrigido (P-418): o COMMIT do fim de mão sai durante o crash recovery. Ele relê as linhas e devolve os stacks
    /// da mão gravada no próprio boot, sem 4404. Antes pulava as duas e alertava o ledger inteiro da mesa (1.200), que voltaria
    /// de novo no pedido de cada jogador.
    /// </summary>
    [Fact]
    public async Task SEC_R187_02_hand_commit_landing_during_the_recovery_is_paid_at_the_boot_without_an_alert()
    {
        await using var db = await pg.CreateAsync();
        await using var h = new MatchmakerHarness(pg: db) { HumansPlay = false };
        var users = new[] { h.User(Guid.NewGuid().ToString(), balance: 1_000), h.User(Guid.NewGuid().ToString(), balance: 1_000) };
        for (var i = 0; i < 2; i++)
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("morta", i, "rookie", EscrowOwner.User(users[i].UserId), 600, $"buyin:morta:{i}:x"))).Ok);
        await using var gate = await HoldCommitsAsync(db, "UPDATE", "true");
        var hand = db.Escrow.PersistHandAsync("morta", 1, [new(0, 900), new(1, 300)]).AsTask();
        await WaitForLocksAsync(db, 1);

        var log = new ListLogger<EscrowRecoveryService>();
        var boot = new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log).StartingAsync(default);
        await WaitForLocksAsync(db, 2);
        await ReleaseAsync(gate);
        await Task.WhenAll(hand, boot);

        Assert.DoesNotContain(log.Entries, e => e.Message.Contains("ALERTA", StringComparison.Ordinal));
        Assert.Empty(await db.Escrow.ListAsync());
        Assert.Equal((1_300L, 700L), (await db.Wallet.GetBalanceAsync(users[0].UserId), await db.Wallet.GetBalanceAsync(users[1].UserId)));
        foreach (var u in users) Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(u, 400)).Status);
        Assert.Equal(new TableLedgerAudit(0, 0), await db.Wallet.AuditTableAsync("morta")); // não faltava nada
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// O COMMIT da api que caiu ainda está em voo <b>durante</b> o pedido, com a carteira do jogador travada por ele. O buy-in novo
    /// esgota as tentativas e vai para a quarentena; quando o commit antigo sai, o estorno não paga o escrow da mesa morta, e o
    /// pedido seguinte o devolve uma vez.
    /// </summary>
    [Fact]
    public async Task SEC_R187_dead_commit_still_in_flight_during_the_join_is_paid_once()
    {
        await using var db = await pg.CreateAsync();
        await using var gate = await HoldCommitsAsync(db, "INSERT", "NEW.table_id = 'morta'");
        var fast = new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(400));
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: _ => new PgWalletService(fast)) { HumansPlay = false };
        var a = h.User(Guid.NewGuid().ToString(), balance: 10_000);
        await Assert.ThrowsAnyAsync<Exception>(() => new PgWalletService(fast).BuyInAsync(
            new BuyInRequest("morta", 0, "rookie", EscrowOwner.User(a.UserId), 600, "buyin:morta:0:x")).AsTask());

        await Assert.ThrowsAnyAsync<Exception>(() => h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 400)));
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        await ReleaseAsync(gate);
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 120_000);
        Assert.Equal(("morta", 600L), ((await db.Escrow.FindByUserAsync(a.UserId))!.TableId, (await db.Escrow.FindByUserAsync(a.UserId))!.Stack));

        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(a, 400)).Status);
        Assert.Equal(9_600, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM chip_ledger WHERE idempotency_key LIKE 'crash:%'"));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>A mesma chave paga ao mesmo tempo por outro caminho (o crash recovery de um boot): um pagamento só.</summary>
    [Fact]
    public async Task SEC_R187_refund_racing_the_same_crash_key_pays_once()
    {
        await using var db = await pg.CreateAsync();
        await using var h = new MatchmakerHarness(pg: db) { HumansPlay = false };
        for (var i = 0; i < 12; i++)
        {
            var a = h.User(Guid.NewGuid().ToString(), balance: 1_000);
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("morta", 0, "rookie", EscrowOwner.User(a.UserId), 600, $"buyin:morta:0:{i}"))).Ok);
            var other = Task.Run(() => db.Wallet.CashOutAsync(new CashOutRequest("morta", 0, 600, $"crash:morta:0:0:{a.UserId}")).AsTask());
            var join = Task.Run(() => h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 1_000))); // só com o escrow devolvido
            await Task.WhenAll(other, join);
            await h.SettleAsync();
            if (!(await join).Ok) Assert.True((await h.JoinAsync(a, 1_000)).Ok);
            Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{a.UserId}' AND idempotency_key LIKE 'crash:%'"));
            Assert.Equal(0, await db.Wallet.GetBalanceAsync(a.UserId));
        }
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }
}

/// <summary>
/// Perde respostas como o PostgreSQL pode perder. Um em cada 3 buy-ins fica sem resposta 1 a 3 vezes, e a tentativa perdida chega
/// depois (<see cref="LandAsync"/>), a menos que outra com a mesma chave já tenha sido <b>recusada</b>: essa respondeu com a trava da
/// chave na mão, então nenhum COMMIT anterior da chave ainda estava em voo. Dois em cada 3 cash-outs e estornos falham 4 vezes (as
/// 3 do laço e a 1ª da quarentena).
/// </summary>
internal sealed class LostReplyWallet(IWalletService inner, int seed) : IWalletService
{
    private readonly Lock _gate = new();
    private readonly Random _random = new(seed * 104729);
    private readonly List<BuyInRequest> _late = [];
    private readonly Dictionary<string, int> _cashOutFailures = [];
    private int _losing;

    public bool Off { get; set; }

    /// <summary>Devoluções de escrow órfão pedidas pelo Matchmaker.</summary>
    public ConcurrentQueue<CashOutRequest> CrashRefunds { get; } = new();

    public async Task LandAsync(int count)
    {
        List<BuyInRequest> now;
        lock (_gate)
        {
            now = [.. _late.OrderBy(_ => _random.Next()).Take(count)];
            foreach (var r in now) _late.Remove(r);
        }
        await Task.WhenAll(now.Select(r => Task.Run(async () => await inner.BuyInAsync(r))));
    }

    public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!Off && _losing == 0 && _random.Next(3) == 0) _losing = _random.Next(1, 4);
            if (!Off && _losing > 0)
            {
                _losing--;
                _late.Add(request);
                throw new TimeoutException("buy-in sem resposta (teste)");
            }
        }
        var result = await inner.BuyInAsync(request, ct);
        if (result is { Ok: false, Replayed: false })
            lock (_gate) _late.RemoveAll(r => r.IdempotencyKey == request.IdempotencyKey);
        return result;
    }

    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
    {
        if (request.IdempotencyKey.StartsWith("crash:", StringComparison.Ordinal)) CrashRefunds.Enqueue(request);
        else
            lock (_gate)
            {
                var left = _cashOutFailures.TryGetValue(request.IdempotencyKey, out var n) ? n : _random.Next(3) == 0 ? 0 : 4;
                _cashOutFailures[request.IdempotencyKey] = Math.Max(0, left - 1);
                if (!Off && left > 0) throw new TimeoutException("cash-out sem resposta (teste)");
            }
        return inner.CashOutAsync(request, ct);
    }

    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
        inner.RevertTopUpAsync(original, refusalCode, ct);
    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
}
