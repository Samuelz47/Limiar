using System.Security.Cryptography;
using Limiar.Persistence;
using Limiar.Server.Tests.Persistence;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do #229 (D-179): suspender e reativar (<c>docs/qa/conta-*.sql</c>) contra o servidor renovando o acesso da mesma conta,
/// e texto hostil nos parâmetros.
/// </summary>
public sealed class Review229SecurityTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>
{
    private static readonly TimeSpan Life = TimeSpan.FromDays(180);

    /// <summary>
    /// Suspender e reativar com renovações em paralelo: nenhum comando trava nem falha, nenhuma ficha muda, conta suspensa nunca
    /// renova depois do comando, e sempre sobra no máximo uma chave viva (a reativação não multiplica acessos).
    /// </summary>
    [Fact]
    public async Task Suspend_and_restore_race_with_refreshes_without_extra_keys_or_chips()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var auth = new PgAuthStore(db.DataSource);
        var token = Hash();
        var user = (await auth.CreateGuestAsync(new GuestSignup(Hash(), Hash(), Hash(), "Lobo_Teste", 2_000, 3, TimeSpan.FromHours(24), token, Life))).UserId.ToString();
        var flag = await ProcedenteAsync(db, user);

        for (var round = 0; round < 6; round++)
        {
            var next = Hash();
            var suspend = OwnerAsync("conta-suspender.sql", $"conta={user}", $"flag={flag}", "revisor=po", "motivo=entrega de fichas conferida", "confirmar=SIM");
            var refresh = Task.Run(async () => { await Task.Delay(round * 40); return await auth.RotateRefreshAsync(token, next, Life); });
            await Task.WhenAll(suspend, refresh);
            if ((await refresh).Status == RefreshStatus.Rotated) token = next;
            else Assert.Equal(RefreshStatus.Banned, (await refresh).Status);

            Assert.NotEqual(RefreshStatus.Rotated, (await auth.RotateRefreshAsync(token, Hash(), Life)).Status);
            await OwnerAsync("conta-reativar.sql", $"conta={user}", "revisor=po", "motivo=contestacao aceita", "confirmar=SIM");
            Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{user}' AND revoked_at IS NULL"));
            next = Hash();
            Assert.Equal(RefreshStatus.Rotated, (await auth.RotateRefreshAsync(token, next, Life)).Status);
            token = next;
        }
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE user_id = '{user}'"));
        Assert.Equal(2_000, await db.Wallet.GetBalanceAsync(user));
    }

    [Fact]
    public async Task Hostile_text_is_data()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var auth = new PgAuthStore(db.DataSource);
        var user = (await auth.CreateGuestAsync(new GuestSignup(Hash(), Hash(), Hash(), "Lobo_Teste", 2_000, 3, TimeSpan.FromHours(24), Hash(), Life))).UserId.ToString();
        var flag = await ProcedenteAsync(db, user);
        const string hostile = "x\"); DROP TABLE users; -- $suspender$ :conta \\! id";
        await OwnerAsync("conta-suspender.sql", $"conta={user}", $"flag={flag}", "revisor=po", $"motivo={hostile}", "confirmar=SIM");
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE details->>'acao' = 'suspender' AND details->>'motivo' = $q${hostile}$q$ AND user_id = '{user}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM users WHERE id = '{user}' AND status = 'banned'"));
        // Conta hostil não chega ao banco nem ao shell do psql.
        var (exit, _) = await fx.RunAsOwnerAsync("conta-suspender.sql", "conta=00000000-0000-0000-0000-000000000000 OR true", $"flag={flag}", "revisor=po", "motivo=entrega de fichas", "confirmar=SIM");
        Assert.Equal(3, exit);
    }

    private static byte[] Hash() => RandomNumberGenerator.GetBytes(32);

    private static async Task<long> ProcedenteAsync(PgDatabase db, string user)
    {
        await db.ExecAsync($$"""INSERT INTO security_flags (user_id, kind, details) VALUES ('{{user}}', 'chip_dump_suspect', '{"from":"{{user}}","folds":6}')""");
        var flag = await db.ScalarAsync($"SELECT max(id) FROM security_flags WHERE user_id = '{user}'");
        await db.ExecAsync($$"""INSERT INTO security_flags (user_id, kind, details) VALUES ('{{user}}', 'flag_review', '{"flag_id":{{flag}},"decisao":"procedente"}')""");
        return flag;
    }

    private async Task OwnerAsync(string script, params string[] vars)
    {
        var (exit, text) = await fx.RunAsOwnerAsync(script, vars);
        Assert.True(exit == 0, text);
    }
}
