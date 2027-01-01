using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Limiar.Engine.Hand;
using Limiar.Server.Api;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Integration;

/// <summary>M4-T27 (P-150) e M4-T29 (P-192, P-204): <c>GET /admin/integrity</c> (03 §7; 04 A7.4): só do próprio container, só contadores.</summary>
public sealed class AdminIntegrityTests
{
    private static Task<HttpResponseMessage> GetAsync(AppHost host) => host.CreateClient().GetAsync("/admin/integrity");

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("2001:db8::1")]
    [InlineData("172.32.0.1")]
    [InlineData("172.18.0.5")] // rede do Docker (P-690)
    [InlineData("10.0.0.7")]
    [InlineData("192.168.0.9")]
    [InlineData("::ffff:10.89.10.11")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    public async Task Integrity_refuses_external_origin_with_404_and_no_body(string ip)
    {
        await using var host = new AppHost(remoteIp: IPAddress.Parse(ip));
        var res = await GetAsync(host);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Empty(await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Integrity_refuses_unknown_origin()
    {
        await using var host = new AppHost();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(host)).StatusCode);
    }

    [Fact]
    public async Task Integrity_refuses_other_verbs()
    {
        await using var host = new AppHost(remoteIp: IPAddress.Loopback);
        var res = await host.CreateClient().PostAsync("/admin/integrity", null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, res.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")] // como o Kestrel vê o IPv4 num socket de duas pilhas
    public async Task Integrity_loopback_gets_all_counters_at_zero_on_a_clean_server(string ip)
    {
        await using var host = new AppHost(remoteIp: IPAddress.Parse(ip));
        var res = await GetAsync(host);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var snap = await res.Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(snap);
        Assert.Equal(new IntegritySnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, false, 0, host.Matchmaker.StartedAtMs, 0, 0, false, 0), snap);
    }

    /// <summary>
    /// A resposta só tem os contadores de A7.4 (nomes fixos que o monitor lê), o acumulado do gatilho 1 (P-192) e a hora do
    /// boot (P-204), nenhum dado de jogador ou mesa.
    /// </summary>
    [Fact]
    public async Task Integrity_body_has_only_the_A74_counters()
    {
        await using var host = new AppHost(remoteIp: IPAddress.Loopback);
        var c = await host.ConnectAsync("alice-secret-user");
        Assert.True((await c.JoinAsync()).Ok);
        await host.SettleAsync();
        var raw = await (await GetAsync(host)).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
        Assert.Equal(
            new[] { "bootedAtMs", "cashOutRefusals", "cashOutReplays", "conservationViolations", "conservationViolationsActiveTables",
                    "draining", "ledgerViolations", "longHeldSeats", "privateBankNetToday", "privateTables", "privateTablesStopped",
                    "quarantinedSeats", "retainedSeats", "suspendedTables", "uncertainBuyIns", "uncertainRebuys" },
            names);
        Assert.DoesNotContain("alice", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(host.Table.TableId, raw, StringComparison.Ordinal);
    }

    /// <summary>Violação injetada (INV02-R1): depois da suspensão a rota devolve <c>suspendedTables = 1</c>.</summary>
    [Fact]
    public async Task Integrity_reports_the_suspension_after_an_injected_violation()
    {
        await using var host = new AppHost(seed: 5, remoteIp: IPAddress.Loopback);
        var clients = new List<GameClient>();
        for (var i = 0; i < 4; i++)
        {
            var c = await host.ConnectAsync($"u{i}");
            c.Hold = true; // a mesa para na 1ª vez de aposta
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        await host.RunUntilAsync(() => host.Table.Actor.Current.State.Hand?.Phase == HandPhase.Betting);

        var before = await (await GetAsync(host)).Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(0, before!.SuspendedTables);

        var actor = host.Table.Actor;
        await actor.InvokeAsync(current =>
        {
            var hand = current.State.Hand!;
            var (seat, player) = hand.Players.First(p => !p.Value.Folded);
            var state = current.State with { Hand = hand with { Players = hand.Players.SetItem(seat, player with { Stack = player.Stack + 10 }) } };
            typeof(TableActor).GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(actor, current with { State = state });
            return 0;
        });
        foreach (var c in clients) c.StartPlaying();

        // O contador da mesa aparece enquanto ela existe; depois da suspensão o do Matchmaker fica.
        await host.RunUntilAsync(() => host.Matchmaker.SuspendedTables > 0);
        var during = await (await GetAsync(host)).Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(1, during!.SuspendedTables);
        Assert.True(during.ConservationViolations >= 1);
        await host.RunUntilAsync(() => host.Tables.Tables.Count == 0);
        var after = await (await GetAsync(host)).Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(1, after!.SuspendedTables);
        Assert.Equal(0, after.ConservationViolationsActiveTables); // a mesa sumiu: o total por mesa ativa cai...
        Assert.True(after.ConservationViolations >= during.ConservationViolations); // ...e o acumulado do gatilho 1 (P-192) fica
        Assert.Equal(during.BootedAtMs, after.BootedAtMs); // mesmo processo
        Assert.Equal(0, after.CashOutRefusals);
        Assert.Equal(0, after.LedgerViolations);
    }

    /// <summary>PRV-11 (03 §3.12.7): stop e resume das partidas privadas só respondem no loopback e atualizam /admin/integrity.</summary>
    [Fact]
    public async Task PRV_11_private_tables_stop_and_resume_require_loopback_and_update_integrity()
    {
        await using (var remote = new AppHost(remoteIp: IPAddress.Parse("172.18.0.5")))
        {
            foreach (var path in new[] { "/admin/private-tables/stop", "/admin/private-tables/resume" })
            {
                var denied = await remote.CreateClient().PostAsync(path, null);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                Assert.Empty(await denied.Content.ReadAsStringAsync());
            }
        }

        await using var local = new AppHost(remoteIp: IPAddress.Loopback);
        var client = local.CreateClient();

        var stop1 = await client.PostAsync("/admin/private-tables/stop", null);
        Assert.Equal(HttpStatusCode.OK, stop1.StatusCode);
        var stopBody = await stop1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(stopBody.GetProperty("stopped").GetBoolean());
        Assert.Equal(0, stopBody.GetProperty("tables").GetInt32());

        var duringStop = await (await GetAsync(local)).Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.True(duringStop!.PrivateTablesStopped);
        Assert.Equal(0, duringStop.PrivateTables);

        // Repetir não tem efeito.
        var stop2 = await client.PostAsync("/admin/private-tables/stop", null);
        Assert.Equal(HttpStatusCode.OK, stop2.StatusCode);

        var resume = await client.PostAsync("/admin/private-tables/resume", null);
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);
        var resumeBody = await resume.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(resumeBody.GetProperty("stopped").GetBoolean());

        var afterResume = await (await GetAsync(local)).Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.False(afterResume!.PrivateTablesStopped);
    }
}

/// <summary>SEC-S1-204 (03 §3.12.8): <c>GET /admin/integrity</c> expõe <c>privateBankNetToday</c> lendo <see cref="PgSecurityJobStore"/> no PostgreSQL real.</summary>
[Collection("pg")]
public sealed class AdminIntegrityPgTests(PgContainerFixture pg)
{
    [Fact]
    public async Task SEC_S1_204_integrity_exposes_privateBankNetToday_from_pg_and_survives_db_errors()
    {
        await using var db = await pg.CreateAsync();
        var u1 = Guid.Parse(await db.NewUserAsync(1_000));
        var u2 = Guid.Parse(await db.NewUserAsync(1_000));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yesterday = today.AddDays(-1);

        // Hoje: u1 ganhou +350 da banca e u2 perdeu -100 para a banca → resultado líquido da banca = -(350 - 100) = -250.
        // Ontem não entra na soma de hoje.
        await db.ExecAsync($"""
            INSERT INTO private_bot_daily (day_utc, user_id, hands, net_vs_bots) VALUES
              ('{today:yyyy-MM-dd}', '{u1}', 3, 350),
              ('{today:yyyy-MM-dd}', '{u2}', 2, -100),
              ('{yesterday:yyyy-MM-dd}', '{u1}', 5, 900);
            """);

        await using var host = new AppHost(
            remoteIp: IPAddress.Loopback,
            services: s => s.AddSingleton(new PgSecurityJobStore(db.DataSource)));

        var res = await host.CreateClient().GetAsync("/admin/integrity");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var snap = await res.Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(snap);
        Assert.Equal(-250, snap!.PrivateBankNetToday);

        // Com o banco/dataSource fechado, /admin/integrity NÃO falha (devolve 200 OK com privateBankNetToday = 0).
        await db.DisposeAsync();
        var degraded = await host.CreateClient().GetAsync("/admin/integrity");
        Assert.Equal(HttpStatusCode.OK, degraded.StatusCode);
        var degradedSnap = await degraded.Content.ReadFromJsonAsync<IntegritySnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(degradedSnap);
        Assert.Equal(0, degradedSnap!.PrivateBankNetToday);
    }
}
