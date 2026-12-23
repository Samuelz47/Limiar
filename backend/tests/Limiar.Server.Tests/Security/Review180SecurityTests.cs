using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #180 (P-137 e P-68), <c>docs/reviews/m4-175-179-180-security-review.md</c> (D-144): buy-ins cuja
/// resposta se perde e que só chegam à carteira mais tarde, sorteados no meio de entradas, saídas e recompras.
/// </summary>
public abstract class Review180Scenarios
{
    private protected abstract Task<PgDatabase?> DatabaseAsync();

    /// <summary>
    /// 50 passos com 4 jogadores e os bots. Um em cada 3 buy-ins se perde 1 a 3 vezes e chega depois, em ordem sorteada: junto com
    /// a tentativa seguinte, com o estorno na quarentena, ou muito depois de o assento ter outro dono. Sempre: fichas conservadas,
    /// ledger = escrow, nenhum escrow órfão, e cada pessoa sentada tem o próprio débito.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SEC_R180_buy_ins_landing_late_in_any_order_never_leave_an_orphan_escrow(int seed)
    {
        await using var db = await DatabaseAsync();
        var random = new Random(seed);
        LateBuyInWallet wallet = null!;
        await using var h = new MatchmakerHarness((ulong)seed, pg: db, wrapWallet: w => wallet = new LateBuyInWallet(w, seed));
        var users = Enumerable.Range(0, 4).Select(_ => h.User(Guid.NewGuid().ToString())).ToArray();

        for (var step = 0; step < 50; step++)
        {
            var user = users[random.Next(users.Length)];
            var late = random.Next(3) == 0 ? wallet.LandAsync(random.Next(1, 3)) : Task.CompletedTask; // junto com o pedido
            try
            {
                if (!h.Registry.TryGetSeat(user.UserId, out _)) await h.Matchmaker.JoinAsync(new JoinRequest(user, "rookie", 400));
                else if (random.Next(3) == 0) await h.Matchmaker.LeaveAsync(user.UserId);
                else await h.Matchmaker.RebuyAsync(user.UserId, 10 + step, Guid.NewGuid());
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { } // carteira sem resposta: erro genérico do hub
            await late;
            await h.SettleAsync();
            if (random.Next(2) == 0) await h.AdvanceAsync(random.Next(1, 12_000));
        }

        await wallet.LandAsync(int.MaxValue); // tudo o que ainda faltava chega agora
        wallet.Off = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0 && h.Matchmaker.RetainedSeats == 0);
        foreach (var u in users)
        {
            await h.Matchmaker.CancelAsync(u.UserId);
            var escrow = db is null ? await h.Escrow.FindByUserAsync(u.UserId) : await db.Escrow.FindByUserAsync(u.UserId);
            Assert.Equal(h.Registry.TryGetSeat(u.UserId, out var at) ? at.TableId : null, escrow?.TableId);
        }
        foreach (var u in users)
            if (h.Registry.TryGetSeat(u.UserId, out _)) await h.Matchmaker.LeaveAsync(u.UserId);
        await h.AdvanceUntilAsync(() => h.Registry.Tables.Count == 0);

        Assert.Empty(db is null ? await h.Escrow.ListAsync() : await db.Escrow.ListAsync());
        if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
        else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal((0L, 0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.ConservationViolations, h.Matchmaker.SuspendedTables));
        Assert.True(wallet.Refused > 0 && wallet.Exhausted > 0, $"o sorteio não exercitou nada ({wallet.Refused}, {wallet.Exhausted})");
    }

    /// <summary>
    /// A recusa gravada fica restrita ao buy-in dela: não lança, não muda a auditoria da mesa, não alcança quem sentou depois no
    /// mesmo assento (outra pessoa ou outro bot), e a mesma pessoa entra de novo com outra chave.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SEC_R180_recorded_refusal_never_touches_the_next_occupant_of_the_seat(bool bot)
    {
        await using var db = await DatabaseAsync();
        await using var h = new MatchmakerHarness(pg: db);
        var wallet = db is null ? (IWalletService)h.Wallet : db.Wallet;
        var (a, b) = (h.User(Guid.NewGuid().ToString()).UserId, h.User(Guid.NewGuid().ToString()).UserId);
        BuyInRequest Of(string user, string key) => new("r180", 0, "rookie", bot ? EscrowOwner.Bot : EscrowOwner.User(user), 600, key);
        var lost = Of(a, "buyin:r180:0:perdido");
        var revert = CashOutRequest.RevertOf(lost);

        for (var i = 0; i < 2; i++) Assert.Equal(ErrorCodes.NotSeated, (await wallet.CashOutAsync(revert)).Code);
        Assert.Equal(new TableLedgerAudit(0, 0), await wallet.AuditTableAsync("r180"));
        Assert.True((await wallet.BuyInAsync(Of(b, "buyin:r180:0:novo"))).Ok);

        Assert.Equal(ErrorCodes.NotSeated, (await wallet.CashOutAsync(revert)).Code);
        Assert.Equal((false, ErrorCodes.ServerDraining), ((await wallet.BuyInAsync(lost)).Ok, (await wallet.BuyInAsync(lost)).Code));
        Assert.Equal(new TableLedgerAudit(600, 600), await wallet.AuditTableAsync("r180"));

        Assert.True((await wallet.CashOutAsync(new CashOutRequest("r180", 0, 600, "cashout:r180:0:1"))).Ok);
        Assert.True((await wallet.BuyInAsync(Of(a, "buyin:r180:0:de-novo"))).Ok);
        Assert.Equal(new TableLedgerAudit(600, 600), await wallet.AuditTableAsync("r180"));
        if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
        else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// O débito existiu e já voltou por outra chave; outra pessoa senta no mesmo assento com o mesmo valor. O estorno antigo não
    /// pode pagar o escrow dela: só o dono distingue os dois.
    /// </summary>
    [Fact]
    public async Task SEC_R180_stale_revert_never_pays_the_same_amount_of_another_person_in_the_seat()
    {
        await using var db = await DatabaseAsync();
        await using var h = new MatchmakerHarness(pg: db);
        var wallet = db is null ? (IWalletService)h.Wallet : db.Wallet;
        var (a, b) = (h.User(Guid.NewGuid().ToString()).UserId, h.User(Guid.NewGuid().ToString()).UserId);
        var old = new BuyInRequest("r180", 0, "rookie", EscrowOwner.User(a), 600, "buyin:r180:0:a");
        Assert.True((await wallet.BuyInAsync(old)).Ok);
        Assert.True((await wallet.CashOutAsync(new CashOutRequest("r180", 0, 600, "cashout:r180:0:1"))).Ok);
        Assert.True((await wallet.BuyInAsync(old with { Owner = EscrowOwner.User(b), IdempotencyKey = "buyin:r180:0:b" })).Ok);

        Assert.Equal(ErrorCodes.NotSeated, (await wallet.CashOutAsync(CashOutRequest.RevertOf(old))).Code);
        Assert.Equal(new TableLedgerAudit(600, 600), await wallet.AuditTableAsync("r180"));
        Assert.Equal((MatchmakerHarness.Balance, MatchmakerHarness.Balance - 600), (await wallet.GetBalanceAsync(a), await wallet.GetBalanceAsync(b)));
    }
}

/// <summary>Com a carteira em memória.</summary>
public sealed class Review180SecurityTests : Review180Scenarios
{
    private protected override Task<PgDatabase?> DatabaseAsync() => Task.FromResult<PgDatabase?>(null);
}

/// <summary>Os mesmos cenários no PostgreSQL, mais os que dependem das travas e do COMMIT dele.</summary>
[Collection("pg")]
public sealed class PgReview180SecurityTests(PgContainerFixture pg) : Review180Scenarios
{
    private const int Gate = 180;

    private protected override async Task<PgDatabase?> DatabaseAsync() => await pg.CreateAsync();

    /// <summary>
    /// Prende no servidor o COMMIT de quem insere ou apaga (<paramref name="on"/>) um escrow que casa com <paramref name="when"/>.
    /// Descartar a conexão devolvida solta.
    /// </summary>
    private static async Task<NpgsqlConnection> HoldCommitsAsync(PgDatabase db, string on, string when)
    {
        await db.ExecAsync($"""
            CREATE FUNCTION r180_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              LOOP
                BEGIN
                  PERFORM pg_advisory_xact_lock_shared({Gate}, 1);
                  RETURN NULL;
                EXCEPTION WHEN query_canceled THEN NULL;
                END;
              END LOOP;
            END $$;
            CREATE CONSTRAINT TRIGGER r180_gate AFTER {on} ON table_escrow DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW WHEN ({when}) EXECUTE FUNCTION r180_gate();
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

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < limit, "condição não ocorreu em 20 s");
            await Task.Delay(5);
        }
    }

    private static Task<long> HeldAsync(PgDatabase db) => db.ScalarAsync($"""
        SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND classid = {Gate} AND objsubid = 2
          AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
        """);

    /// <summary>Operações que esperam outra transação numa linha (banca, carteira ou escrow).</summary>
    private static Task<long> WaitingForRowAsync(PgDatabase db) => db.ScalarAsync("""
        SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND wait_event IN ('transactionid', 'tuple')
        """);

    /// <summary>
    /// A exceção do buy-in na ordem das travas (conta antes do escrow) contra uma saída cujo DELETE do escrow ainda não tem
    /// commit, na mesma conta: a banca (dois bots no mesmo assento) ou a carteira (uma pessoa em duas mesas). Quem apagou o escrow
    /// já tem a conta, então o buy-in espera <b>nela</b>, sem segurar nada que a saída queira, e vê o escrow já apagado.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SEC_R180_buy_in_waits_for_an_uncommitted_cash_out_of_the_same_account_without_deadlock(bool bot, bool revert)
    {
        await using var db = await pg.CreateAsync();
        var owner = bot ? EscrowOwner.Bot : EscrowOwner.User(await db.NewUserAsync(10_000));
        var first = new BuyInRequest("r180a", 0, "rookie", owner, 600, "buyin:r180a:0:1");
        Assert.True((await db.Wallet.BuyInAsync(first)).Ok);
        await using var gate = await HoldCommitsAsync(db, "DELETE", "true");

        var leaving = db.Wallet.CashOutAsync(revert ? CashOutRequest.RevertOf(first) : new CashOutRequest("r180a", 0, 600, "cashout:r180a:0:1")).AsTask();
        await WaitForAsync(async () => await HeldAsync(db) == 1);
        var next = first with { TableId = bot ? "r180a" : "r180b", IdempotencyKey = "buyin:r180:0:2" };
        var entering = db.Wallet.BuyInAsync(next).AsTask();
        await WaitForAsync(async () => await WaitingForRowAsync(db) == 1);
        await ReleaseAsync(gate);

        Assert.True((await leaving).Ok);
        Assert.True((await entering).Ok);
        Assert.Equal((next.TableId, 600L), (Assert.Single(await db.Escrow.ListAsync()).TableId, (await db.Escrow.ListAsync())[0].Stack));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// Bot com o COMMIT do buy-in em voo, pelo Matchmaker: 3 tentativas esgotadas, quarentena, a banca presa pela transação em voo.
    /// Quando o commit sai, o estorno devolve à banca, o assento é preenchido de novo e a mesa joga.
    /// </summary>
    [Fact]
    public async Task SEC_R180_bot_buy_in_commit_in_flight_is_paid_back_and_the_table_fills_again()
    {
        await using var db = await pg.CreateAsync();
        var fast = new PgWalletService(new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(400)));
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: _ => fast);
        var a = await h.SeatAsync(Guid.NewGuid().ToString(), 600);
        await using var gate = await HoldCommitsAsync(db, "INSERT", "NEW.user_id IS NULL");

        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 1, maxMs: 11_000);
        Assert.Equal(1, await HeldAsync(db));
        h.Clock.AdvanceTo(h.Clock.NextDueMs!.Value);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats); // o estorno espera; não responde NOT_SEATED

        await ReleaseAsync(gate);
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0 && h.StateOf(a.TableId).Seats.Count(s => s is not null) >= 4, maxMs: 60_000);
        var audit = await db.Wallet.AuditTableAsync(a.TableId);
        Assert.Equal(audit.EscrowTotal, audit.LedgerNet);
        Assert.Equal(h.StateOf(a.TableId).Seats.Count(s => s is not null), (await db.Escrow.ListAsync()).Count);
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal((0L, 0L), (h.Matchmaker.LedgerViolations, h.Matchmaker.SuspendedTables));
    }

    /// <summary>
    /// O estorno exige o stack do buy-in. Se algum bug mexesse no escrow antes dele, as fichas não ficariam presas: gatilho 3 do
    /// 04 A7, com a mesa suspensa e o escrow inteiro devolvido ao dono.
    /// </summary>
    [Fact]
    public async Task SEC_R180_revert_with_a_different_stack_suspends_the_table_and_returns_the_whole_escrow()
    {
        await using var db = await pg.CreateAsync();
        var lose = 0;
        BuyInRequest? lost = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => new CommitThenThrowWallet(w, r => { lost = r; return lose-- > 0; })) { HumansPlay = false };
        await h.SeatAsync(Guid.NewGuid().ToString(), 1000);
        var a = h.User(Guid.NewGuid().ToString());
        lose = Matchmaker.WalletAttempts;
        await Assert.ThrowsAnyAsync<Exception>(() => h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 600)));
        Assert.True((await db.Wallet.TopUpAsync(new TopUpRequest(lost!.TableId, lost.Seat, 100, "rebuy:bug"))).Ok); // o "bug"

        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 60_000);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Null(await db.Escrow.FindByUserAsync(a.UserId));
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(a, 600)).Status);
    }

    /// <summary>
    /// SEC-R180-01 (P-402), corrigido: a api cai com o COMMIT do buy-in em voo e o próximo boot faz o crash recovery antes de ele
    /// aparecer. O escrow fica órfão, e o pedido seguinte do jogador o devolve e senta, sem outro reinício. O boot seguinte não
    /// paga de novo.
    /// </summary>
    [Fact]
    public async Task SEC_R180_01_buy_in_commit_landing_after_the_crash_recovery_is_returned_on_the_next_join()
    {
        await using var db = await pg.CreateAsync();
        await using var h = new MatchmakerHarness(pg: db) { HumansPlay = false }; // o processo novo
        var a = h.User(Guid.NewGuid().ToString(), balance: 10_000);
        await using var gate = await HoldCommitsAsync(db, "INSERT", "NEW.table_id = 'r180z'");
        var old = new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(400)); // a api que caiu
        await Assert.ThrowsAnyAsync<Exception>(() => new PgWalletService(old).BuyInAsync(
            new BuyInRequest("r180z", 0, "rookie", EscrowOwner.User(a.UserId), 600, "buyin:r180z:0:1")).AsTask());
        Assert.Equal(1, await HeldAsync(db));

        Assert.Equal(0, (await db.Ledger.RecoverEscrowAsync()).Refunded);
        await ReleaseAsync(gate);
        await WaitForAsync(async () => await db.Escrow.FindByUserAsync(a.UserId) is not null);

        await AssertReturnedOnceAsync(db, h, a, "r180z", 10_000);
    }

    /// <summary>
    /// A mesma situação por outro caminho: o COMMIT em voo na queda é o do <b>fim de mão</b>. O crash recovery espera a linha, vê
    /// outro <c>hand_number</c>, a relê e devolve o stack da mão gravada (P-418). Antes a pulava, e o escrow ficava órfão.
    /// </summary>
    [Fact]
    public async Task SEC_R180_01_hand_commit_landing_during_the_crash_recovery_is_returned_by_it()
    {
        await using var db = await pg.CreateAsync();
        await using var h = new MatchmakerHarness(pg: db) { HumansPlay = false };
        var (a, b) = (h.User(Guid.NewGuid().ToString(), balance: 10_000), h.User(Guid.NewGuid().ToString(), balance: 10_000));
        foreach (var (user, seat) in new[] { (a, 0), (b, 1) })
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("r180z", seat, "rookie", EscrowOwner.User(user.UserId), 600, $"buyin:r180z:{seat}:1"))).Ok);
        await using var gate = await HoldCommitsAsync(db, "UPDATE", "true");
        var hand = db.Escrow.PersistHandAsync("r180z", 1, [new(0, 900), new(1, 300)]).AsTask();
        await WaitForAsync(async () => await HeldAsync(db) == 1);

        var recovery = db.Ledger.RecoverEscrowAsync();
        await WaitForAsync(async () => await WaitingForRowAsync(db) == 1);
        await ReleaseAsync(gate);
        await hand;
        var report = await recovery;
        Assert.Equal((2, 0), (report.Refunded, report.Skipped));

        await AssertReturnedOnceAsync(db, h, a, "r180z", 10_300);
        await AssertReturnedOnceAsync(db, h, b, "r180z", 9_700);
    }

    /// <summary>O pedido senta o jogador com o escrow órfão devolvido; nada resta para o crash recovery pagar da mesa morta.</summary>
    private static async Task AssertReturnedOnceAsync(PgDatabase db, MatchmakerHarness h, MatchmakingPlayer player, string deadTable, long balance)
    {
        var r = await h.JoinAsync(player, 400);
        Assert.Equal(JoinStatus.Seated, r.Status);
        Assert.Equal(balance - 400, await db.Wallet.GetBalanceAsync(player.UserId));
        Assert.Equal((r.Seat!.TableId, 400L), ((await db.Escrow.FindByUserAsync(player.UserId))!.TableId, (await db.Escrow.FindByUserAsync(player.UserId))!.Stack));
        var audit = await db.Wallet.AuditTableAsync(deadTable);
        Assert.Equal(audit.EscrowTotal, audit.LedgerNet);
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{player.UserId}' AND idempotency_key LIKE 'crash:%'"));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }
}

/// <summary>Buy-in que se perde por sorteio e só chega à carteira quando o teste manda (<see cref="LandAsync"/>).</summary>
internal sealed class LateBuyInWallet(IWalletService inner, int seed) : IWalletService
{
    private readonly Lock _gate = new();
    private readonly Random _random = new(seed * 104729);
    private readonly List<BuyInRequest> _late = [];
    private int _losing;

    public bool Off { get; set; }

    /// <summary>Atrasados que a carteira recusou pela chave do estorno.</summary>
    public int Refused { get; private set; }

    /// <summary>Buy-ins que perderam as 3 tentativas.</summary>
    public int Exhausted { get; private set; }

    /// <summary>Chegam, juntos e em ordem sorteada, até <paramref name="count"/> buy-ins perdidos.</summary>
    public async Task LandAsync(int count)
    {
        List<BuyInRequest> now;
        lock (_gate)
        {
            now = [.. _late.OrderBy(_ => _random.Next()).Take(count)];
            foreach (var r in now) _late.Remove(r);
        }
        var results = await Task.WhenAll(now.Select(r => Task.Run(async () => await inner.BuyInAsync(r))));
        lock (_gate) Refused += results.Count(r => r is { Ok: false, Replayed: true, Code: ErrorCodes.ServerDraining });
    }

    public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!Off && _losing == 0 && _random.Next(3) == 0)
            {
                _losing = _random.Next(1, 4);
                if (_losing == Matchmaker.WalletAttempts) Exhausted++;
            }
            if (!Off && _losing > 0)
            {
                _losing--;
                _late.Add(request);
                throw new TimeoutException("buy-in sem resposta (teste)");
            }
        }
        return inner.BuyInAsync(request, ct);
    }

    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
        inner.RevertTopUpAsync(original, refusalCode, ct);
    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
}

/// <summary>Buy-in que grava e perde a resposta quando <paramref name="lose"/> diz que sim.</summary>
internal sealed class CommitThenThrowWallet(IWalletService inner, Func<BuyInRequest, bool> lose) : IWalletService
{
    public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        var fail = lose(request);
        var r = await inner.BuyInAsync(request, ct);
        return fail ? throw new TimeoutException("commit sem resposta (teste)") : r;
    }

    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
        inner.RevertTopUpAsync(original, refusalCode, ct);
    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
}
