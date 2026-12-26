using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Limiar.Contracts;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Verificação do Security, pós-merge do #89 (M4-T2, ledger PostgreSQL; <c>docs/reviews/m4-lote-t2-t3-t19-security-review.md</c>).
/// Na revisão, cada teste SEC-M4L-xx <b>documentava o defeito</b>. Desde a M4-T25 (D-056) eles provam a <b>correção</b> e
/// ficam como regressão: SEC-M4L-01 (falha da carteira no laço do Matchmaker: repetição, quarentena fora do laço, eventos
/// seguintes processados), SEC-M4L-02 (id de mesa conferido no banco; replay no cash-out é crítico e não prende o
/// escrow), SEC-M4L-03 (trava de instância única) e SEC-M4L-04 (o hub fecha no <c>exp</c> do JWT).
/// </summary>
[Collection("pg")]
public sealed class LedgerPgSecurityVerificationTests(PgContainerFixture pg)
{
    private static BuyInRequest UserBuyIn(string table, int seat, string userId, long amount, string key) =>
        new(table, seat, "rookie", EscrowOwner.User(userId), amount, key);

    // ------------------------------------------------------------------ SEC-M4L-01

    /// <summary>
    /// SEC-M4L-01, falha transitória: o cash-out lança uma vez (timeout do PostgreSQL). Antes: o resto do <c>TableUpdate</c>
    /// era descartado, o jogador ficava registrado sem <c>OnUnseated</c>, o escrow ficava e o <c>JoinAsync</c> dava
    /// <c>ALREADY_SEATED</c>. Agora: a 2ª tentativa, dentro do laço, paga; o jogador sai do registro, é avisado e volta a
    /// sentar.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_01_cash_out_exception_is_retried_and_the_player_is_unseated()
    {
        var failing = new FailingCashOut(failures: 1);
        await using var h = new MatchmakerHarness(wrapWallet: w => failing.Wrap(w));
        h.HumansPlay = false;
        var player = h.User("a");
        var seat = (await h.JoinAsync(player, 600)).Seat!;

        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();

        Assert.Equal(1, failing.Thrown);
        Assert.Equal(2, failing.Calls);
        Assert.False(h.Registry.TryGetSeat("a", out _));
        var (unseated, _, cashOut) = Assert.Single(h.Listener.Unseated);
        Assert.Equal(seat.TableId, unseated.TableId);
        Assert.Equal(600, cashOut);
        Assert.Null(await h.Escrow.GetAsync(seat.TableId, seat.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);

        var again = await h.JoinAsync(player, 600);
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// SEC-M4L-01, carteira fora do ar (DoD da M4-T25, PostgreSQL real): o cash-out falha em todas as tentativas do laço e
    /// na 1ª repetição fora dele. O jogador sai do registro e recebe <c>OnUnseated</c> na hora; o assento fica em
    /// quarentena (o escrow ainda existe) sem segurar o laço (outro jogador senta enquanto isso); a repetição fora do laço
    /// paga com a mesma chave, o escrow some, a mesa vazia é destruída e nenhuma ficha é criada nem perdida.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_01_cash_out_without_answer_quarantines_the_seat_and_pays_out_of_the_loop()
    {
        await using var db = await pg.CreateAsync();
        var failing = new FailingCashOut(failures: Matchmaker.WalletAttempts + 1);
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => failing.Wrap(w));
        h.HumansPlay = false;
        var a = h.User(Guid.NewGuid().ToString());
        var b = h.User(Guid.NewGuid().ToString());
        var seat = (await h.JoinAsync(a, 600)).Seat!;

        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();

        Assert.Equal(Matchmaker.WalletAttempts, failing.Calls);
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        Assert.False(h.Registry.TryGetSeat(a.UserId, out _));
        Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == a.UserId && u.CashOut == 600);
        Assert.NotNull(await db.Escrow.GetAsync(seat.TableId, seat.Seat)); // ainda: o cash-out não foi gravado
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains("quarentena"));

        // O laço segue: outro jogador senta (numa mesa nova; a de "a" está fechando).
        var other = await h.JoinAsync(b, 600);
        Assert.Equal(JoinStatus.Seated, other.Status);
        Assert.NotEqual(seat.TableId, other.Seat!.TableId);

        // Fora do laço: 1ª repetição falha, a 2ª paga.
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 60_000);
        Assert.Equal(Matchmaker.WalletAttempts + 2, failing.Calls);
        Assert.Null(await db.Escrow.GetAsync(seat.TableId, seat.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM wallet_operations WHERE kind = 'cashout' AND table_id = '{seat.TableId}'"));
        Assert.False(h.Registry.TryGetTable(seat.TableId, out _));

        // Fecha tudo (conservação só vale entre mãos) e confere: nada criado nem perdido, nenhum escrow sobrando.
        await h.Matchmaker.DrainAsync();
        await h.AdvanceUntilAsync(() => !h.Registry.Tables.Any(), maxMs: 600_000);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        // Sem escrow órfão, o ux_escrow_user não barra "a" em mesa nenhuma.
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("tnova", 2, a.UserId, 600, "buyin:tnova:2:x"))).Ok);
    }

    /// <summary>
    /// SEC-M4L-01 (b): um evento que falha não derruba os seguintes do mesmo <c>TableUpdate</c>. Na drenagem, a mesa tira
    /// os dois jogadores; o cash-out de "a" fica sem resposta, e o de "b", que vem depois, tem de acontecer mesmo assim.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_01_failed_event_does_not_drop_the_following_events()
    {
        var failing = new FailingCashOut(failures: int.MaxValue);
        await using var h = new MatchmakerHarness(wrapWallet: w => failing.Wrap(w));
        h.HumansPlay = false;
        var sa = (await h.JoinAsync(h.User("a"), 600)).Seat!;
        var sb = (await h.JoinAsync(h.User("b"), 700)).Seat!;
        Assert.Equal(sa.TableId, sb.TableId);
        failing.OnlySeat = sa.Seat;

        await h.Matchmaker.DrainAsync();
        await h.SettleAsync();

        // "b": pago, avisado, fora do registro.
        Assert.Null(await h.Escrow.GetAsync(sb.TableId, sb.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("b"));
        Assert.Contains(h.Listener.Unseated, u => u.Seat.UserId == "b");
        Assert.False(h.Registry.TryGetSeat("b", out _));
        // "a": avisado e fora do registro já; o assento em quarentena.
        Assert.Contains(h.Listener.Unseated, u => u.Seat.UserId == "a");
        Assert.False(h.Registry.TryGetSeat("a", out _));
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        Assert.True(h.Registry.TryGetTable(sa.TableId, out _)); // a mesa espera a quarentena

        failing.Failures = 0; // a carteira volta
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0, maxMs: 60_000);
        Assert.Null(await h.Escrow.GetAsync(sa.TableId, sa.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.False(h.Registry.TryGetTable(sa.TableId, out _));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    // ------------------------------------------------------------------ SEC-M4L-02

    /// <summary>
    /// SEC-M4L-02 (a): um id de mesa que o banco já conhece (de um boot anterior) não é reaproveitado. Antes, a mesa nova
    /// com o mesmo id repetia as chaves de cash-out e de bot gravadas e um cash-out virava replay sem efeito.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_02_table_id_already_in_the_database_is_never_reused()
    {
        await using var db = await pg.CreateAsync();
        // Boot anterior: a mesa "dupt1" teve um buy-in e o cash-out.
        var old = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("dupt1", 0, old, 500, "buyin:dupt1:0:x1"))).Ok);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("dupt1", 0, 500, "cashout:dupt1:0:7"))).Ok);

        var ids = new Queue<string>(["dupt1", "dupt1", "dupt2"]);
        await using var h = new MatchmakerHarness(pg: db, tableIds: () => ids.Count > 0 ? ids.Dequeue() : "dupt" + Guid.NewGuid().ToString("N")[..8]);
        h.HumansPlay = false;
        var a = h.User(Guid.NewGuid().ToString());

        var seat = (await h.JoinAsync(a, 600)).Seat!;
        Assert.Equal("dupt2", seat.TableId);
        Assert.Contains(h.Log.Entries, e => e.Message.Contains("dupt1") && e.Message.Contains("já existe no banco"));

        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();
        Assert.Null(await db.Escrow.GetAsync("dupt2", seat.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Equal(0, h.Matchmaker.CashOutReplays);
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// SEC-M4L-02 (b): o ledger continua devolvendo replay para uma chave já usada (é a idempotência), mas o Matchmaker
    /// trata replay no cash-out como crítico: log <c>Critical</c>, <see cref="Matchmaker.CashOutReplays"/>, e o escrow do
    /// jogador é devolvido com uma chave nova. Antes: replay <c>Ok</c> sem efeito, escrow preso e <c>ALREADY_SEATED</c>
    /// em qualquer mesa até o próximo boot. A chave nova não credita duas vezes: o cash-out só paga apagando o escrow.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_02_replayed_cash_out_is_critical_and_does_not_keep_the_escrow()
    {
        await using var db = await pg.CreateAsync();
        var replay = new ReplayFirstCashOut();
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: replay.Wrap);
        h.HumansPlay = false;
        var a = h.User(Guid.NewGuid().ToString());
        var seat = (await h.JoinAsync(a, 600)).Seat!;

        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();

        Assert.Equal(1, h.Matchmaker.CashOutReplays);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains("SEC-M4L-02"));
        Assert.Null(await db.Escrow.GetAsync(seat.TableId, seat.Seat));
        Assert.Equal(MatchmakerHarness.Balance, await db.Wallet.GetBalanceAsync(a.UserId));
        Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == a.UserId);
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE reason = 'table_cashout' AND idempotency_key LIKE '%:r'"));
        // Quem passa pela carteira de verdade ainda recebe o replay da idempotência, sem efeito.
        var key = (await db.TableLedgerAsync()).Single(e => e.Reason == "table_cashout").IdempotencyKey;
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(seat.TableId, seat.Seat, 600, key))).Replayed);
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(a, 600)).Status);
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }

    // ------------------------------------------------------------------ SEC-M4L-03

    /// <summary>
    /// SEC-M4L-03 (condição da D-052): com a 1ª instância viva (segura a trava de sessão), a 2ª não sobe, então não roda o
    /// crash recovery que devolveria os escrows das mesas vivas (antes: 500 fichas criadas). Solta a trava, a próxima sobe.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_03_second_instance_does_not_start_while_the_first_holds_the_lock()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var granted = await db.GrantedAsync();
        var fast = new InstanceLockOptions { WaitSeconds = 0 };

        var first = new InstanceLock(db.DataSource, fast, NullLogger<InstanceLock>.Instance);
        await first.StartingAsync(CancellationToken.None);
        Assert.True(first.Held);
        // Instância 1, mesa viva t1: "a" senta com 500.
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("t1", 0, a, 500, "buyin:t1:0:x1"))).Ok);

        await using var otherDs = LimiarDbContext.CreateDataSource(db.ConnectionString); // outro processo, outro pool
        var second = new InstanceLock(otherDs, fast, NullLogger<InstanceLock>.Instance);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => second.StartingAsync(CancellationToken.None));
        Assert.Contains("SEC-M4L-03", refused.Message);
        Assert.False(second.Held);
        Assert.NotNull(await db.Escrow.GetAsync("t1", 0)); // nenhum recovery rodou
        Assert.Equal(granted, await db.ChipsInSystemAsync());

        await first.DisposeAsync();
        var third = new InstanceLock(otherDs, fast, NullLogger<InstanceLock>.Instance);
        await third.StartingAsync(CancellationToken.None);
        Assert.True(third.Held);
        await third.DisposeAsync();
    }

    /// <summary>
    /// SEC-M4L-03 de ponta a ponta: o <c>Program</c> registra a trava antes do crash recovery. Com uma api viva, outra api
    /// no mesmo banco falha a partida sem tocar no escrow da mesa viva; parada a 1ª, a próxima sobe e recupera.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_03_program_does_not_start_next_to_a_live_instance()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var granted = await db.GrantedAsync();

        var live = Api(db.AppConnectionString);
        live.CreateClient(); // sobe: trava + recovery (nada a recuperar)
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("t1", 0, a, 500, "buyin:t1:0:x1"))).Ok);

        await using (var second = Api(db.AppConnectionString))
        {
            var ex = Assert.ThrowsAny<Exception>(() => second.CreateClient());
            Assert.Contains("SEC-M4L-03", ex.ToString());
        }
        Assert.NotNull(await db.Escrow.GetAsync("t1", 0));
        Assert.Equal(1_000 - 500, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{a}'"));

        await live.DisposeAsync(); // solta a trava
        await using (var next = Api(db.AppConnectionString))
        {
            next.CreateClient(); // sobe e recupera o escrow da mesa que morreu com a 1ª
            Assert.Null(await db.Escrow.GetAsync("t1", 0));
        }
        Assert.Equal(1_000, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{a}'"));
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Api(string connectionString) =>
        new ServerFactory("Production", connectionString: connectionString)
            .WithWebHostBuilder(b => b.UseSetting("InstanceLock:WaitSeconds", "0"));

    // ------------------------------------------------------------------ SEC-M4L-04

    /// <summary>
    /// SEC-M4L-04 (P-85): a conexão do hub fecha no <c>exp</c> do JWT (<c>CloseOnAuthenticationExpiration</c>). Antes, uma
    /// conta banida ou com os refresh revogados seguia jogando pelo WebSocket aberto. Uma conexão com token válido fica.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_04_hub_connection_closes_when_the_jwt_expires()
    {
        await using var host = await HubTestHost.StartAsync();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expiring = host.Build("short", token: ShortToken("short", TimeSpan.FromSeconds(2)));
        expiring.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await expiring.StartAsync();
        var healthy = await host.ConnectAsync("long");
        Assert.Equal(HubConnectionState.Connected, expiring.State);

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(HubConnectionState.Disconnected, expiring.State);
        Assert.Equal(HubConnectionState.Connected, healthy.State);
    }

    /// <summary>JWT válido do <see cref="HubTestHost"/> que vence em <paramref name="life"/> (relógio real).</summary>
    private static string ShortToken(string userId, TimeSpan life)
    {
        var jwt = new JwtOptions { Key = HubTestHost.JwtKey };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(jwt.Issuer, jwt.Audience,
            [new Claim("sub", userId), new Claim("name", "dev-" + userId)],
            notBefore: now.AddSeconds(-5), expires: now.Add(life),
            signingCredentials: new SigningCredentials(jwt.SigningKey(), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// D-051/P-71: o append-only por trigger barra UPDATE/DELETE/TRUNCATE de qualquer papel, mas o dono das tabelas (o papel
    /// da api hoje, que também roda as migrações) pode desligar o trigger. Ele protege contra bug, não contra credencial
    /// comprometida: a separação de papéis fica como condição da D-051 para a M4-T15 (SEC-M4L-05).
    /// </summary>
    [Fact]
    public async Task D_051_append_only_trigger_holds_for_dml_but_the_table_owner_can_disable_it()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);

        var blocked = await Assert.ThrowsAsync<PostgresException>(() =>
            db.ExecAsync($"UPDATE chip_ledger SET delta = 1000000 WHERE user_id = '{a}'"));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, blocked.SqlState);

        await db.ExecAsync("ALTER TABLE chip_ledger DISABLE TRIGGER chip_ledger_append_only");
        Assert.Equal(1, await db.ExecAsync($"UPDATE chip_ledger SET delta = 1000000 WHERE user_id = '{a}'"));
    }

    /// <summary>
    /// P-69: o UNIQUE de <c>daily_rewards_log.ad_transaction_id</c> é um índice único (não constraint). No PostgreSQL a
    /// semântica é a mesma: a 2ª linha com a mesma transação do AdMob é recusada (23505, com o nome do índice) e NULLs
    /// (recompensa de login) não colidem. Atende ao item do A6.
    /// </summary>
    [Fact]
    public async Task P_69_ad_transaction_unique_index_rejects_duplicates_and_allows_nulls()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(0);
        var b = await db.NewUserAsync(0);

        await db.ExecAsync($"""
            INSERT INTO daily_rewards_log (user_id, reward_date, kind, slot, amount, streak_day, ad_transaction_id)
            VALUES ('{a}', '2026-12-16', 'login', 1, 100, 1, NULL),
                   ('{b}', '2026-12-16', 'login', 1, 100, 1, NULL),
                   ('{a}', '2026-12-16', 'ad', 1, 300, NULL, 'tx-1')
            """);
        var dup = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync($"""
            INSERT INTO daily_rewards_log (user_id, reward_date, kind, slot, amount, ad_transaction_id)
            VALUES ('{b}', '2026-12-16', 'ad', 1, 300, 'tx-1')
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dup.SqlState);
        Assert.Equal("daily_rewards_log_ad_transaction_id_key", dup.ConstraintName);
    }

    /// <summary>
    /// Carteira cujo cash-out lança (como um timeout do PostgreSQL) nas primeiras <see cref="Failures"/> chamadas; com
    /// <see cref="OnlySeat"/>, só as daquele assento contam e falham.
    /// </summary>
    private sealed class FailingCashOut(int failures)
    {
        private int _calls;
        private int _thrown;

        public int Failures { get; set; } = failures;
        public int? OnlySeat { get; set; }
        public int Calls => Volatile.Read(ref _calls);
        public int Thrown => Volatile.Read(ref _thrown);

        public IWalletService Wrap(IWalletService inner) => new Wallet(inner, this);

        private sealed class Wallet(IWalletService inner, FailingCashOut owner) : ForwardingWallet(inner)
        {
            public override ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
            {
                if (owner.OnlySeat is { } seat && seat != request.Seat) return base.CashOutAsync(request, ct);
                if (Interlocked.Increment(ref owner._calls) <= owner.Failures)
                {
                    Interlocked.Increment(ref owner._thrown);
                    throw new TimeoutException("simulado: timeout do PostgreSQL no cash-out");
                }
                return base.CashOutAsync(request, ct);
            }
        }
    }

    /// <summary>Carteira cujo 1º cash-out volta como replay sem efeito (chave de outra operação, SEC-M4L-02).</summary>
    private sealed class ReplayFirstCashOut
    {
        private int _calls;

        public IWalletService Wrap(IWalletService inner) => new Wallet(inner, this);

        private sealed class Wallet(IWalletService inner, ReplayFirstCashOut owner) : ForwardingWallet(inner)
        {
            public override async ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
                Interlocked.Increment(ref owner._calls) == 1
                    ? WalletResult.Success(await GetBalanceAsync("x", ct)) with { Replayed = true }
                    : await base.CashOutAsync(request, ct);
        }
    }

    private abstract class ForwardingWallet(IWalletService inner) : IWalletService
    {
        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
        public virtual ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
    }
}
