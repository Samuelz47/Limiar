using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;

namespace Limiar.Engine.Tests.Table;

/// <summary>SEC-M1-05: quem saiu da mesa/mão não age mais.</summary>
public class LeavingIntentTests
{
    [Fact]
    public void SEC_M1_05_ChooseReveal_from_a_leaving_seat_is_rejected_by_the_table()
    {
        var r = TableKit.Seated(5).Start().Then(new LeaveTable(2)).Ok();

        r.Rejects(new PlayHand(new ChooseReveal(2, 1)), TableError.NotSeated);
    }

    [Fact]
    public void SEC_M1_05_ChooseReveal_from_a_folded_player_is_rejected_by_the_hand()
    {
        var r = TableKit.Seated(5).Start().Then(new LeaveTable(2)).Ok();

        var res = HandEngine.Apply(r.Hand(), new ChooseReveal(2, 1), TableKit.Ctx());
        Assert.Equal(EngineError.IllegalAction, res.Error);
    }
}
