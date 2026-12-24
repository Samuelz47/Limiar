using System.Security.Cryptography;
using Limiar.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// P-509: <c>conta-suspender.sql</c>, <c>conta-reativar.sql</c> e <c>conta-situacao.sql</c> (roteiro
/// <c>docs/release/ajuste-manual-de-fichas.md</c> §11) no PostgreSQL real, com o refresh do servidor (<see cref="PgAuthStore"/>).
/// </summary>
public sealed class AccountSuspensionSqlTests(ManualAdjustFixture fx, ITestOutputHelper output) : IClassFixture<ManualAdjustFixture>
{
    private const string Suspend = "conta-suspender.sql", Restore = "conta-reativar.sql", Status = "conta-situacao.sql",
        Decide = "fila-anti-abuso-decidir.sql", Queue = "fila-anti-abuso.sql";
    private static readonly TimeSpan Life = TimeSpan.FromDays(180);

    /// <summary>Suspende quem está sentado: ficha e escrow não mudam, o cash-out funciona, o refresh dá banned. Reativar devolve a chave.</summary>
    [Fact]
    public async Task Suspension_keeps_the_chips_blocks_the_refresh_and_is_undone()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var auth = new PgAuthStore(db.DataSource);
        var (user, token, _) = await GuestAsync(auth);
        var other = (await GuestAsync(auth)).User;
        var flag = await DumpFlagAsync(db, user, other);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("msusp", 0, "rookie", EscrowOwner.User(user), 400, "k-msusp"))).Ok);
        await DecideAsync(flag, "procedente");
        string[] args = [$"conta={user}", $"flag={flag}", "revisor=po", "motivo=entrega de fichas conferida nas maos"];

        Assert.Contains("ENSAIO: nada foi gravado", await OkAsync(Suspend, args));
        Assert.Equal("active", await StatusAsync(db, user));

        var ledger = await db.ScalarAsync("SELECT count(*) FROM chip_ledger");
        Assert.Contains("SUSPENSA: conta", await OkAsync(Suspend, [.. args, "confirmar=SIM"]));
        Assert.Equal("banned", await StatusAsync(db, user));
        Assert.Contains("JA SUSPENSA", await OkAsync(Suspend, [.. args, "confirmar=SIM"]));
        Assert.Equal(1, await RecordsAsync(db, user));
        Assert.Equal(ledger, await db.ScalarAsync("SELECT count(*) FROM chip_ledger"));
        Assert.Equal(1_600, await db.Wallet.GetBalanceAsync(user));
        Assert.Equal(1, await LiveKeysAsync(db, user)); // o SQL não revoga: o 403 depende disso

        // O registro não entra na fila nem muda a decisão.
        Assert.DoesNotMatch($@"\n +{flag} \|", await QueryAsync(Queue));
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE user_id = '{user}' AND kind NOT IN ('flag_review', 'chip_dump_suspect')"));

        // Sentado: a saída da mesa devolve as fichas à carteira da conta suspensa.
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("msusp", 0, 400, "cashout:msusp:0:1"))).Ok);
        Assert.Equal(2_000, await db.Wallet.GetBalanceAsync(user));

        Assert.Equal(RefreshStatus.Banned, (await auth.RotateRefreshAsync(token, Hash(), Life)).Status);
        Assert.Contains("suspender", await QueryAsync(Status, $"conta={user}"));

        string[] restore = [$"conta={user}", "revisor=po", "motivo=contestacao aceita pelo PO"];
        Assert.Contains("ENSAIO: nada foi gravado", await OkAsync(Restore, restore));
        Assert.Equal("banned", await StatusAsync(db, user));
        Assert.Contains("1 chave(s) valida(s)", await OkAsync(Restore, [.. restore, "confirmar=SIM"]));
        Assert.Contains("JA ATIVA", await OkAsync(Restore, [.. restore, "confirmar=SIM"]));
        Assert.Equal(2, await RecordsAsync(db, user));
        Assert.Equal(2_000, await db.Wallet.GetBalanceAsync(user));
        Assert.Equal(RefreshStatus.Rotated, (await auth.RotateRefreshAsync(token, Hash(), Life)).Status);
    }

    /// <summary>
    /// P-565: o app que fecha e abre depois do aviso continua recebendo a recusa de suspensão (antes, a 2ª vez já era reuso, 401), e
    /// reativar o devolve à mesma conta. P-566 (b), que aguarda o PO: o mesmo aparelho ainda cria conta nova, sem bônus.
    /// </summary>
    [Fact]
    public async Task The_notice_repeats_the_account_comes_back_and_the_same_device_still_gets_a_new_account()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var auth = new PgAuthStore(db.DataSource);
        var (user, token, device) = await GuestAsync(auth);
        var flag = await DumpFlagAsync(db, user, (await GuestAsync(auth)).User);
        await DecideAsync(flag, "procedente");
        await OkAsync(Suspend, $"conta={user}", $"flag={flag}", "revisor=po", "motivo=entrega de fichas conferida", "confirmar=SIM");

        for (var i = 0; i < 3; i++) Assert.Equal(RefreshStatus.Banned, (await auth.RotateRefreshAsync(token, Hash(), Life)).Status);
        Assert.Matches(@"viu_o_aviso_em *\n[-+]+\n[^\n]*\| +1 \| 20", await QueryAsync(Status, $"conta={user}")); // uma chave, e quando viu o aviso
        var again = await auth.CreateGuestAsync(Signup(device, Hash()));
        Assert.Equal((GuestSignupStatus.Created, 0L), (again.Status, again.Balance));
        Assert.Matches($@"{again.UserId} \|[^\n]*\| t +\| f", await QueryAsync(Status, $"conta={user}")); // S2: mesmo aparelho

        await OkAsync(Restore, $"conta={user}", "revisor=po", "motivo=contestacao aceita", "confirmar=SIM");
        var back = await auth.RotateRefreshAsync(token, Hash(), Life);
        Assert.Equal((RefreshStatus.Rotated, user), (back.Status, back.UserId.ToString()));
    }

    /// <summary>Reativar só devolve a chave que caiu pela suspensão; a que caiu por roubo (reuso) ou rotação continua morta.</summary>
    [Fact]
    public async Task Restore_never_revives_a_key_revoked_for_another_reason()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var auth = new PgAuthStore(db.DataSource);
        var (user, first, _) = await GuestAsync(auth);
        var second = Hash();
        Assert.Equal(RefreshStatus.Rotated, (await auth.RotateRefreshAsync(first, second, Life)).Status);
        await db.ExecAsync($"UPDATE refresh_tokens SET revoked_at = now() - interval '2 minutes' WHERE user_id = '{user}' AND revoked_reason = 'rotated'");
        Assert.Equal(RefreshStatus.ReuseDetected, (await auth.RotateRefreshAsync(first, Hash(), Life)).Status);
        var flag = await DumpFlagAsync(db, user, (await GuestAsync(auth)).User);
        await DecideAsync(flag, "procedente");
        await OkAsync(Suspend, $"conta={user}", $"flag={flag}", "revisor=po", "motivo=entrega de fichas conferida", "confirmar=SIM");
        Assert.Contains("0 chave(s)", await OkAsync(Restore, $"conta={user}", "revisor=po", "motivo=contestacao aceita", "confirmar=SIM"));
        Assert.Equal(0, await LiveKeysAsync(db, user));
    }

    [Fact]
    public async Task Refusals_write_nothing()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var auth = new PgAuthStore(db.DataSource);
        var a = (await GuestAsync(auth)).User;
        var b = (await GuestAsync(auth)).User;
        var outsider = (await GuestAsync(auth)).User;
        var flag = await DumpFlagAsync(db, a, b);
        await db.ExecAsync($$"""
            INSERT INTO security_flags (user_id, kind, details)
            VALUES ('{{a}}', 'ssv_invalid', '{"subject":"refused:{{a}}","source":"refused","callbackUserId":"{{a}}","count":9}')
            """);
        var ssv = await db.ScalarAsync($"SELECT id FROM security_flags WHERE user_id = '{a}' AND kind = 'ssv_invalid'");
        string[] Vars(string user, long f, string reason = "entrega de fichas conferida") =>
            [$"conta={user}", $"flag={f}", "revisor=po", $"motivo={reason}", "confirmar=SIM"];

        await RefusedAsync(Suspend, "so suspende com", Vars(a, flag)); // sem decisão
        await DecideAsync(flag, "acompanhar");
        await RefusedAsync(Suspend, "so suspende com", Vars(a, flag));
        await DecideAsync(flag, "procedente");
        await DecideAsync(ssv, "procedente");
        await RefusedAsync(Suspend, "ssv_invalid sozinha", Vars(a, ssv));
        await RefusedAsync(Suspend, "nao cita a conta", Vars(outsider, flag));
        await RefusedAsync(Suspend, "nao ha flag", Vars(a, 999_999_999));
        await RefusedAsync(Suspend, "10 a 500", Vars(a, flag, "curto"));
        await RefusedAsync(Suspend, "uuid", "conta=abc", $"flag={flag}", "revisor=po", "motivo=entrega de fichas", "confirmar=SIM");
        await RefusedAsync(Suspend, "uuid", "confirmar=SIM");

        // SEC-R229-01: lista fechada de tipos. Pedir reembolso nunca suspende a conta (02 §8.7), nem um tipo que ainda não existe.
        foreach (var kind in new[] { "refund_abuse", "tipo_novo" })
        {
            var id = await FlagAsync(db, kind, a, b);
            await DecideAsync(id, "procedente");
            await RefusedAsync(Suspend, $"flag do tipo {kind} nao suspende", Vars(a, id));
        }

        // Aceitas com aviso: sozinhas nunca suspendem (ensaio, nada gravado).
        foreach (var (kind, warns) in new[] { ("soft_play_suspect", true), ("guest_farm", true), ("afk_farm", false), ("purchase_transfer_suspect", false) })
        {
            var id = await FlagAsync(db, kind, a, b);
            await DecideAsync(id, "procedente");
            var text = await OkAsync(Suspend, Vars(a, id)[..^1]);
            Assert.Contains("ENSAIO: nada foi gravado", text);
            Assert.Equal(warns, text.Contains("sozinha nunca suspende", StringComparison.Ordinal));
        }

        // A api (limiar_app) não suspende nem reativa, nem por fora do script.
        var asApp = await fx.RunAsync(Suspend, Vars(a, flag));
        Assert.Equal(3, asApp.Exit);
        Assert.Contains("rode com limdono", asApp.Text);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{a}'"));
        Assert.Equal(0, await RecordsAsync(db, a));
        Assert.Equal("active", await StatusAsync(db, a));

        // B também é citado pela flag: quem recebeu pode ser suspenso. Reativar exige o registro da suspensão.
        await OkAsync(Suspend, Vars(b, flag));
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{outsider}'");
        await RefusedAsync(Restore, "nao ha registro de suspensao", $"conta={outsider}", "revisor=po", "motivo=contestacao aceita", "confirmar=SIM");
        Assert.Equal("banned", await StatusAsync(db, outsider));
    }

    // ------------------------------------------------------------------ apoio

    private static byte[] Hash() => RandomNumberGenerator.GetBytes(32);

    private static GuestSignup Signup(byte[] device, byte[] refresh) =>
        new(device, Hash(), Hash(), "Lobo_Teste", 2_000, 3, TimeSpan.FromHours(24), refresh, Life);

    private static async Task<(string User, byte[] Token, byte[] Device)> GuestAsync(PgAuthStore auth)
    {
        var (token, device) = (Hash(), Hash());
        return ((await auth.CreateGuestAsync(Signup(device, token))).UserId.ToString(), token, device);
    }

    private static Task<long> DumpFlagAsync(PgDatabase db, string from, string to) => FlagAsync(db, "chip_dump_suspect", from, to);

    private static async Task<long> FlagAsync(PgDatabase db, string kind, string from, string to)
    {
        await db.ExecAsync($$"""
            INSERT INTO security_flags (user_id, kind, details)
            VALUES ('{{from}}', '{{kind}}', '{"subject":"x","from":"{{from}}","to":"{{to}}","folds":6}')
            """);
        return await db.ScalarAsync($"SELECT max(id) FROM security_flags WHERE user_id = '{from}'");
    }

    private async Task DecideAsync(long flag, string decision) =>
        await QueryAsync(Decide, $"flag={flag}", $"decisao={decision}", "revisor=po", $"motivo=decisao {decision} do teste", "confirmar=SIM");

    private static async Task<string> StatusAsync(PgDatabase db, string user) =>
        await db.ScalarAsync($"SELECT (status = 'banned')::int FROM users WHERE id = '{user}'") == 1 ? "banned" : "active";

    private static Task<long> LiveKeysAsync(PgDatabase db, string user) =>
        db.ScalarAsync($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{user}' AND revoked_at IS NULL");

    private static Task<long> RecordsAsync(PgDatabase db, string user) =>
        db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE details->>'acao' IN ('suspender', 'reativar') AND details->>'conta' = '{user}'");

    private async Task<string> QueryAsync(string script, params string[] vars) => Checked(await fx.RunAsync(script, vars));

    private async Task<string> OkAsync(string script, params string[] vars) => Checked(await fx.RunAsOwnerAsync(script, vars));

    private string Checked((long Exit, string Text) r)
    {
        output.WriteLine(r.Text);
        Assert.True(r.Exit == 0, r.Text);
        return r.Text;
    }

    private async Task RefusedAsync(string script, string message, params string[] vars)
    {
        var (exit, text) = await fx.RunAsOwnerAsync(script, vars);
        output.WriteLine(text);
        Assert.Equal(3, exit);
        Assert.Contains(message, text);
        Assert.DoesNotContain("GRAVADO", text);
    }
}
