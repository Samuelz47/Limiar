using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Server.Auth;
using Limiar.Server.Matchmaking;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Projections;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// M4-T35 (D-176, D-178): o humano aparece com o nome da conta e o bot com um nome do elenco, do mesmo gerador; estável no assento, sem
/// repetição na mesa e sem distinguir bot de humano (04 A2.1).
/// </summary>
public sealed class SeatNamesTests
{
    private const string Name = "Veloz_Lobo_123";
    private const string OtherName = "Sagaz_Corvo_221";

    private static Func<string> Draws(params string[] names)
    {
        var queue = new Queue<string>(names);
        return () => queue.TryDequeue(out var n) ? n : DisplayNames.Generate();
    }

    private static void AssertRenamed(string original, string shown)
    {
        Assert.NotEqual(original, shown);
        Assert.StartsWith(original[..^3], shown, StringComparison.Ordinal);
        Assert.True(DisplayNames.IsGenerated(shown), shown);
    }

    [Fact]
    public void Generated_names_are_recognised_and_others_are_not()
    {
        for (var i = 0; i < 200; i++)
        {
            Assert.True(DisplayNames.IsGenerated(DisplayNames.Generate()));
            Assert.True(DisplayNames.IsGenerated(DisplayNames.FromHash(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6))));
        }
        foreach (var bad in new[] { null, "", "Jogador", "Jogador_123", "dev-3f2a1b", "Veloz_Lobo", "Veloz_Lobo_012", "Veloz_Lobo_1234",
                     "Veloz_Lobo_12a", "Lobo_Veloz_123", "veloz_lobo_123", "Veloz_Lobo_123_", " Veloz_Lobo_123", "Veloz_Lobo_١٢٣" })
            Assert.False(DisplayNames.IsGenerated(bad), bad);
    }

    [Fact]
    public void Human_keeps_the_account_name_and_only_the_newcomer_changes()
    {
        var names = new SeatNames([], Draws(Name, OtherName));
        Assert.Equal(Name, names.Assign("t1", "h1", Name));
        Assert.Equal(OtherName, names.Assign("t1", "b1", null)); // o 1º sorteio repetiria o humano
        AssertRenamed(Name, names.Assign("t1", "h2", Name));      // igual a um humano
        AssertRenamed(OtherName, names.Assign("t1", "h3", OtherName)); // igual a um bot: a mesma regra
        Assert.Equal(Name, names.Find("t1", "h1"));
        Assert.Equal(OtherName, names.Find("t1", "b1"));

        Assert.Equal(Name, names.Assign("t2", "h9", Name)); // outra mesa não interfere
        names.Release("t1", "h1");
        Assert.Null(names.Find("t1", "h1"));
        Assert.Equal(Name, names.Assign("t1", "h4", Name));
        names.RemoveTable("t1");
        Assert.Null(names.Find("t1", "h4"));
        Assert.Equal(Name, names.Find("t2", "h9"));
    }

    [Fact]
    public void Account_name_outside_the_generator_never_reaches_the_table()
    {
        var names = new SeatNames([], Draws(Name));
        Assert.Equal(Name, names.Assign("t", "h1", "dev-3f2a1b"));
        Assert.True(DisplayNames.IsGenerated(names.Assign("t", "h2", "Jogador")));
    }

    /// <summary>SEC-R226-01: o elenco é o mesmo depois de recriar o serviço, e outro segredo dá outro elenco.</summary>
    [Fact]
    public void Bot_roster_is_fixed_by_the_secret()
    {
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var roster = SeatNames.BotRoster(secret);
        Assert.True(roster.SequenceEqual(SeatNames.BotRoster([.. secret]))); // ImmutableArray compara referência, não itens
        Assert.Equal(SeatNames.RosterSize, roster.Distinct().Count());
        Assert.All(roster, n => Assert.True(DisplayNames.IsGenerated(n), n));
        Assert.True(roster.Intersect(SeatNames.BotRoster(new byte[32])).Count() < 10);
        Assert.Contains(new SeatNames(secret).Assign("t", "b", null), roster);
        Assert.Throws<ArgumentException>(() => new SeatNames(new byte[31]));
    }

    /// <summary>SEC-R226-01: nome de bot reaparece em mesas sucessivas, nunca em duas mesas ao mesmo tempo.</summary>
    [Fact]
    public void Bot_names_come_back_later_but_are_never_at_two_tables_at_once()
    {
        ImmutableArray<string> roster = [.. SeatNames.BotRoster(new byte[32]).Take(6)];
        var names = new SeatNames(roster, DisplayNames.Generate);
        var seen = new Dictionary<string, int>();
        for (var t = 0; t < 20; t++)
        {
            string[] tables = [$"a{t}", $"b{t}"];
            var live = tables.SelectMany(id => Enumerable.Range(0, 3).Select(b => names.Assign(id, $"b{b}", null))).ToList();
            Assert.Equal(6, live.Distinct().Count());
            foreach (var n in live) seen[n] = seen.GetValueOrDefault(n) + 1;
            foreach (var id in tables) names.RemoveTable(id);
        }
        Assert.Equal(roster.Order(), seen.Keys.Order());
        Assert.All(seen.Values, n => Assert.Equal(20, n));
    }

    [Fact]
    public void Bot_avoids_names_in_use_at_other_tables_and_an_exhausted_roster_still_names_bots()
    {
        var names = new SeatNames([Name, OtherName], Draws(Name, OtherName)); // os 2 primeiros sorteios repetem nomes em uso
        names.Assign("t1", "h1", Name); // conta com um nome do elenco
        Assert.Equal(OtherName, names.Assign("t2", "b1", null));
        var extra = names.Assign("t3", "b2", null);
        Assert.True(DisplayNames.IsGenerated(extra), extra);
        Assert.DoesNotContain(extra, new[] { Name, OtherName });
        names.Release("t2", "b1");
        Assert.Equal(OtherName, names.Assign("t4", "b3", null));
    }

    [Fact]
    public async Task Matchmaker_names_everyone_before_they_sit_and_releases_when_the_seat_is_freed()
    {
        // O 1º bot sortearia o nome da ana; o 2º, o do 1º bot.
        await using var h = new MatchmakerHarness(names: new SeatNames([], Draws(Name, OtherName, OtherName)));
        async Task<string> Join(string id, string name)
        {
            var r = await h.JoinAsync(h.User(id) with { DisplayName = name });
            Assert.Equal(JoinStatus.Seated, r.Status);
            return r.Seat!.PlayerId;
        }

        var ana = await Join("ana", Name);
        var bia = await Join("bia", Name); // duas contas com o mesmo nome
        var tableId = Assert.Single(h.Registry.Tables).TableId;
        var biaShown = h.Names.Find(tableId, bia)!;
        await h.AdvanceAsync(10_000);
        Assert.Equal(2, h.Table(tableId).Bots);
        var caio = await Join("caio", OtherName); // o nome já é de um bot
        AssertRenamed(Name, biaShown);
        AssertRenamed(OtherName, h.Names.Find(tableId, caio)!);

        var before = Shown(h, tableId);
        Assert.Equal(5, before.Count);
        Assert.Equal(5, before.Values.Distinct().Count());
        Assert.Equal(Name, before[ana]);
        await h.AdvanceAsync(120_000);
        foreach (var (id, shown) in Shown(h, tableId))
            if (before.TryGetValue(id, out var old)) Assert.Equal(old, shown);

        await h.Matchmaker.LeaveAsync("ana");
        await h.AdvanceUntilAsync(() => h.StateOf(tableId).Seats.All(s => s?.PlayerId != ana));
        Assert.Null(h.Names.Find(tableId, ana));
        Assert.Equal(biaShown, h.Names.Find(tableId, bia)); // vagar o nome não renomeia quem ficou
    }

    private static Dictionary<string, string> Shown(MatchmakerHarness h, string tableId) =>
        h.StateOf(tableId).Seats.Where(s => s is not null).ToDictionary(s => s!.PlayerId, s =>
        {
            var shown = h.Names.Find(tableId, s!.PlayerId);
            Assert.True(DisplayNames.IsGenerated(shown), $"assento {s.Seat} sem nome registrado");
            return shown!;
        });

    /// <summary>O DoD no fio, com o <c>Program</c> real: humanos, bots e um token de dev na mesma mesa, várias mãos.</summary>
    [Fact]
    public async Task Every_name_on_the_wire_comes_from_the_generator_and_is_stable_and_unique()
    {
        await using var host = new AppHost(seed: 5) { NameOf = u => u == "dev-user" ? "dev-dev-us" : Name };
        var clients = new List<GameClient>();
        foreach (var user in new[] { "u0", "u1", "dev-user" })
        {
            var c = await host.ConnectAsync(user);
            Assert.True((await c.JoinAsync()).Ok);
            clients.Add(c);
        }
        await host.RunUntilAsync(() => clients.All(c => c.CountApplied(EventTypes.HandEnded) >= 2));
        Assert.Equal(1, host.Table.Bots);
        var bot = host.Table.Seats.Single(s => s is { IsBot: true })!;
        Assert.Contains(host.Services.GetRequiredService<SeatNames>().Find(host.Table.TableId, bot.PlayerId)!,
            SeatNames.BotRoster(System.Text.Encoding.UTF8.GetBytes(AppHost.DirectorySecret))); // o elenco do segredo configurado

        var byPlayer = new Dictionary<string, string>();
        foreach (var frame in clients.SelectMany(c => c.Received)) Collect(frame, byPlayer);

        Assert.True(byPlayer.Count >= 4);
        Assert.All(byPlayer.Values, n => Assert.True(DisplayNames.IsGenerated(n), n));
        Assert.Equal(byPlayer.Count, byPlayer.Values.Distinct().Count());
        // O dono do nome o mantém; o segundo com o mesmo nome muda só o número.
        Assert.Contains(Name, byPlayer.Values);
        Assert.True(byPlayer.Values.Count(n => n.StartsWith(Name[..^3], StringComparison.Ordinal)) >= 2);
        Assert.All(clients.SelectMany(c => c.Received), f =>
            Assert.DoesNotContain("dev-", f.GetRawText(), StringComparison.Ordinal));
    }

    /// <summary>PRV-21 / SEC-S1-184: caminho privado próprio, desempate _2/_3 pulando sufixo já em uso e sem tocar no público.</summary>
    [Fact]
    public void PRV_21_private_human_name_disambiguation_skips_taken_suffixes_and_leaves_public_untouched()
    {
        Assert.Equal(["Nando", "Nando_2", "Nando_3"], SeatNames.ResolvePrivateHumanNames(["Nando", "Nando", "Nando"]));
        Assert.Equal(["Nando", "Nando_2", "Nando_3"], SeatNames.ResolvePrivateHumanNames(["Nando", "Nando_2", "Nando"]));
        Assert.Equal(["Nando", "Nando_3", "Nando_2"], SeatNames.ResolvePrivateHumanNames(["Nando", "Nando", "Nando_2"]));
        Assert.Equal(["Nando", "nando_2"], SeatNames.ResolvePrivateHumanNames(["Nando", "nando"]));

        var names = new SeatNames([], Draws(Name));
        Assert.Equal("Nando", names.AssignPrivate("priv1", "p1", "Nando"));
        Assert.Equal("Nando", names.Find("priv1", "p1"));
        Assert.False(DisplayNames.IsGenerated(names.Find("priv1", "p1")));
        // Caminho público segue exigindo nome gerado.
        Assert.Equal(Name, names.Assign("pub1", "p2", "Nando"));
    }

    /// <summary>Junta <c>playerId → displayName</c> de qualquer lugar do frame e confere que o nome não muda.</summary>
    private static void Collect(JsonElement e, Dictionary<string, string> byPlayer)
    {
        if (e.ValueKind == JsonValueKind.Array)
            foreach (var x in e.EnumerateArray()) Collect(x, byPlayer);
        if (e.ValueKind != JsonValueKind.Object) return;
        if (e.TryGetProperty("displayName", out var name))
        {
            var id = e.GetProperty("playerId").GetString()!;
            if (!byPlayer.TryAdd(id, name.GetString()!)) Assert.Equal(byPlayer[id], name.GetString());
        }
        foreach (var p in e.EnumerateObject()) Collect(p.Value, byPlayer);
    }
}
