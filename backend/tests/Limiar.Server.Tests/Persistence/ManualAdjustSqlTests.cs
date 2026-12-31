using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// PostgreSQL 17 com os papéis, as migrações e os grants reais (como o <see cref="DbRolesFixture"/>) e os SQL do ajuste manual
/// (<c>docs/qa</c>) copiados para dentro, rodados pelo psql como <c>limiar_app</c>, do jeito que o roteiro manda.
/// </summary>
public sealed class ManualAdjustFixture : IAsyncLifetime
{
    private const string OwnerPassword = "owner-test-0123456789", AppPassword = "app-test-0123456789";
    private static readonly string[] Scripts =
    [
        "ajuste-manual-diagnostico.sql", "ajuste-manual.sql", "ajuste-manual-desfazer.sql", "ajuste-manual-encerrar.sql",
        "fila-anti-abuso.sql", "fila-anti-abuso-decidir.sql",
        "conta-situacao.sql", "conta-suspender.sql", "conta-reativar.sql", "conta-excluir-achar.sql", "conta-excluir-agendar.sql",
    ];

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    /// <summary>Conexão da api: o servidor dos testes escreve com o mesmo papel de produção.</summary>
    public string AppConnectionString { get; private set; } = "";
    public string SuperuserConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var root = RepoRoot();
        foreach (var f in new[] { "roles.sql", "grants.sql" })
            await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(root, "infra", "postgres", f)), "/tmp/" + f);
        foreach (var f in Scripts)
            await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(root, "docs", "qa", f)), "/tmp/" + f);
        foreach (var f in new[] { "listar.sql", "decidir.sql", "desfazer.sql" }) // S1-T10: ModerationTests
            await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(root, "docs", "release", "moderacao", f)), "/tmp/" + f);
        // P-507/P-510: as consultas do painel e a conservação do teste de carga (EconomyQueriesSqlTests).
        foreach (var f in new[] { "docs/qa/economy-queries.sql", "backend/tests/Limiar.LoadTest/sql/conservation.sql" })
            await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(root, f)), "/tmp/" + Path.GetFileName(f));

        await AdminAsync("-U", "postgres", "-d", "postgres", "-v", $"owner_pw={OwnerPassword}", "-v", $"app_pw={AppPassword}", "-f", "/tmp/roles.sql");
        string For(string user, string password) => new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        { Database = "limiar", Username = user, Password = password }.ConnectionString;
        AppConnectionString = For("limiar_app", AppPassword);
        SuperuserConnectionString = For("postgres", "postgres");
        await using (var ds = LimiarDbContext.CreateDataSource(For("limiar_owner", OwnerPassword)))
        await using (var db = new LimiarDbContext(LimiarDbContext.BuildOptions(ds)))
            await db.Database.MigrateAsync();
        await AdminAsync("-U", "limiar_owner", "-d", "limiar", "-f", "/tmp/grants.sql");
        NpgsqlConnection.ClearAllPools();
    }

    /// <summary>SQL como superusuário, só para montar o caso (o limiar_app não edita o histórico).</summary>
    public async Task SuperuserAsync(string sql)
    {
        var r = await _container.ExecAsync(["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", "postgres", "-d", "limiar", "-c", sql]);
        Assert.True(r.ExitCode == 0, r.Stderr);
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>O comando do roteiro: <c>psql -X -q -U limiar_app -d limiar -v … -f - &lt; arquivo</c>.</summary>
    public Task<(long Exit, string Text)> RunAsync(string script, params string[] vars) => RunAsRoleAsync("limiar_app", script, vars);

    /// <summary>O <c>limdono</c> do roteiro (§11): só suspender e reativar conta.</summary>
    public Task<(long Exit, string Text)> RunAsOwnerAsync(string script, params string[] vars) => RunAsRoleAsync("limiar_owner", script, vars);

    private async Task<(long Exit, string Text)> RunAsRoleAsync(string role, string script, string[] vars)
    {
        var args = string.Concat(vars.Select(v => $" -v '{v}'"));
        var r = await _container.ExecAsync(["sh", "-c", $"psql -X -q -U {role} -d limiar{args} -f - < /tmp/{script} 2>&1"]);
        return (r.ExitCode ?? -1, r.Stdout);
    }

    private async Task AdminAsync(params string[] args)
    {
        var r = await _container.ExecAsync(["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", .. args]);
        Assert.True(r.ExitCode == 0, r.Stderr);
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "infra", "postgres", "roles.sql"))) return d.FullName;
        throw new DirectoryNotFoundException("infra/postgres/roles.sql não encontrado acima de " + AppContext.BaseDirectory);
    }
}

/// <summary>
/// P-152 e P-156: os SQL de <c>docs/qa</c> citados em <c>docs/release/ajuste-manual-de-fichas.md</c>, contra casos montados pelo
/// código do servidor (crash recovery e Matchmaker), não por linhas inventadas. A saída do psql vai para o log do teste.
/// </summary>
public sealed class ManualAdjustSqlTests(ManualAdjustFixture fx, ITestOutputHelper output) : IClassFixture<ManualAdjustFixture>
{
    private const string Diagnose = "ajuste-manual-diagnostico.sql", Adjust = "ajuste-manual.sql",
        Undo = "ajuste-manual-desfazer.sql", Close = "ajuste-manual-encerrar.sql",
        Queue = "fila-anti-abuso.sql", Decide = "fila-anti-abuso-decidir.sql";

    // ------------------------------------------------------------------ 4404

    /// <summary>
    /// Recompra debitada que ficou fora do escrow: o boot dá o 4404 da mesa com 100. Ensaio não grava; o ajuste credita e limpa o
    /// pendente; a 2ª execução não muda nada; desfazer reabre; o ajuste certo sai com <c>n=2</c>.
    /// </summary>
    [Fact]
    public async Task Alert_4404_rebuy_outside_the_escrow_is_adjusted_once_undone_and_redone()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var (a, b) = await RebuyLostAsync(db, "m4404");
        var before = await db.Wallet.GetBalanceAsync(a);
        string[] args = [.. Vars("m4404", a, 100)];

        Assert.Contains("faltam fichas a alguem", await OkAsync(Diagnose, "mesa=m4404"));
        Assert.Matches(@"m4404 +\| +100 \| +0 \| +100 \| TRATAR", await OkAsync(Diagnose));

        Assert.Contains("ENSAIO: nada foi gravado", await OkAsync(Adjust, args));
        Assert.Equal((before, 0L, 0L), await StateAsync(db, a, "m4404"));

        Assert.Contains("GRAVADO", await OkAsync(Adjust, [.. args, "confirmar=SIM"]));
        Assert.Equal((before + 100, 100L, 1L), await StateAsync(db, a, "m4404"));
        var clean = await OkAsync(Diagnose, "mesa=m4404");
        Assert.Contains("| limpa", clean);
        Assert.Contains("prova do ajuste", clean); // motivo registrado
        Assert.Equal(new TableLedgerAudit(100, 0), await db.Wallet.AuditTableAsync("m4404")); // o servidor não conta admin_adjust

        Assert.Contains("JA APLICADO", await OkAsync(Adjust, [.. args, "confirmar=SIM"]));
        Assert.Equal((before + 100, 100L, 1L), await StateAsync(db, a, "m4404"));
        Assert.Contains("ja existe com outro conteudo", await RefusedAsync(Adjust, [.. Vars("m4404", a, 50), "confirmar=SIM"]));
        Assert.Contains("nao tem pendente", await RefusedAsync(Adjust, [.. Vars("m4404", b, 100), "confirmar=SIM"]));

        string[] undo = [$"chave=adjust:m4404:{a}:1", "operador=po", "motivo=conta errada no ajuste", "confirmar=SIM"];
        Assert.Contains("DESFEITO", await OkAsync(Undo, undo));
        Assert.Contains("JA DESFEITO", await OkAsync(Undo, undo));
        Assert.Equal((before, 0L, 2L), await StateAsync(db, a, "m4404"));
        Assert.Contains("use -v n=2", await RefusedAsync(Adjust, [.. args, "confirmar=SIM"]));
        await OkAsync(Adjust, [.. args, "n=2", "confirmar=SIM"]);
        Assert.Equal((before + 100, 100L, 3L), await StateAsync(db, a, "m4404"));

        // O ledger continua append-only e a carteira bate com ele.
        Assert.Equal(await db.Wallet.GetBalanceAsync(a), await db.ScalarAsync($"SELECT sum(delta) FROM chip_ledger WHERE user_id = '{a}'"));
    }

    /// <summary>
    /// Assento sem escrow, pelo Matchmaker de verdade: o cash-out volta <c>NOT_SEATED</c> (4401 CASHOUT-RECUSADO), sai o 4404 do
    /// assento e, no encerramento, o da mesa. O devido sai do ledger e bate com o devido sugerido pelo histórico.
    /// </summary>
    [Fact]
    public async Task Alert_4404_seat_without_escrow_is_owed_what_the_table_ledger_shows()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var worker = new PersistenceWorker(db.DataSource, NullLogger<PersistenceWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        var h = new MatchmakerHarness(seed: 3, pg: db, historySink: (sink, reg) => new HandHistorySink(sink, worker, reg)) { ExpectLedgerViolations = true };
        await using var _ = h;
        var user = Guid.NewGuid().ToString("D");
        var seat = await h.SeatAsync(user, buyIn: 1000);
        await h.AdvanceUntilAsync(() => h.Table(seat.TableId).Actor.Current.State.HandNumber >= 3);
        await h.AdvanceUntilAsync(() => h.Table(seat.TableId).Actor.Current.State.Phase != TablePhase.InHand);
        await db.ExecAsync($"DELETE FROM table_escrow WHERE table_id = '{seat.TableId}' AND seat = {seat.Seat}"); // bug injetado
        await h.Matchmaker.DrainAsync();
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(seat.TableId, out var _), maxMs: 3_600_000);
        await h.SettleAsync();
        await worker.StopAsync(CancellationToken.None);
        foreach (var e in h.Log.Entries.Where(e => e.Message.StartsWith("ALERTA", StringComparison.Ordinal))) output.WriteLine(e.Message);

        // O relógio das mesas de teste é virtual e o do banco é real: põe o fim das mãos onde ele cairia (depois do último buy-in).
        await fx.SuperuserAsync($"""
            UPDATE hand_history SET ended_at = (SELECT max(created_at) FROM wallet_operations
              WHERE table_id = '{seat.TableId}' AND kind = 'buyin') + hand_number * interval '1 microsecond' WHERE table_id = '{seat.TableId}'
            """);

        var owed = await PendingAsync(db, seat.TableId);
        Assert.True(owed > 0);
        Assert.Contains(h.Log.Entries, e => e.Message.StartsWith($"ALERTA INV-02 mesa {seat.TableId}", StringComparison.Ordinal)
            && e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Matches($@"{user} \|[^\n]*\| +{owed}\n", await OkAsync(Diagnose, $"mesa={seat.TableId}"));
        await OkAsync(Adjust, [.. Vars(seat.TableId, user, owed), "confirmar=SIM"]);
        Assert.Equal(0, await PendingAsync(db, seat.TableId));
    }

    // ------------------------------------------------------------------ 4401 INV-02-LEDGER, ledger < escrow

    /// <summary>
    /// Escrow com 50 fichas sem débito (INV02-R7) no PostgreSQL: 4401, 4402 e o 4404 de −50; a devolução paga o excesso. O ajuste
    /// debita 50 de quem recebeu; crédito e débito acima do pendente são recusados.
    /// </summary>
    [Fact]
    public async Task Alert_4401_ledger_below_the_escrow_is_debited_from_who_got_the_excess()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        await using var h = new MatchmakerHarness(seed: 1, pg: db) { ExpectLedgerViolations = true };
        var b = await h.SeatAsync(Guid.NewGuid().ToString("D"), buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false;
        var user = Guid.NewGuid().ToString("D");
        var a = await h.SeatAsync(user, buyIn: 400);
        Assert.Equal(b.TableId, a.TableId);
        await db.ExecAsync($"UPDATE table_escrow SET stack = stack + 50 WHERE table_id = '{a.TableId}' AND seat = {a.Seat}"); // bug injetado
        Assert.Contains("ainda tem escrow", await RefusedAsync(Adjust, [.. Vars(a.TableId, user, -50), "confirmar=SIM"])); // mesa viva
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        foreach (var e in h.Log.Entries.Where(e => e.Message.StartsWith("ALERTA", StringComparison.Ordinal))) output.WriteLine(e.Message);
        Assert.Contains(h.Log.Entries, e => e.Message.StartsWith($"ALERTA INV-02 [INV-02-LEDGER] mesa {a.TableId}", StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Message.StartsWith($"ALERTA INV-02 mesa {a.TableId}: -50 fichas", StringComparison.Ordinal));

        Assert.Contains("fichas pagas a mais", await OkAsync(Diagnose, $"mesa={a.TableId}"));
        Assert.Contains("nao cabe no pendente", await RefusedAsync(Adjust, [.. Vars(a.TableId, user, 50), "confirmar=SIM"]));
        Assert.Contains("nao cabe no pendente", await RefusedAsync(Adjust, [.. Vars(a.TableId, user, -51), "confirmar=SIM"]));
        var before = await db.Wallet.GetBalanceAsync(user);
        await OkAsync(Adjust, [.. Vars(a.TableId, user, -50, "4401"), "confirmar=SIM"]);
        Assert.Contains("JA APLICADO", await OkAsync(Adjust, [.. Vars(a.TableId, user, -50, "4401"), "confirmar=SIM"]));
        Assert.Equal((before - 50, -50L, 1L), await StateAsync(db, user, a.TableId));
        Assert.Equal(0, await PendingAsync(db, a.TableId));
        Assert.Contains("| limpa", await OkAsync(Diagnose, $"mesa={a.TableId}"));
    }

    // ------------------------------------------------------------------ recusas, corrida e encerramento

    /// <summary>Débito maior que o saldo é recusado, e o CHECK do banco continua por trás dele.</summary>
    [Fact]
    public async Task Debit_beyond_the_balance_and_invalid_input_write_nothing()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var a = await db.NewUserAsync(400);
        var outsider = await db.NewUserAsync(1_000);
        await SeatAsync(db, "mneg", 0, a, 400);
        await db.ExecAsync("UPDATE table_escrow SET stack = stack + 500 WHERE table_id = 'mneg'");
        await RecoverAsync(db);
        Assert.Equal(-500, await PendingAsync(db, "mneg"));
        await db.Wallet.BuyInAsync(new BuyInRequest("mneg2", 0, "rookie", EscrowOwner.User(a), 700, "k-mneg2")); // gastou: sobram 200
        var state = await StateAsync(db, a, "mneg");

        foreach (var (vars, message) in new (string[], string)[]
        {
            (Vars("mneg", a, -500), "ficaria negativo"),
            (Vars("mneg", outsider, -100), "nunca teve operacao na mesa"),
            (Vars("mneg2", a, 100), "ainda tem escrow"),
            (Vars("naoexiste", a, 100), "desconhecida"),
            (Vars("mneg", a, 0), "inteiro diferente de 0"),
            (["mesa=mneg", $"conta={a}", "valor=1.5", "alerta=4401", "operador=po", "motivo=prova do ajuste"], "inteiro diferente de 0"),
            (["mesa=mneg", $"conta={a}", "valor=-100", "alerta=4401", "operador=po", "motivo=curto"], "10 a 500"),
            (["mesa=mneg", "conta=abc", "valor=-100", "alerta=4401", "operador=po", "motivo=prova do ajuste"], "uuid"),
            (["mesa=mneg"], "RECUSADO"),
        })
            Assert.Contains(message, await RefusedAsync(Adjust, [.. vars, "confirmar=SIM"]));
        Assert.Equal(state, await StateAsync(db, a, "mneg"));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => db.ExecAsync($"UPDATE wallets SET balance = balance - 500 WHERE user_id = '{a}'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);

        // Debita o que cabe e encerra o resto, com motivo.
        await OkAsync(Adjust, [.. Vars("mneg", a, -200), "confirmar=SIM"]);
        Assert.Contains("o pendente da mesa e -300", await RefusedAsync(Close, "mesa=mneg", "pendente=-500", "operador=po", "motivo=saldo insuficiente", "confirmar=SIM"));
        string[] close = ["mesa=mneg", "pendente=-300", "operador=po", "motivo=saldo insuficiente", "confirmar=SIM"];
        Assert.Contains("ENCERRADA sem ajuste", await OkAsync(Close, close));
        Assert.Contains("JA ENCERRADA", await OkAsync(Close, close));
        Assert.Matches(@"mneg +\| +-500 \| +-200 \| +-300 \| encerrada sem ajuste", await OkAsync(Diagnose));
        await db.Wallet.CashOutAsync(new CashOutRequest("mneg2", 0, 700, "cashout:mneg2:0:1"));
    }

    /// <summary>Dois ajustes diferentes da mesma mesa ao mesmo tempo, com o servidor movendo a mesma carteira: só um cabe no pendente.</summary>
    [Fact]
    public async Task Concurrent_adjustments_never_pay_the_same_pending_twice_nor_lose_a_server_write()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var (a, _) = await RebuyLostAsync(db, "mrace");
        var before = await db.Wallet.GetBalanceAsync(a);
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 40; i++)
            {
                Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("mviva", 0, "rookie", EscrowOwner.User(a), 200, $"race-in-{i}"))).Ok);
                Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("mviva", 0, 200, $"race-out-{i}"))).Ok);
            }
        });
        var runs = await Task.WhenAll(Enumerable.Range(1, 4).Select(n => fx.RunAsync(Adjust, [.. Vars("mrace", a, 100), $"n={n}", "confirmar=SIM"])));
        await server;
        Assert.Single(runs, r => r.Exit == 0);
        Assert.All(runs.Where(r => r.Exit != 0), r => Assert.Contains("nao tem pendente", r.Text));
        Assert.Equal((before + 100, 100L, 1L), await StateAsync(db, a, "mrace"));
        Assert.Equal(before + 100, await db.ScalarAsync($"SELECT sum(delta) FROM chip_ledger WHERE user_id = '{a}'"));
    }

    // ------------------------------------------------------------------ fila do anti-abuso (P-156)

    [Fact]
    public async Task Review_queue_lists_decides_and_keeps_the_flag_untouched()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        var hand = Guid.NewGuid();
        await db.ExecAsync($$"""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            VALUES ('{{hand}}', 'mflag', 'rookie', 1, 21, now(), now(), '{}');
            INSERT INTO security_flags (user_id, kind, details) VALUES
              ('{{a}}', 'chip_dump_suspect', '{"subject":"x","from":"{{a}}","to":"{{b}}","folds":6,"hands":["{{hand}}"]}'),
              ('{{a}}', 'afk_farm', '{"subject":"removed:x","role":"removed","hands":12,"sample":["{{hand}}"]}'),
              (NULL, 'guest_farm', '{"subject":"net:x","basis":"net","accounts":["{{a}}","{{b}}"]}')
            """);
        var dump = await db.ScalarAsync($"SELECT id FROM security_flags WHERE user_id = '{a}' AND kind = 'chip_dump_suspect'");
        var afk = await db.ScalarAsync($"SELECT id FROM security_flags WHERE user_id = '{a}' AND kind = 'afk_farm'");
        var original = await db.ScalarAsync($"SELECT hashtext(details::text) FROM security_flags WHERE id = {dump}");

        Assert.Matches($@"\n +{dump} \| chip_dump_suspect", await OkAsync(Queue));
        var detail = await OkAsync(Queue, $"flag={dump}");
        Assert.Contains(b, detail);
        Assert.Contains(hand.ToString(), detail);
        Assert.Contains(hand.ToString(), await OkAsync(Queue, $"flag={afk}")); // "hands" é número no afk_farm

        string[] decide = [$"flag={dump}", "decisao=acompanhar", "revisor=po", "motivo=padrao fraco, rever em 7 dias"];
        Assert.Contains("ENSAIO", await OkAsync(Decide, decide));
        await OkAsync(Decide, [.. decide, "confirmar=SIM"]);
        Assert.Contains("JA DECIDIDA", await OkAsync(Decide, [.. decide, "confirmar=SIM"]));
        Assert.Matches($@"\n +{dump} \| chip_dump_suspect[^\n]*acompanhar", await OkAsync(Queue));
        await OkAsync(Decide, $"flag={dump}", "decisao=improcedente", "revisor=po", "motivo=amigos jogando normalmente", "confirmar=SIM");
        Assert.DoesNotMatch($@"\n +{dump} \| chip_dump_suspect", await OkAsync(Queue));
        Assert.Contains("amigos jogando", await OkAsync(Queue, $"flag={dump}"));

        await RefusedAsync(Decide, "flag=999999999", "decisao=improcedente", "revisor=po", "motivo=nao existe esta flag", "confirmar=SIM");
        await RefusedAsync(Decide, $"flag={dump}", "decisao=banir", "revisor=po", "motivo=decisao que nao existe", "confirmar=SIM");
        Assert.Equal(2, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'flag_review' AND details->>'flag_id' = '{dump}'"));
        Assert.Equal(original, await db.ScalarAsync($"SELECT hashtext(details::text) FROM security_flags WHERE id = {dump}"));
    }

    // ------------------------------------------------------------------ apoio

    private static string[] Vars(string table, string user, long amount, string alert = "4404") =>
        [$"mesa={table}", $"conta={user}", $"valor={amount}", $"alerta={alert}", "operador=po", "motivo=prova do ajuste manual"];

    private async Task<string> OkAsync(string script, params string[] vars)
    {
        var (exit, text) = await RunAsync(script, vars);
        Assert.True(exit == 0, text);
        return text;
    }

    private async Task<string> RefusedAsync(string script, params string[] vars)
    {
        var (exit, text) = await RunAsync(script, vars);
        Assert.Equal(3, exit); // ON_ERROR_STOP: a transação morre com a sessão
        Assert.DoesNotContain("GRAVADO", text);
        return text;
    }

    private async Task<(long Exit, string Text)> RunAsync(string script, string[] vars)
    {
        var r = await fx.RunAsync(script, vars);
        output.WriteLine($"$ {script} {string.Join(' ', vars)}\n{r.Text}[saiu {r.Exit}]\n");
        return r;
    }

    /// <summary>Saldo, Σ ajustes da conta na mesa e quantos lançamentos de ajuste a mesa tem.</summary>
    private static async Task<(long Balance, long Adjusted, long Entries)> StateAsync(PgDatabase db, string user, string table) => (
        await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'"),
        await db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE user_id = '{user}' AND ref_id = '{table}' AND reason = 'admin_adjust'"),
        await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = '{table}' AND reason = 'admin_adjust'"));

    /// <summary>A conta da INV-02-LEDGER do servidor menos o que já foi ajustado à mão (04 A7.3, regra 3).</summary>
    private static async Task<long> PendingAsync(PgDatabase db, string table)
    {
        var audit = await db.Wallet.AuditTableAsync(table);
        return audit.LedgerNet - audit.EscrowTotal
            - await db.ScalarAsync($"SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = '{table}' AND reason = 'admin_adjust'");
    }

    private static async Task SeatAsync(PgDatabase db, string table, int seat, string user, long amount) =>
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(table, seat, "rookie", EscrowOwner.User(user), amount, $"k-{table}-{seat}"))).Ok);

    /// <summary>"a" recompra 100, o débito fica fora do escrow (bug injetado) e o boot seguinte dá o 4404 da mesa com 100.</summary>
    private async Task<(string A, string B)> RebuyLostAsync(PgDatabase db, string table)
    {
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        await SeatAsync(db, table, 0, a, 400);
        await SeatAsync(db, table, 1, b, 400);
        Assert.True((await db.Wallet.TopUpAsync(new TopUpRequest(table, 0, 100, $"rebuy:{table}"))).Ok);
        await db.ExecAsync($"UPDATE table_escrow SET stack = stack - 100 WHERE table_id = '{table}' AND seat = 0");
        var alerts = await RecoverAsync(db);
        Assert.Contains(alerts, m => m.StartsWith($"ALERTA INV-02 mesa {table}: 100 fichas para ajuste manual", StringComparison.Ordinal));
        return (a, b);
    }

    private async Task<List<string>> RecoverAsync(PgDatabase db)
    {
        var log = new ListLogger<EscrowRecoveryService>();
        await new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log).StartingAsync(CancellationToken.None);
        var alerts = log.Entries.Where(e => e.Level == LogLevel.Critical).Select(e => e.Message).ToList();
        alerts.ForEach(output.WriteLine);
        return alerts;
    }
}
