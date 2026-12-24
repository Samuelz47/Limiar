using Limiar.Server.Auth;
using Limiar.Server.Matchmaking;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Matchmaking;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do #226 (D-179): o ciclo de vida do nome com gente entrando e saindo de várias mesas. Todo ocupante tem nome
/// registrado e estável, sem repetição na mesa; nome de bot nunca está em duas mesas; e nada fica guardado de quem saiu.
/// </summary>
public sealed class Review226SecurityTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Names_follow_the_seats_through_joins_leaves_and_table_closures(int seed)
    {
        var rng = new Random(seed);
        await using var h = new MatchmakerHarness(seed: (ulong)seed);
        var accounts = Enumerable.Range(0, 12).ToDictionary(i => $"u{i}", i => i % 5 == 0 ? "Veloz_Lobo_123" : DisplayNames.Generate());
        var seated = new HashSet<string>();
        var known = new Dictionary<(string Table, string Player), string>();
        var botNames = new List<string>();

        for (var step = 0; step < 60; step++)
        {
            var user = $"u{rng.Next(accounts.Count)}";
            if (seated.Remove(user)) await h.Matchmaker.LeaveAsync(user);
            else if ((await h.JoinAsync(h.User(user) with { DisplayName = accounts[user] })).Status == JoinStatus.Seated) seated.Add(user);
            await h.AdvanceAsync(rng.Next(1, 15_000));
            Check();
        }
        foreach (var user in seated) await h.Matchmaker.LeaveAsync(user);
        await h.Matchmaker.DrainAsync();
        await h.AdvanceUntilAsync(() => !h.Registry.Tables.Any(), maxMs: 3_600_000);
        Assert.All(known.Keys, k => Assert.Null(h.Names.Find(k.Table, k.Player))); // nada sobrou
        Assert.True(botNames.Count > botNames.Distinct().Count() || botNames.Count < 40, "nome de bot nunca reapareceu");

        void Check()
        {
            var bots = new List<string>();
            foreach (var t in h.Registry.Tables)
            {
                var here = new List<string>();
                foreach (var s in t.Seats.Where(s => s is not null))
                {
                    var name = h.Names.Find(t.TableId, s!.PlayerId);
                    Assert.True(DisplayNames.IsGenerated(name), $"assento {s.Seat} sem nome");
                    if (!known.TryAdd((t.TableId, s.PlayerId), name!)) Assert.Equal(known[(t.TableId, s.PlayerId)], name);
                    else if (s.IsBot) botNames.Add(name!);
                    here.Add(name!);
                    if (s.IsBot) bots.Add(name!);
                }
                Assert.Equal(here.Count, here.Distinct().Count());
            }
            Assert.Equal(bots.Count, bots.Distinct().Count());
            var occupied = h.Registry.Tables.SelectMany(t => t.Seats.Where(s => s is not null).Select(s => (t.TableId, s!.PlayerId))).ToHashSet();
            Assert.All(known.Keys.Where(k => !occupied.Contains(k)), k => Assert.Null(h.Names.Find(k.Table, k.Player)));
        }
    }
}
