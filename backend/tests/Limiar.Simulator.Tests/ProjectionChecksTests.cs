using System.Text.Json;
using Limiar.Bots;
using Limiar.Server.Projections;
using Limiar.Simulator;

namespace Limiar.Simulator.Tests;

/// <summary>INV-12 (04 B3.2): PROJ-01/02 sobre o JSON do <c>Projector</c>, dentro do simulador.</summary>
public sealed class ProjectionChecksTests
{
    private static readonly BotParameters Parameters =
        BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    private static OutboundFrame Frame(string type, string payload, FrameRecipient? to = null) =>
        new(to ?? FrameRecipient.Group.Instance, type, 1, JsonDocument.Parse(
            $$"""{"type":"{{type}}","tableId":"t","handId":null,"stateVersion":1,"serverTime":1,"payload":{{payload}}}""").RootElement.Clone());

    private static SimOptions Options(int hands, ulong seed = 7) => new() { Hands = hands, Seed = seed };

    // ------------------------------------------------------------ a checagem detecta vazamento (PROJ-01/02)

    [Fact]
    public void Hidden_card_of_another_seat_with_a_value_is_a_violation()
    {
        var leak = Frame("SeatChanged", """{"seat":{"seat":1,"status":"active","cards":[{"faceUp":false,"value":4}]}}""");
        var violations = ProjectionChecks.CheckFrame(leak, seat: 0, playerId: "p0");
        Assert.Contains(violations, v => v.Id == "INV-12" && v.Message.Contains("PROJ-01"));
    }

    [Fact]
    public void Hidden_card_of_another_seat_with_only_faceUp_is_fine()
    {
        var ok = Frame("SeatChanged", """{"seat":{"seat":1,"status":"active","cards":[{"faceUp":false},{"faceUp":true,"value":3,"origin":"reveal"}]}}""");
        Assert.Empty(ProjectionChecks.CheckFrame(ok, seat: 0, playerId: "p0"));
    }

    [Fact]
    public void Slot_of_another_seat_or_in_a_group_frame_is_a_violation_but_not_the_owners_personal_frame()
    {
        const string payload = """{"seat":{"seat":2,"status":"active","cards":[{"faceUp":false,"value":3,"slot":1}]}}""";
        var group = Frame("TableSnapshot", payload);
        Assert.NotEmpty(ProjectionChecks.CheckFrame(group, seat: 2, playerId: "p2")); // frame de grupo: nem o dono pode ver
        var personalOther = Frame("TableSnapshot", payload, new FrameRecipient.Player(0, "p0"));
        Assert.NotEmpty(ProjectionChecks.CheckFrame(personalOther, seat: 0, playerId: "p0")); // carta do assento 2 no frame de 0
        var personalOwner = Frame("TableSnapshot", payload, new FrameRecipient.Player(2, "p2"));
        Assert.Empty(ProjectionChecks.CheckFrame(personalOwner, seat: 2, playerId: "p2"));
    }

    [Fact]
    public void Own_cards_list_must_only_travel_in_the_owners_personal_frame()
    {
        const string payload = """{"yourCards":[{"faceUp":false,"value":1,"slot":0},{"faceUp":false,"value":2,"slot":1},{"faceUp":false,"value":3,"slot":2}],"deckCount":20}""";
        Assert.NotEmpty(ProjectionChecks.CheckFrame(Frame("CardsDealt", payload), seat: 0, playerId: "p0"));
        Assert.NotEmpty(ProjectionChecks.CheckFrame(Frame("CardsDealt", payload, new FrameRecipient.Player(1, "p1")), seat: 0, playerId: "p0"));
        Assert.Empty(ProjectionChecks.CheckFrame(Frame("CardsDealt", payload, new FrameRecipient.Player(0, "p0")), seat: 0, playerId: "p0"));
    }

    [Fact]
    public void Showdown_cards_outside_the_showdown_event_are_a_violation()
    {
        var leak = Frame("PlayerHit", """{"seat":1,"card":{"faceUp":true,"value":2,"origin":"showdown"},"cardCount":4,"deckCount":10}""");
        Assert.Contains(ProjectionChecks.CheckFrame(leak, seat: 0, playerId: "p0"), v => v.Message.Contains("showdown"));
    }

    [Theory]
    [InlineData("total")]
    [InlineData("busted")]
    [InlineData("rank")]
    public void Settlement_keys_outside_ShowdownRevealed_are_a_violation(string key)
    {
        var payload = $$"""{"seat":1,"action":"call","chipsAdded":10,"roundContrib":10,"stack":90,"currentBet":10,"potTotal":30,"auto":false,"{{key}}":9}""";
        Assert.Contains(ProjectionChecks.CheckFrame(Frame("BetPlaced", payload), seat: 0, playerId: "p0"), v => v.Message.Contains("PROJ-02"));

        var showdown = Frame("ShowdownRevealed", $$"""{"limit":9,"hands":[{"seat":1,"cards":[],"total":9,"busted":false,"cardCount":3,"rank":1,"{{key}}":1}]}""");
        Assert.Empty(ProjectionChecks.CheckFrame(showdown, seat: 0, playerId: "p0"));
    }

    // ------------------------------------------------------------ no simulador, com o Projector de verdade

    [Fact]
    public void Simulation_projects_every_event_for_every_seat_without_violations()
    {
        var sim = new Simulation(Options(600), Parameters);
        sim.Run();

        var projection = Assert.IsType<ProjectionChecks>(sim.Projection);
        Assert.True(projection.Events > 10_000, $"só {projection.Events} eventos projetados");
        Assert.True(projection.Frames > projection.Events);
        Assert.True(projection.FrameChecks > projection.Frames); // cada frame vai a várias conexões
    }

    [Fact]
    public void Report_with_projection_checks_is_reproducible_byte_for_byte()
    {
        byte[] Run()
        {
            var sim = new Simulation(Options(300, seed: 99), Parameters);
            var tables = sim.Run();
            return Report.Build(Options(300, seed: 99), sim, tables, violations: 0);
        }

        var first = Run();
        Assert.Equal(first, Run());
        var text = System.Text.Encoding.UTF8.GetString(first);
        Assert.Contains("\"projections\"", text);
        Assert.Contains("\"checked\": true", text);
    }

    [Fact]
    public void Projection_checks_can_be_turned_off()
    {
        var sim = new Simulation(Options(30) with { ProjectionChecks = false }, Parameters);
        sim.Run();
        Assert.Null(sim.Projection);
    }

    [Fact]
    public void Option_parser_accepts_the_new_flag()
    {
        Assert.True(SimOptions.Parse(["--hands", "5"]).ProjectionChecks);
        Assert.False(SimOptions.Parse(["--hands", "5", "--no-projection-checks"]).ProjectionChecks);
    }
}
