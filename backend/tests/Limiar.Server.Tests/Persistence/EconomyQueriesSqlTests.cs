using System.Text.Json;
using Limiar.Engine.Table;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// P-507 e P-510: <c>docs/qa/economy-queries.sql</c> e o <c>conservation.sql</c> do teste de carga rodados pelo psql num
/// PostgreSQL com o esquema das migrações. As mãos com bot são as que o <see cref="HandHistorySink"/> grava de verdade, e o
/// ajuste de mesa é o do roteiro (<c>ajuste-manual.sql</c>).
/// </summary>
public sealed class EconomyQueriesSqlTests(ManualAdjustFixture fx, ITestOutputHelper output) : IClassFixture<ManualAdjustFixture>
{
    private const string Queries = "economy-queries.sql", Conservation = "conservation.sql", Adjust = "ajuste-manual.sql";

    [Fact]
    public async Task Bot_volume_is_counted_and_conservation_closes_after_a_table_adjustment()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        await PlayHandsWithBotsAsync(db);

        // M4 (P-510): o volume dos bots bate com o que está no JSON gravado, somado aqui.
        var (hands, volume) = await BotVolumeAsync(db);
        Assert.True(volume > 0);
        var rookie = Row(await RunAsync(Queries), "== M4", "rookie");
        Assert.Equal(hands, long.Parse(rookie["maos"]));
        Assert.Equal(volume, long.Parse(rookie["volume_bots"]));

        // Ajuste comum (sem mesa): é ficha nova, a conservação fecha com ele.
        var common = await db.NewUserAsync(1_000);
        await db.SetBalanceAsync(common, 1_300);
        await AssertConservationAsync(difference: 0, tableAdjust: 0, pending: 0);

        // Recompra debitada que ficou fora do escrow: faltam 100 fichas na mesa.
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        foreach (var (user, seat) in new[] { (a, 0), (b, 1) })
            Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("m507", seat, "rookie", EscrowOwner.User(user), 400, $"k-m507-{seat}"))).Ok);
        Assert.True((await db.Wallet.TopUpAsync(new TopUpRequest("m507", 0, 100, "rebuy:m507"))).Ok);
        await db.ExecAsync("UPDATE table_escrow SET stack = stack - 100 WHERE table_id = 'm507' AND seat = 0");
        await new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), new ListLogger<EscrowRecoveryService>())
            .StartingAsync(CancellationToken.None);
        await AssertConservationAsync(difference: -100, tableAdjust: 0, pending: 100);

        // Ajuste de mesa (P-507): devolve a ficha perdida, não é ficha nova. A conservação volta a 0.
        await RunAsync(Adjust, "mesa=m507", $"conta={a}", "valor=100", "alerta=4404", "operador=po",
            "motivo=prova do ajuste manual", "confirmar=SIM");
        await AssertConservationAsync(difference: 0, tableAdjust: 100, pending: 0);
    }

    private async Task AssertConservationAsync(long difference, long tableAdjust, long pending)
    {
        var a1 = Row(await RunAsync(Queries), "== A1", null);
        Assert.Equal(difference, long.Parse(a1["diferenca"]));
        Assert.Equal(tableAdjust, long.Parse(a1["ajuste_de_mesa"]));
        Assert.Equal(pending, long.Parse(a1["pendente_mesas"]));
        Assert.Equal(difference == 0 ? "t" : "f", a1["ok"]);

        var lines = (await RunAsync(Conservation)).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal(difference, long.Parse(lines["system"]) - long.Parse(lines["external"]));
        Assert.Equal(difference == 0 ? "true" : "false", lines["ok"]);
    }

    /// <summary>Uma mesa com um humano e bots joga algumas mãos, gravadas pelo <see cref="HandHistorySink"/>, e fecha.</summary>
    private async Task PlayHandsWithBotsAsync(PgDatabase db)
    {
        var worker = new PersistenceWorker(db.DataSource, NullLogger<PersistenceWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        await using var h = new MatchmakerHarness(seed: 5, pg: db, historySink: (sink, reg) => new HandHistorySink(sink, worker, reg));
        var seat = await h.SeatAsync(Guid.NewGuid().ToString("D"), buyIn: 1000);
        await h.AdvanceUntilAsync(() => h.Table(seat.TableId).Actor.Current.State.HandNumber >= 4);
        await h.AdvanceUntilAsync(() => h.Table(seat.TableId).Actor.Current.State.Phase != TablePhase.InHand);
        await h.Matchmaker.DrainAsync();
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(seat.TableId, out _), maxMs: 3_600_000);
        await h.SettleAsync();
        await worker.StopAsync(CancellationToken.None);
        // O relógio das mesas de teste é virtual e a janela do painel usa o relógio do banco.
        await fx.SuperuserAsync("UPDATE hand_history SET ended_at = now()");
    }

    /// <summary>Antes + apostas dos assentos de bot, lidos do JSON gravado (o assento traz <c>bot</c>, não <c>isBot</c>).</summary>
    private static async Task<(long Hands, long Volume)> BotVolumeAsync(PgDatabase db)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT summary::text FROM hand_history WHERE tier = 'rookie'");
        await using var r = await cmd.ExecuteReaderAsync();
        long hands = 0, volume = 0;
        while (await r.ReadAsync())
        {
            using var doc = JsonDocument.Parse(r.GetString(0));
            var seats = doc.RootElement.GetProperty("seats").EnumerateArray().ToList();
            Assert.All(seats, s => Assert.False(s.TryGetProperty("isBot", out _)));
            var bots = seats.Where(s => s.GetProperty("bot").GetBoolean()).Select(s => s.GetProperty("seat").GetInt32()).ToHashSet();
            foreach (var e in doc.RootElement.GetProperty("events").EnumerateArray())
            {
                var data = e.GetProperty("data");
                if (e.GetProperty("type").GetString() == "AntesPosted")
                    volume += data.GetProperty("posted").EnumerateArray()
                        .Where(p => bots.Contains(p.GetProperty("seat").GetInt32())).Sum(p => p.GetProperty("amount").GetInt64());
                else if (e.GetProperty("type").GetString() == "BetPlaced" && bots.Contains(data.GetProperty("seat").GetInt32()))
                    volume += data.GetProperty("chipsAdded").GetInt64();
            }
            hands++;
        }
        return (hands, volume);
    }

    private async Task<string> RunAsync(string script, params string[] vars)
    {
        var (exit, text) = await fx.RunAsync(script, vars);
        output.WriteLine($"$ {script} {string.Join(' ', vars)}\n{text}[saiu {exit}]\n");
        Assert.True(exit == 0, text);
        return text;
    }

    /// <summary>A linha de uma tabela alinhada do psql (a que começa por <paramref name="first"/>, ou a primeira), por coluna.</summary>
    private static Dictionary<string, string> Row(string text, string title, string? first)
    {
        var lines = text[text.IndexOf(title, StringComparison.Ordinal)..].Split('\n');
        var names = Cells(lines[1]);
        var row = lines.Skip(3).Select(Cells).First(c => first is null || c[0] == first);
        return names.Zip(row).ToDictionary(p => p.First, p => p.Second);

        static string[] Cells(string line) => line.Split('|', StringSplitOptions.TrimEntries);
    }
}
