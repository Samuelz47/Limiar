using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>M2-T7: gancho de troca bot → humano no <c>HandCleanup</c> (03 §4 passo 5).</summary>
public sealed class TableActorBotSwapTests
{
    [Fact]
    public async Task Bot_leaves_at_cleanup_and_the_next_hand_waits_for_resume()
    {
        await using var t = TableHarness.Create();
        await t.SeatBotsAsync(6); // bots nunca estouram o tempo: a mesa segue cheia
        var swap = t.Actor.ReleaseBotAtCleanupAsync(0);
        await t.SyncAsync();
        Assert.False(swap.IsCompleted); // espera o cleanup

        while (!swap.IsCompleted)
        {
            Assert.NotNull(t.Clock.NextDueMs);
            t.Clock.AdvanceTo(t.Clock.NextDueMs!.Value);
            await t.SyncAsync();
        }
        Assert.True(await swap);
        Assert.Null(t.State.Seats[0]);
        Assert.Equal(TablePhase.WaitingForPlayers, t.State.Phase); // 5 prontos, mas o início está segurado
        Assert.Contains(t.Events.OfType<PlayerRemoved>(), p => p.Seat == 0 && p.PlayerId == "bot-0");

        Assert.True((await t.Actor.SubmitAsync(new SitDown(0, "h0", 1000))).Ok);
        Assert.Equal(TablePhase.WaitingForPlayers, t.State.Phase);
        t.Actor.ResumeStart();
        await t.SyncAsync();
        Assert.Equal(TablePhase.InHand, t.State.Phase);
        Assert.Contains(0, t.State.Hand!.ActionOrder);
    }

    [Fact]
    public async Task Hold_expires_on_its_own_if_nobody_resumes()
    {
        await using var t = TableHarness.Create();
        await t.SeatBotsAsync(6);
        var swap = t.Actor.ReleaseBotAtCleanupAsync(1);
        while (!swap.IsCompleted)
        {
            t.Clock.AdvanceTo(t.Clock.NextDueMs!.Value);
            await t.SyncAsync();
        }
        Assert.True(await swap);
        var heldAt = t.Clock.NowMs;
        Assert.Equal(TablePhase.WaitingForPlayers, t.State.Phase);

        await t.AdvanceToAsync(heldAt + TableActor.BotSwapHoldMs - 1);
        Assert.Equal(TablePhase.WaitingForPlayers, t.State.Phase);
        await t.AdvanceToAsync(heldAt + TableActor.BotSwapHoldMs);
        Assert.Equal(TablePhase.InHand, t.State.Phase); // 5 bots prontos
    }

    [Fact]
    public async Task Swap_with_no_bot_in_the_seat_returns_false_and_holds_nothing()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(3);
        Assert.False(await t.Actor.ReleaseBotAtCleanupAsync(0));
        Assert.False(await t.Actor.ReleaseBotAtCleanupAsync(5));
        Assert.True((await t.Actor.SubmitAsync(new SitDown(3, "h3", 1000))).Ok);
        Assert.Equal(TablePhase.InHand, t.State.Phase);
    }
}
