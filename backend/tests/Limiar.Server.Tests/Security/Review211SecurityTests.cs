using Limiar.Server.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Npgsql;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do #211 (D-170): os SQL do ajuste manual sob ataque, como <c>limiar_app</c>, no PostgreSQL real. Os caminhos
/// normais estão em <see cref="ManualAdjustSqlTests"/>.
/// </summary>
public sealed class Review211SecurityTests(ManualAdjustFixture fx, ITestOutputHelper output) : IClassFixture<ManualAdjustFixture>
{
    private const string Adjust = "ajuste-manual.sql", Undo = "ajuste-manual-desfazer.sql", Close = "ajuste-manual-encerrar.sql",
        Decide = "fila-anti-abuso-decidir.sql", Queue = "fila-anti-abuso.sql";

    private static string[] Vars(string table, string user, long amount, int n = 1, string reason = "prova da revisao do Security") =>
        [$"mesa={table}", $"conta={user}", $"valor={amount}", "alerta=4404", "operador=po", $"motivo={reason}", $"n={n}", "confirmar=SIM"];

    /// <summary>
    /// Ajustes, desfazimentos e encerramentos sorteados, vários ao mesmo tempo, com o servidor movendo as mesmas carteiras:
    /// o total ajustado nunca passa do pendente nem troca de sinal, cada lançamento tem um registro, e a carteira bate com o ledger.
    /// </summary>
    [Theory]
    [InlineData(300, 1)]
    [InlineData(-300, 2)]
    public async Task Random_concurrent_operations_never_exceed_the_pending(long pending, int seed)
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var table = "mrnd" + seed;
        var users = new[] { await db.NewUserAsync(5_000), await db.NewUserAsync(5_000) };
        await PendingTableAsync(db, table, users, pending);
        var random = new Random(seed);
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 60; i++)
            {
                Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest($"live{seed}", 0, "rookie", EscrowOwner.User(users[i % 2]), 200, $"r{seed}-in-{i}"))).Ok);
                Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest($"live{seed}", 0, 200, $"r{seed}-out-{i}"))).Ok);
            }
        });
        for (var round = 0; round < 12; round++)
        {
            var last = await db.ScalarAsync($"SELECT COALESCE(max(id), 0) FROM chip_ledger WHERE ref_id = '{table}' AND idempotency_key LIKE 'adjust:%'");
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            {
                var (user, n) = (users[random.Next(2)], random.Next(1, 30));
                return random.Next(5) switch
                {
                    0 or 1 or 2 => fx.RunAsync(Adjust, Vars(table, user, Math.Sign(pending) * random.Next(1, 4) * 100, n)),
                    3 => UndoAsync(last, db),
                    _ => fx.RunAsync(Close, $"mesa={table}", $"pendente={Math.Sign(pending) * random.Next(1, 4) * 100}", "operador=po", "motivo=encerrar sorteado", "confirmar=SIM"),
                };
            }).ToArray());
            var adjusted = await db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = '{table}' AND reason = 'admin_adjust'");
            Assert.InRange(adjusted * Math.Sign(pending), 0, Math.Abs(pending));
        }
        await server;
        var entries = await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = '{table}' AND reason = 'admin_adjust'");
        output.WriteLine($"{entries} lançamentos");
        Assert.True(entries > 3);
        Assert.Equal(entries, await db.ScalarAsync($"""
            SELECT count(*) FROM chip_ledger l JOIN security_flags f ON f.kind = 'manual_adjust' AND f.details->>'chave' = l.idempotency_key
              AND (f.details->>'valor')::bigint = l.delta AND f.user_id = l.user_id WHERE l.ref_id = '{table}' AND l.reason = 'admin_adjust'
            """));
        foreach (var u in users)
            Assert.Equal(await db.Wallet.GetBalanceAsync(u), await db.ScalarAsync($"SELECT sum(delta) FROM chip_ledger WHERE user_id = '{u}'"));
    }

    private async Task<(long Exit, string Text)> UndoAsync(long ledgerId, PgDatabase db)
    {
        await using var cmd = db.DataSource.CreateCommand($"SELECT idempotency_key FROM chip_ledger WHERE id = {ledgerId}");
        return await fx.RunAsync(Undo, $"chave={await cmd.ExecuteScalarAsync()}", "operador=po", "motivo=desfazer sorteado", "confirmar=SIM");
    }

    /// <summary>A sessão cai antes do COMMIT: nada fica gravado, e repetir o comando grava uma vez.</summary>
    [Fact]
    public async Task Session_killed_before_the_commit_writes_nothing_and_the_retry_applies_once()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var user = await db.NewUserAsync(5_000);
        await PendingTableAsync(db, "mkill", [user, await db.NewUserAsync(5_000)], 100);
        var before = await db.Wallet.GetBalanceAsync(user);
        await using (var hold = await db.DataSource.OpenConnectionAsync())
        {
            await using var tx = await hold.BeginTransactionAsync();
            await using (var cmd = new NpgsqlCommand($"SELECT 1 FROM wallets WHERE user_id = '{user}' FOR UPDATE", hold, tx)) await cmd.ExecuteScalarAsync();
            var run = fx.RunAsync(Adjust, Vars("mkill", user, 100)); // espera a carteira
            await Task.Delay(1_500);
            await fx.SuperuserAsync("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'psql' AND wait_event_type = 'Lock'");
            var killed = await run;
            Assert.NotEqual(0, killed.Exit);
            Assert.DoesNotContain("GRAVADO", killed.Text);
        }
        Assert.Equal(before, await db.Wallet.GetBalanceAsync(user));
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM security_flags WHERE details->>'mesa' = 'mkill'"));
        Assert.Equal(0, (await fx.RunAsync(Adjust, Vars("mkill", user, 100))).Exit);
        Assert.Contains("JA APLICADO", (await fx.RunAsync(Adjust, Vars("mkill", user, 100))).Text);
        Assert.Equal(before + 100, await db.Wallet.GetBalanceAsync(user));
    }

    /// <summary>Texto hostil nos parâmetros não vira SQL nem comando do psql; as marcas de revisão não são decidíveis como flag.</summary>
    [Fact]
    public async Task Hostile_text_is_data_and_the_new_kinds_never_enter_the_queue()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var user = await db.NewUserAsync(5_000);
        await PendingTableAsync(db, "mtext", [user, await db.NewUserAsync(5_000)], 100);
        const string hostile = "x\"); DROP TABLE wallets; -- $ajuste$ \\! id :mesa %s {}";
        var r = await fx.RunAsync(Adjust, Vars("mtext", user, 100, reason: hostile));
        Assert.True(r.Exit == 0, r.Text);
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM security_flags WHERE details->>'motivo' LIKE '%DROP TABLE wallets%id :mesa%'"));
        Assert.Contains("desconhecida", (await fx.RunAsync(Adjust, Vars("mtext\" OR true --", user, 100))).Text);

        var mark = await db.ScalarAsync("SELECT id FROM security_flags WHERE kind = 'manual_adjust' AND details->>'mesa' = 'mtext'");
        Assert.Equal(3, (await fx.RunAsync(Decide, $"flag={mark}", "decisao=improcedente", "revisor=po", "motivo=nao devia aceitar", "confirmar=SIM")).Exit);
        Assert.DoesNotContain("manual_adjust", (await fx.RunAsync(Queue)).Text);
    }

    /// <summary>O papel do roteiro não apaga, não altera e não desliga a trava do ledger, nem muda um registro.</summary>
    [Theory]
    [InlineData("UPDATE chip_ledger SET delta = 0")]
    [InlineData("DELETE FROM chip_ledger")]
    [InlineData("TRUNCATE chip_ledger")]
    [InlineData("ALTER TABLE chip_ledger DISABLE TRIGGER ALL")]
    [InlineData("SET session_replication_role = replica")]
    [InlineData("SET ROLE limiar_owner")]
    [InlineData("UPDATE security_flags SET details = '{}'")]
    [InlineData("DELETE FROM security_flags")]
    public async Task The_operator_role_cannot_rewrite_history(string sql)
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync(sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    /// <summary>Mesa já fechada, com <paramref name="pending"/> fichas de diferença (bug injetado no escrow antes do pagamento).</summary>
    private static async Task PendingTableAsync(PgDatabase db, string table, string[] users, long pending)
    {
        for (var seat = 0; seat < users.Length; seat++)
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(table, seat, "rookie", EscrowOwner.User(users[seat]), 1_000, $"k-{table}-{seat}"))).Ok);
        await db.ExecAsync($"UPDATE table_escrow SET stack = stack - {pending} WHERE table_id = '{table}' AND seat = 0");
        for (var seat = 0; seat < users.Length; seat++)
            Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest(table, seat, seat == 0 ? 1_000 - pending : 1_000, $"out-{table}-{seat}"))).Ok);
        var audit = await db.Wallet.AuditTableAsync(table);
        Assert.Equal(pending, audit.LedgerNet - audit.EscrowTotal);
    }
}
