using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;

namespace Limiar.Simulator.Tests;

/// <summary>Métrica de all-in do <c>sim-report.json</c> (M4-T22): só medição.</summary>
public class AllInMetricTests
{
    private static readonly BotParameters Parameters =
        BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    [Fact]
    public void Counts_ante_and_betting_all_ins_once_per_seat()
    {
        DomainEvent[] events =
        [
            new AntesPosted([new AntePost(0, 10, AllIn: false, Stack: 990), new AntePost(1, 7, AllIn: true, Stack: 0)]),
            new BetPlaced(2, BetAction.Bet, 20, 20, 980, 20, 57, false),
            new BetPlaced(3, BetAction.Call, 20, 20, 0, 20, 77, false),   // call que consome o stack
            new BetPlaced(4, BetAction.AllIn, 500, 500, 0, 500, 577, false),
            new BetPlaced(4, BetAction.AllIn, 0, 500, 0, 500, 577, false), // repetido: conta uma vez
        ];

        Assert.Equal([1, 3, 4], Stats.AllInSeats(events).Order());
    }

    [Fact]
    public void Report_has_all_in_rates_per_profile_and_per_hand()
    {
        var o = new SimOptions { Hands = 300, Seed = 7, ProjectionChecks = false };
        var sim = new Simulation(o, Parameters);
        var tables = sim.Run();

        using var report = JsonDocument.Parse(Report.Build(o, sim, tables, violations: 0));
        var root = report.RootElement;
        var st = sim.Stats;

        Assert.Equal(Math.Round((double)st.AllInHands / st.Hands, 4, MidpointRounding.AwayFromZero),
            root.GetProperty("hand").GetProperty("allInHandRate").GetDouble());
        foreach (var (profile, p) in st.ByProfile)
        {
            var rate = root.GetProperty("byProfile").GetProperty(Report.Name(profile)).GetProperty("allInRate").GetDouble();
            Assert.Equal(Math.Round((double)p.AllIns / p.HandsPlayed, 4, MidpointRounding.AwayFromZero), rate);
            Assert.InRange(rate, 0, 1);
        }
        Assert.InRange(st.AllInHands, 1, st.Hands);
    }
}
