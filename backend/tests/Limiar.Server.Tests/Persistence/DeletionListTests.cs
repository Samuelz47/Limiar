using System.Diagnostics;
using System.Security.Cryptography;
using Limiar.Persistence;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Projections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// DEL-08 e P-541: um backup antigo é restaurado como manda o <c>infra/README.md</c> (<c>pg_dump -Fc</c>, <c>pg_restore</c> sem dono nem
/// ACL, <c>grants.sql</c>) e a lista do <c>export-deletions.sh</c> é reaplicada pelo <c>reapply-deletions.sh</c>. Os dois scripts são os de
/// verdade; só o <c>docker compose</c> é trocado por um que fala com o contêiner do teste.
/// </summary>
public sealed class DeletionListTests : IAsyncLifetime
{
    private const string OwnerPassword = "owner-test-0123456789", AppPassword = "app-test-0123456789";
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly string _dir = Directory.CreateTempSubdirectory("limiar-exclusoes-").FullName;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        foreach (var f in new[] { "roles.sql", "grants.sql" })
            await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(Infra, "postgres", f)), "/tmp/" + f);
        await PsqlAsync("postgres", "postgres", "-v", $"owner_pw={OwnerPassword}", "-v", $"app_pw={AppPassword}", "-f", "/tmp/roles.sql");
        await using (var ds = LimiarDbContext.CreateDataSource(For("limiar_owner", OwnerPassword)))
        await using (var db = new LimiarDbContext(LimiarDbContext.BuildOptions(ds)))
            await db.Database.MigrateAsync();
        await PsqlAsync("limiar_owner", "limiar", "-f", "/tmp/grants.sql");
        var compose = Path.Combine(_dir, "compose");
        await File.WriteAllTextAsync(compose, $"""
            #!/usr/bin/env bash
            [[ $1 == ps ]] && exit 0
            shift 3 # exec -T postgres
            exec docker exec -i {_container.Id} "$@"
            """);
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task DEL_08_restoring_an_old_backup_does_not_bring_deleted_accounts_back()
    {
        string gone, seated, stays, fake, after;
        var key = Hash();
        await using (var db = new PgDatabase(For("limiar_app", AppPassword)))
        {
            gone = await GuestAsync(db, key);
            seated = await GuestAsync(db, Hash());
            stays = await GuestAsync(db, Hash());
            fake = await GuestAsync(db, Hash());
            Assert.Equal(LedgerStatus.Ok, (await db.Ledger.BuyInAsync("mesa1", 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(seated)), 600, "buyin:mesa1")).Status);
            await ExecAsync("pg_dump", "-U", "postgres", "-d", "limiar", "-Fc", "--no-owner", "--no-acl", "-f", "/tmp/velho.dump");

            // Depois do dump: três exclusões, uma delas de uma conta que o dump nem conhece.
            await db.Ledger.CashOutAsync("mesa1", 0, 600, "cashout:mesa1");
            after = await GuestAsync(db, Hash());
            await Task.Delay(1_100); // a lista tem resolução de segundo
            foreach (var user in new[] { gone, seated, after }) await DeleteAsync(db, user);
        }

        var list = await ExportAsync();
        var lines = await File.ReadAllLinesAsync(list);
        Assert.EndsWith("linhas=3", lines[0]);
        Assert.Equal(new[] { gone, seated, after }.Order(), lines[1..].Select(l => l.Split(',')[0]).Order());
        // Um id que ninguém pediu, com data anterior ao uso da conta: a conferência o mostra e não o aplica.
        await File.WriteAllLinesAsync(list, [lines[0].Replace("linhas=3", "linhas=4"), .. lines[1..], $"{fake},2026-01-01T00:00:00Z"]);

        await RestoreAsync();
        await using (var db = new PgDatabase(For("limiar_app", AppPassword)))
        {
            Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM users WHERE status = 'active'")); // ressuscitaram
            var (exit, text) = await ScriptAsync("reapply-deletions.sh", list);
            Assert.True(exit == 0, text);
            Assert.Contains("CONFERENCIA: nada foi gravado", text);
            Assert.Contains($"{gone}", text);
            Assert.Matches($@"{fake} \|[^\n]*suspeita", text);
            Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM users WHERE status = 'active'"));

            for (var again = 0; again < 2; again++) // repetir não muda nada
            {
                (exit, text) = await ScriptAsync("reapply-deletions.sh", list, "--confirmar");
                Assert.True(exit == 0, text);
                Assert.Contains("GRAVADO", text);
            }
            Assert.Equal(1, await StatusAsync(db, gone, "deleted"));
            Assert.Equal(1, await StatusAsync(db, seated, "deleting")); // tinha ficha em mesa no backup: a api termina
            Assert.Equal(1, await StatusAsync(db, after, "deleted"));   // linha vazia: segue nas próximas listas
            Assert.Equal(1, await StatusAsync(db, stays, "active"));
            Assert.Equal(1, await StatusAsync(db, fake, "active"));
            Assert.Equal(RefreshStatus.Invalid, (await new PgAuthStore(db.DataSource).RotateRefreshAsync(key, Hash(), TimeSpan.FromDays(180))).Status);
            Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM wallets WHERE user_id = '{gone}'"));

            // A api abre: crash recovery e o passo 3.
            await new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), new ListLogger<EscrowRecoveryService>()).StartingAsync(CancellationToken.None);
            Assert.True(await new PgAccountStore(db.DataSource).FinalizeDeletionAsync(Guid.Parse(seated)));
            Assert.Equal(0, await db.ScalarAsync("SELECT COALESCE(SUM(delta), 0) FROM chip_ledger WHERE user_id IN (SELECT id FROM users WHERE status = 'deleted')"));
            Assert.Equal(await db.ChipsInSystemAsync(), await db.ScalarAsync("SELECT SUM(delta) FROM chip_ledger WHERE reason IN ('signup_grant', 'account_deleted')"));
        }
        // A lista seguinte continua com as três, e com as datas originais.
        Assert.Equal(lines[1..].Order(), (await File.ReadAllLinesAsync(await ExportAsync()))[1..].Order());
    }

    [Fact]
    public async Task A_copy_older_than_40_days_is_refused()
    {
        await using (var db = new PgDatabase(For("limiar_app", AppPassword))) await DeleteAsync(db, await GuestAsync(db, Hash()));
        var list = await ExportAsync();
        await using (var db = new PgDatabase(For("limiar_app", AppPassword))) await GuestAsync(db, Hash());
        await PsqlAsync("postgres", "limiar", "-c",
            "SET session_replication_role = replica; UPDATE users SET last_seen_at = now() - interval '41 days'; UPDATE chip_ledger SET created_at = now() - interval '41 days'");
        var (exit, text) = await ScriptAsync("reapply-deletions.sh", list, "--confirmar");
        Assert.NotEqual(0, exit);
        Assert.Contains("ha mais de 40 dias", text);
        Assert.DoesNotContain("GRAVADO", text);
    }

    /// <summary>
    /// P-572: o banco volta no tempo e a api sobe sozinha, como na cópia da hospedagem. O Program de verdade, como <c>limiar_app</c> e com o
    /// perfil de produção, não abre nem mexe no banco até a lista ser reaplicada e o operador liberar.
    /// </summary>
    [Fact]
    public async Task A_database_that_went_back_in_time_stays_closed_until_the_list_is_reapplied_and_the_operator_releases_it()
    {
        string gone, seated;
        await using (var db = new PgDatabase(For("limiar_app", AppPassword)))
        {
            gone = await GuestAsync(db, Hash());
            seated = await GuestAsync(db, Hash());
            Assert.Equal(LedgerStatus.Ok, (await db.Ledger.BuyInAsync("mesa1", 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(seated)), 600, "buyin:mesa1")).Status);
            await ExecAsync("pg_dump", "-U", "postgres", "-d", "limiar", "-Fc", "--no-owner", "--no-acl", "-f", "/tmp/velho.dump");
            await Task.Delay(1_100);
            await DeleteAsync(db, gone);
        }
        var list = await ExportAsync();
        await RestoreAsync();
        await AgeAsync("5 days");

        await using (var db = new PgDatabase(For("limiar_app", AppPassword)))
        {
            for (var again = 0; again < 2; again++) // o restart do compose tenta de novo
            {
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(StartApiAsync);
                Assert.Contains("release-restore-hold.sh", refused.Message);
            }
            Assert.Equal(1, await StatusAsync(db, gone, "active"));                     // ressuscitou, mas ninguém entra
            Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM table_escrow")); // nem o crash recovery rodou
            Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM server_heartbeat WHERE beat_at < now() - interval '4 days'"));

            var dir = Path.Combine(_dir, "preso");
            var (exit, text) = await RunAsync("export-deletions.sh", [], new() { ["BACKUP_ALLOW_LOCAL_ONLY"] = "1", ["BACKUP_DIR"] = dir, ["BACKUP_RCLONE_REMOTE"] = "" });
            Assert.True(exit != 0 && text.Contains("trava de restauração fechada (old)"), text); // sairia velha, com a data de hoje
            Assert.Empty(Directory.GetFiles(dir, "*.csv", SearchOption.AllDirectories));

            string[] release = ["restaurado", "--operador", "po", "--motivo", "cópia d'água da hospedagem"];
            (exit, text) = await ScriptAsync("release-restore-hold.sh", release);
            Assert.True(exit != 0 && text.Contains("ainda não foi reaplicada"), text);
            (exit, text) = await ScriptAsync("reapply-deletions.sh", list); // só a conferência: não conta
            Assert.True(exit == 0, text);
            (exit, text) = await ScriptAsync("release-restore-hold.sh", release);
            Assert.True(exit != 0 && text.Contains("ainda não foi reaplicada"), text);

            (exit, text) = await ScriptAsync("reapply-deletions.sh", list, "--confirmar");
            Assert.True(exit == 0, text);
            await Assert.ThrowsAsync<InvalidOperationException>(StartApiAsync); // reaplicar não é liberar
            (exit, text) = await ScriptAsync("release-restore-hold.sh", release);
            Assert.True(exit == 0 && text.Contains("LIBERADA"), text);

            await StartApiAsync();
            Assert.Equal(1, await StatusAsync(db, gone, "deleted"));
            Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
            await using (var owner = new PgDatabase(For("limiar_owner", OwnerPassword)))
                Assert.Equal(1, await owner.ScalarAsync(
                    "SELECT count(*) FROM restore_releases WHERE kind = 'restaurado' AND operator = 'po' AND reason = 'cópia d''água da hospedagem' " +
                    "AND previous_beat < now() - interval '4 days' AND reapplied_at IS NOT NULL AND reapplied_list_at > previous_beat AND NOT lists_checked AND NOT forced"));

            // A liberação valeu uma vez: outra volta no tempo prende de novo.
            await AgeAsync("61 minutes");
            await Assert.ThrowsAsync<InvalidOperationException>(StartApiAsync);
            (exit, text) = await ScriptAsync("release-restore-hold.sh", release);
            Assert.True(exit != 0 && text.Contains("ainda não foi reaplicada"), text);
            (exit, text) = await ScriptAsync("release-restore-hold.sh", "parada", "--operador", "po", "--motivo", "manutenção longa", "--sem-conferir");
            Assert.True(exit == 0, text);
            await StartApiAsync();
        }
    }

    /// <summary>
    /// SEC-R572-01: a lista anterior à última batida não traz ninguém que excluiu a conta depois da cópia, e uma reaplicação antiga pode ter
    /// vindo dentro da própria cópia. SEC-R572-06: sem a marca, a reaplicação a recria velha e o caminho segue.
    /// </summary>
    [Fact]
    public async Task Releasing_a_restored_database_needs_a_recent_reapplication_of_a_list_newer_than_the_last_beat()
    {
        string[] release = ["restaurado", "--operador", "po", "--motivo", "cópia da hospedagem"];
        await using var db = new PgDatabase(For("limiar_app", AppPassword));
        await using var owner = new PgDatabase(For("limiar_owner", OwnerPassword));
        await GuestAsync(db, Hash());
        var fresh = await ExportAsync();
        var stale = Path.Combine(_dir, "velha.csv");
        await File.WriteAllTextAsync(stale, $"# limiar-exclusoes v1 gerada={DateTime.UtcNow.AddDays(-5).AddMinutes(-30):yyyy-MM-ddTHH:mm:ssZ} linhas=0\n");
        await AgeAsync("5 days");

        // Lista de 30 min antes da batida: recusa, e a saída explícita fica registrada.
        await OkAsync("reapply-deletions.sh", stale, "--confirmar");
        await RefusedAsync("anterior a ultima batida", release);
        await RefusedAsync("--sem-lista-mais-nova", release);
        await OkAsync("release-restore-hold.sh", [.. release, "--sem-lista-mais-nova"]);
        Assert.Equal(1, await owner.ScalarAsync("SELECT count(*) FROM restore_releases WHERE forced AND reapplied_list_at < previous_beat"));

        // A lista certa, mas reaplicada há mais de 24 h; reaplicar de novo resolve, e repetir a velha não piora.
        await AgeAsync("5 days");
        await OkAsync("reapply-deletions.sh", fresh, "--confirmar");
        await owner.ExecAsync("UPDATE server_heartbeat SET reapplied_at = now() - interval '25 hours'");
        await RefusedAsync("ha mais de 24 horas", release);
        await RefusedAsync("ha mais de 24 horas", [.. release, "--sem-lista-mais-nova"]);
        await OkAsync("reapply-deletions.sh", fresh, "--confirmar");
        await OkAsync("reapply-deletions.sh", stale, "--confirmar");
        await OkAsync("release-restore-hold.sh", release);

        // Sem a marca: só pelo caminho da restauração.
        await owner.ExecAsync("DELETE FROM server_heartbeat");
        await Assert.ThrowsAsync<InvalidOperationException>(StartApiAsync);
        await RefusedAsync("trate como restaurado", "parada", "--operador", "po", "--motivo", "manutenção longa", "--sem-conferir");
        await RefusedAsync("ainda não foi reaplicada", release);
        await OkAsync("reapply-deletions.sh", fresh, "--confirmar");
        await Assert.ThrowsAsync<InvalidOperationException>(StartApiAsync); // recriada velha: segue presa
        await OkAsync("release-restore-hold.sh", release);
        await StartApiAsync();

        // SEC-R572-07: a regra dos 40 dias vale também para a api que "só ficou parada".
        await AgeAsync("41 days");
        await RefusedAsync("ha mais de 40 dias", "parada", "--operador", "po", "--motivo", "manutenção longa", "--sem-conferir");

        // SEC-R572-09: sem lista nenhuma, só com a saída explícita, dentro dos 40 dias, com ou sem a marca.
        await RefusedAsync("ha mais de 40 dias", [.. release, "--sem-lista-mais-nova"]);
        await AgeAsync("5 days");
        await RefusedAsync("ainda não foi reaplicada", release);
        await OkAsync("release-restore-hold.sh", [.. release, "--sem-lista-mais-nova"]);
        await owner.ExecAsync("DELETE FROM server_heartbeat");
        await OkAsync("release-restore-hold.sh", [.. release, "--sem-lista-mais-nova"]);
        Assert.Equal(2, await owner.ScalarAsync("SELECT count(*) FROM restore_releases WHERE forced AND NOT lists_checked AND reapplied_at IS NULL AND reapplied_list_at IS NULL"));
        await StartApiAsync();

        async Task OkAsync(string script, params string[] args)
        {
            var (exit, text) = await ScriptAsync(script, args);
            Assert.True(exit == 0, text);
        }
        async Task RefusedAsync(string why, params string[] args)
        {
            var (exit, text) = await ScriptAsync("release-restore-hold.sh", args);
            Assert.True(exit != 0 && text.Contains("RECUSADO") && text.Contains(why) && !text.Contains("LIBERADA"), text);
        }
    }

    /// <summary>
    /// SEC-R572-08: com o <c>psql</c> de verdade, uma linha <c>\!</c> numa lista de mais de 1 MB executaria um comando no contêiner, até na
    /// conferência. A lista é recusada antes.
    /// </summary>
    [Fact]
    public async Task A_big_list_with_a_shell_command_runs_nothing()
    {
        var hostile = Path.Combine(_dir, "hostil.csv");
        await File.WriteAllLinesAsync(hostile,
        [
            "# limiar-exclusoes v1 gerada=2026-12-03T10:00:00Z linhas=40000", "\\! touch /tmp/executou",
            .. Enumerable.Range(0, 40_000).Select(_ => $"{Guid.NewGuid()},2026-12-01T10:00:00Z"),
        ]);
        Assert.True(new FileInfo(hostile).Length > 1 << 20);
        foreach (string[] args in new string[][] { [hostile], [hostile, "--confirmar"] })
        {
            var (exit, text) = await ScriptAsync("reapply-deletions.sh", args);
            Assert.True(exit == 2 && text.Contains("fora do formato"), text);
        }
        Assert.NotEqual(0, (await _container.ExecAsync(["test", "-e", "/tmp/executou"])).ExitCode);
    }

    /// <summary>SEC-R572-03: banco sem nenhuma conta não manda para fora uma lista vazia com a data de hoje.</summary>
    [Fact]
    public async Task A_database_without_accounts_exports_no_list()
    {
        var dir = Path.Combine(_dir, "vazio");
        var (exit, text) = await RunAsync("export-deletions.sh", [], new() { ["BACKUP_ALLOW_LOCAL_ONLY"] = "1", ["BACKUP_DIR"] = dir, ["BACKUP_RCLONE_REMOTE"] = "" });
        Assert.True(exit == 0 && text.Contains("banco sem nenhuma conta"), text);
        Assert.Empty(Directory.GetFiles(dir, "*.csv", SearchOption.AllDirectories));
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Sobe e desce a api inteira, com o perfil de produção do compose.</summary>
    private async Task StartApiAsync()
    {
        await using var api = new ProductionProfileFactory(For("limiar_app", AppPassword));
        using var client = api.CreateClient();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    private sealed class ProductionProfileFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("Jwt:Key", "test-key-test-key-test-key-test-key-1234");
            builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
            builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
            builder.UseSetting("ConnectionStrings:Limiar", connectionString);
            builder.UseSetting("Persistence:EnforceProductionProfile", "true");
        }
    }

    private Task AgeAsync(string age) => PsqlAsync("limiar_owner", "limiar", "-c", $"UPDATE server_heartbeat SET beat_at = now() - interval '{age}'");

    private static byte[] Hash() => RandomNumberGenerator.GetBytes(32);

    private static async Task<string> GuestAsync(PgDatabase db, byte[] refresh) => (await new PgAuthStore(db.DataSource).CreateGuestAsync(
        new GuestSignup(Hash(), Hash(), Hash(), "Veloz_Lobo_123", 2_000, 3, TimeSpan.FromHours(24), refresh, TimeSpan.FromDays(180)))).UserId.ToString();

    private static async Task DeleteAsync(PgDatabase db, string user)
    {
        await db.ExecAsync($"SELECT limiar_request_deletion('{user}', 'app', NULL, NULL)");
        Assert.True(await new PgAccountStore(db.DataSource).FinalizeDeletionAsync(Guid.Parse(user)));
    }

    private static Task<long> StatusAsync(PgDatabase db, string user, string status) =>
        db.ScalarAsync($"SELECT count(*) FROM users WHERE id = '{user}' AND status = '{status}'");

    private async Task RestoreAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await PsqlAsync("postgres", "postgres", "-c", "DROP DATABASE limiar WITH (FORCE)");
        await PsqlAsync("postgres", "postgres", "-c", "CREATE DATABASE limiar OWNER limiar_owner ENCODING 'UTF8'");
        await PsqlAsync("postgres", "limiar", "-c", "GRANT ALL ON SCHEMA public TO limiar_owner; GRANT USAGE ON SCHEMA public TO limiar_app");
        await ExecAsync("pg_restore", "-U", "postgres", "-d", "limiar", "--no-owner", "--no-acl", "--role=limiar_owner", "--exit-on-error", "/tmp/velho.dump");
        await PsqlAsync("limiar_owner", "limiar", "-f", "/tmp/grants.sql");
    }

    private async Task<string> ExportAsync()
    {
        var dir = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        var (exit, text) = await RunAsync("export-deletions.sh", [], new() { ["BACKUP_ALLOW_LOCAL_ONLY"] = "1", ["BACKUP_DIR"] = dir, ["BACKUP_RCLONE_REMOTE"] = "" });
        Assert.True(exit == 0, text);
        return Assert.Single(Directory.GetFiles(Path.Combine(dir, "exclusoes"), "exclusoes-*.csv"));
    }

    private Task<(int Exit, string Text)> ScriptAsync(string script, params string[] args) => RunAsync(script, args, []);

    private async Task<(int Exit, string Text)> RunAsync(string script, string[] args, Dictionary<string, string> env)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(Infra, "backup", script));
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["COMPOSE_CMD"] = "bash " + Path.Combine(_dir, "compose");
        foreach (var (k, v) in env) start.Environment[k] = v;
        using var p = Process.Start(start)!;
        var (output, error) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        await p.WaitForExitAsync();
        return (p.ExitCode, await output + await error);
    }

    private string For(string user, string password) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = "limiar", Username = user, Password = password }.ConnectionString;

    private Task PsqlAsync(string user, string database, params string[] args) =>
        ExecAsync(["psql", "-X", "-q", "-v", "ON_ERROR_STOP=1", "-U", user, "-d", database, .. args]);

    private async Task ExecAsync(params string[] command)
    {
        var r = await _container.ExecAsync(command);
        Assert.True(r.ExitCode == 0, r.Stderr);
    }

    private static string Infra
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "infra", "postgres", "roles.sql"))) return Path.Combine(d.FullName, "infra");
            throw new DirectoryNotFoundException("infra/postgres/roles.sql não encontrado acima de " + AppContext.BaseDirectory);
        }
    }
}
