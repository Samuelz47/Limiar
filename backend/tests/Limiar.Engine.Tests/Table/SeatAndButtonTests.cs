using Limiar.Engine.Hand;
using Limiar.Engine.Table;

namespace Limiar.Engine.Tests.Table;

/// <summary>Assentos, botão e mínimo de 4 (01 §4; 03 §2.2).</summary>
public class SeatAndButtonTests
{
    [Fact]
    public void Sitting_validates_player_seat_and_buy_in()
    {
        var r = TableKit.Seated(2);
        r.Rejects(new SitDown(2, "p0", 500), TableError.AlreadySeated);
        r.Rejects(new SitDown(1, "x", 500), TableError.SeatOccupied);
        r.Rejects(new SitDown(2, "x", 199), TableError.InvalidBuyIn);
        r.Rejects(new SitDown(2, "x", 1001), TableError.InvalidBuyIn);
        Assert.Equal("INVALID_BUYIN", r.Then(new SitDown(2, "x", 1)).Code);
        Assert.Equal("ALREADY_SEATED", r.Then(new SitDown(1, "x", 500)).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Then(new SitDown(6, "x", 500)));
        Assert.Throws<ArgumentException>(() => r.Then(new SitDown(2, " ", 500)));
    }

    [Fact]
    public void A_hand_needs_at_least_four_ready_players()
    {
        var r = TableKit.Seated(3);
        Assert.False(r.State.CanStartHand);
        r.Rejects(new StartHand(Guid.NewGuid()), TableError.NotEnoughPlayers);
        Assert.Equal("WRONG_PHASE", r.Then(new StartHand(Guid.NewGuid())).Code);

        r = r.Then(new SitDown(3, "p3", 200)).Ok().Start();
        Assert.Equal(TablePhase.InHand, r.State.Phase);
        Assert.Equal(4, r.Hand().ActionOrder.Length);
        Assert.Equal(1, r.State.HandNumber);
    }

    [Fact]
    public void Six_players_all_receive_cards()
    {
        var r = TableKit.Seated(6).Start();
        Assert.Equal([0, 1, 2, 3, 4, 5], r.Hand().ActionOrder.ToArray());
        Assert.Equal(5, r.State.ButtonSeat);
    }

    [Fact]
    public void First_button_is_drawn_among_ready_seats_and_is_reproducible()
    {
        var table = TableState.Create(TableKit.Rookie);
        foreach (var seat in new[] { 0, 2, 3, 5 })
            table = TableEngine.Apply(table, new SitDown(seat, $"p{seat}", 500), TableKit.Ctx()).Ok().State;
        var r = new TableResult(table, [], null);

        var buttons = Enumerable.Range(1, 200)
            .Select(seed => r.Start(TableKit.Ctx(seed: (ulong)seed)).State.ButtonSeat!.Value)
            .ToList();

        Assert.Equal([0, 2, 3, 5], buttons.Distinct().Order().ToArray());
        Assert.Equal(r.Start(TableKit.Ctx(seed: 9)).State.ButtonSeat, r.Start(TableKit.Ctx(seed: 9)).State.ButtonSeat);
    }

    [Fact]
    public void Button_moves_clockwise_to_the_next_ready_seat()
    {
        var table = TableState.Create(TableKit.Rookie);
        foreach (var seat in new[] { 0, 2, 4, 5 })
            table = TableEngine.Apply(table, new SitDown(seat, $"p{seat}", 500), TableKit.Ctx()).Ok().State;
        var r = new TableResult(table with { ButtonSeat = 0 }, [], null);

        var seen = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            r = r.Start();
            seen.Add(r.State.ButtonSeat!.Value);
            Assert.Equal(r.State.ButtonSeat, r.Hand().ButtonSeat);
            r = r.PlayOut().Then(new HandCleanup()).Ok();
        }

        Assert.Equal([2, 4, 5, 0, 2], seen.ToArray());
        Assert.Equal(5, r.State.HandNumber);
    }

    [Fact]
    public void Commands_out_of_phase_are_rejected()
    {
        var idle = TableKit.Seated(4);
        idle.Rejects(new PlayHand(new ChooseReveal(0, 0)), TableError.WrongPhase);
        idle.Rejects(new HandCleanup(), TableError.WrongPhase);

        var playing = idle.Start();
        playing.Rejects(new StartHand(Guid.NewGuid()), TableError.WrongPhase);
        playing.Rejects(new HandCleanup(), TableError.WrongPhase);
        playing.Rejects(new PlayHand(new Forfeit(0)), TableError.Hand, EngineError.IllegalAction);
        playing.Rejects(new PlayHand(new ChooseReveal(0, 3)), TableError.Hand, EngineError.InvalidSlot);
        Assert.Throws<ArgumentNullException>(() => playing.Then(new PlayHand(null!)));
        Assert.Throws<ArgumentOutOfRangeException>(() => playing.Then(new Unknown()));
    }

    [Fact]
    public void Same_commands_and_seed_give_the_same_table()
    {
        static string Run() => TableKit.Dump(TableKit.Seated(5).Then(new StartHand(HandId)).Ok().RevealAll().Timeout().PlayOut().State);
        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void Config_is_validated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TableState.Create(new TableConfig(0, 200, 1000)));
        Assert.Throws<ArgumentException>(() => TableState.Create(new TableConfig(10, 300, 200)));
    }

    private static readonly Guid HandId = Guid.Parse("6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f");

    private sealed record Unknown : TableCommand;
}
