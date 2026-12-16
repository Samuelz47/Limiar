using Limiar.Contracts;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Verificação do Security, pós-merge do #89 (M4-T2, ledger PostgreSQL; <c>docs/reviews/m4-lote-t2-t3-t19-security-review.md</c>).
/// Cada teste <b>documenta o comportamento atual</b> de um finding SEC-M4L-xx: passa hoje e mostra o cenário de falha.
/// Quando a correção entrar (task do Backend), as asserções marcadas "hoje" se invertem e o teste vira regressão.
/// Nenhum código de produção foi alterado.
/// </summary>
[Collection("pg")]
public sealed class LedgerPgSecurityVerificationTests(PgContainerFixture pg)
{
    private static BuyInRequest UserBuyIn(string table, int seat, string userId, long amount, string key) =>
        new(table, seat, "rookie", EscrowOwner.User(userId), amount, key);

    /// <summary>
    /// SEC-M4L-01 (hoje): uma exceção da carteira no cash-out (no PostgreSQL: timeout, conexão caída, pool esgotado) sai
    /// do <c>OnTableUpdateAsync</c> e o resto do <c>TableUpdate</c> é descartado pelo laço do Matchmaker. A mesa já tirou o
    /// jogador, mas o Matchmaker continua achando que ele está sentado: o registro não é limpo, o cliente nunca recebe o
    /// <c>OnUnseated</c>, o escrow fica (no PostgreSQL, o <c>ux_escrow_user</c> barra o buy-in em qualquer mesa) e ninguém
    /// tenta o cash-out de novo até o próximo boot (crash recovery). Não cria fichas.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_01_cash_out_exception_leaves_the_player_registered_and_the_escrow_orphaned()
    {
        var failing = new FailOnceCashOut();
        await using var h = new MatchmakerHarness(wrapWallet: w => failing.Wrap(w));
        h.ExpectLedgerViolations = true;
        h.HumansPlay = false;
        var player = h.User("a");
        var seat = (await h.JoinAsync(player, 600)).Seat!;

        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();

        Assert.Equal(1, failing.Thrown);
        // hoje: o jogador continua registrado no assento e não é avisado da saída
        Assert.True(h.Registry.TryGetSeat("a", out var still));
        Assert.Equal(seat.TableId, still.TableId);
        Assert.Empty(h.Listener.Unseated);
        // hoje: o escrow continua e o saldo não voltou (nenhum novo cash-out é tentado)
        Assert.Equal(600, (await h.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 600, await h.Wallet.GetBalanceAsync("a"));
        await h.AdvanceAsync(120_000);
        Assert.Equal(1, failing.Calls);
        // hoje: voltar à fila é recusado (o Matchmaker acha que ele ainda está sentado)
        var again = await h.Matchmaker.JoinAsync(new Limiar.Server.Matchmaking.JoinRequest(player, "rookie", 600));
        Assert.Equal(Limiar.Server.Matchmaking.JoinStatus.Rejected, again.Status);
        Assert.Equal(ErrorCodes.AlreadySeated, again.ErrorCode);
        // regra de ouro 6: nada foi criado
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// SEC-M4L-02 (hoje): as chaves de cash-out (<c>cashout:{tableId}:{seat}:{stateVersion}</c>) e de bot dependem do id da
    /// mesa, que é aleatório de 48 bits e só é conferido contra as mesas vivas do processo. Depois de um reboot, uma mesa
    /// com o mesmo id repete chaves que já estão em <c>wallet_operations</c>. Um cash-out com o mesmo assento, versão e valor
    /// (ex.: 0, de quem quebrou) vira replay <c>Ok</c> sem efeito: o Matchmaker não olha <c>Replayed</c> no cash-out, então
    /// o escrow do jogador novo fica, o saldo não volta e ele não senta em lugar nenhum (<c>ux_escrow_user</c>). Não cria fichas.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_02_reused_table_id_turns_a_new_cash_out_into_a_replay_that_keeps_the_escrow()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        var granted = await db.GrantedAsync();

        // Processo 1: "a" senta no assento 0 da mesa t1 com 500 e sai antes de jogar (cash-out de 500 na versão 7).
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("t1", 0, a, 500, "buyin:t1:0:x1"))).Ok);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("t1", 0, 500, "cashout:t1:0:7"))).Ok);

        // Processo 2 (depois de um reboot): outra mesa ganha o mesmo id "t1"; "b" faz o mesmo (assento 0, 500, versão 7).
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("t1", 0, b, 500, "buyin:t1:0:x2"))).Ok);
        var cashOut = await db.Wallet.CashOutAsync(new CashOutRequest("t1", 0, 500, "cashout:t1:0:7"));

        // hoje: replay Ok, sem apagar o escrow de "b"
        Assert.True(cashOut.Ok);
        Assert.True(cashOut.Replayed);
        Assert.NotNull(await db.Escrow.GetAsync("t1", 0));
        // hoje: "b" fica preso (o ux_escrow_user barra o buy-in em outra mesa) até o crash recovery do próximo boot
        Assert.Equal(ErrorCodes.AlreadySeated, (await db.Wallet.BuyInAsync(UserBuyIn("t2", 3, b, 200, "buyin:t2:3:x3"))).Code);
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }

    /// <summary>
    /// SEC-M4L-03 (hoje): o crash recovery do boot supõe uma instância só (03 §5 regra 4), mas nada impõe isso. Se uma 2ª
    /// instância sobe com a 1ª viva (deploy lado a lado, réplica), ela devolve os escrows das mesas vivas. A 1ª segue
    /// jogando com fichas que já voltaram às carteiras, e um jogador que entra depois ganha delas: o escrow dele é gravado
    /// no fim da mão e o cash-out credita fichas que não existiam. A <c>INV-02-LEDGER</c> acusa, mas só loga.
    /// </summary>
    [Fact]
    public async Task SEC_M4L_03_recovery_from_a_second_instance_lets_the_live_one_create_chips()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var c = await db.NewUserAsync(1_000);
        var granted = await db.GrantedAsync();

        // Instância 1, mesa viva t1: "a" senta com 500.
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("t1", 0, a, 500, "buyin:t1:0:x1"))).Ok);

        // Instância 2 sobe e roda o crash recovery: devolve os 500 de "a", que continua jogando na instância 1.
        var report = await db.Ledger.RecoverEscrowAsync();
        Assert.Equal(500, report.ToWallets);

        // Instância 1: "c" senta com 200 e ganha os 500 de "a" na mão 1; a saída de "c" credita 700.
        Assert.True((await db.Wallet.BuyInAsync(UserBuyIn("t1", 1, c, 200, "buyin:t1:1:x2"))).Ok);
        await db.Escrow.PersistHandAsync("t1", 1, [new EscrowStack(0, 0), new EscrowStack(1, 700)]);
        var audit = await db.Wallet.AuditTableAsync("t1");
        Assert.NotEqual(audit.LedgerNet, audit.EscrowTotal); // a INV-02-LEDGER acusaria (só log)
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("t1", 1, 700, "cashout:t1:1:9"))).Ok);

        // hoje: 500 fichas criadas (regra de ouro 6 violada)
        Assert.Equal(granted + 500, await db.ChipsInSystemAsync());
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

    /// <summary>Carteira que lança uma vez no cash-out, como um erro transitório do banco.</summary>
    private sealed class FailOnceCashOut
    {
        private int _calls;
        private int _thrown;

        public int Calls => Volatile.Read(ref _calls);
        public int Thrown => Volatile.Read(ref _thrown);

        public IWalletService Wrap(IWalletService inner) => new Wallet(inner, this);

        private sealed class Wallet(IWalletService inner, FailOnceCashOut owner) : IWalletService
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

            public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
            {
                if (Interlocked.Increment(ref owner._calls) == 1)
                {
                    Interlocked.Increment(ref owner._thrown);
                    throw new TimeoutException("simulado: timeout do PostgreSQL no cash-out");
                }
                return inner.CashOutAsync(request, ct);
            }
        }
    }
}
