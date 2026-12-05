using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>M2-T3: timeout de turno pelo servidor (03 §2.2, regra de ouro 4) e AFK-05.</summary>
public sealed class TableActorTimerTests
{
    private const long Start = TableHarness.StartMs;

    [Fact]
    public async Task Fourth_ready_player_starts_the_hand_and_opens_the_reveal_window_for_10000_ms()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);

        Assert.Equal(TablePhase.InHand, t.State.Phase);
        var reveal = Assert.Single(t.Events.OfType<RevealPhaseStarted>());
        Assert.Equal(Start + HandRules.TurnTimeoutMs, reveal.DeadlineMs);
        Assert.Equal(10_000, HandRules.TurnTimeoutMs);
    }

    [Fact]
    public async Task Reveal_timeout_fires_at_exactly_10000_ms()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);

        await t.AdvanceAsync(9_999);
        Assert.Empty(t.Events.OfType<AutoActionTaken>());
        Assert.Equal(HandPhase.ChoosingReveal, t.State.Hand!.Phase);

        await t.AdvanceAsync(1);
        var timeout = Assert.Single(t.Updates, u => u.Events.OfType<CardsRevealed>().Any());
        Assert.Equal(Start + 10_000, timeout.ServerTimeMs);
        Assert.Equal(4, timeout.Events.OfType<AutoActionTaken>().Count());
        Assert.Equal(HandPhase.Betting, t.State.Hand!.Phase);
    }

    [Fact]
    public async Task Betting_turn_timeout_fires_at_exactly_10000_ms_after_the_turn_opens()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        await t.AdvanceAsync(1_000);
        await ChooseAllAsync(t);

        var turn = t.Events.OfType<TurnStarted>().Last();
        Assert.Equal(Start + 1_000 + 10_000, turn.DeadlineMs);

        await t.AdvanceAsync(9_999);
        Assert.Empty(t.Events.OfType<AutoActionTaken>());
        Assert.Equal(turn.TurnId, t.State.Hand!.TurnId);

        await t.AdvanceAsync(1);
        var auto = Assert.Single(t.Updates, u => u.Events.OfType<AutoActionTaken>().Any());
        Assert.Equal(Start + 11_000, auto.ServerTimeMs);
        Assert.Equal(turn.Seat, Assert.Single(auto.Events.OfType<AutoActionTaken>()).Seat);
        // toCall = 0 na abertura → Check automático + strike (AFK-01).
        Assert.Contains(auto.Events.OfType<BetPlaced>(), b => b.Seat == turn.Seat && b.Action == BetAction.Check && b.Auto);
        Assert.Contains(auto.Events.OfType<AfkStrikeChanged>(), s => s.Seat == turn.Seat && s.Strikes == 1);
    }

    [Fact]
    public async Task AFK05_timeout_of_an_old_turn_is_ignored()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        await t.AdvanceAsync(1_000);
        var revealTurn = t.State.Hand!.TurnId;
        await ChooseAllAsync(t);

        var first = t.Events.OfType<TurnStarted>().Last();          // prazo Start + 11.000
        await t.AdvanceAsync(2_000);
        var acted = await t.Actor.SubmitAsync(new PlayHand(new PlaceBet(first.Seat, first.TurnId, BetAction.Check)));
        Assert.True(acted.Ok);
        var second = t.Events.OfType<TurnStarted>().Last();         // prazo Start + 13.000
        Assert.NotEqual(first.TurnId, second.TurnId);

        // Disparo atrasado do turno antigo (o timer já tinha postado antes do cancelamento) e de outra fase.
        var before = t.Actor.Current;
        var updates = t.Updates.Count;
        t.Actor.Post(new TurnTimeoutDue(first.TurnId, first.DeadlineMs));
        t.Actor.Post(new TurnTimeoutDue(revealTurn, Start + 10_000));
        await t.SyncAsync();
        Assert.Same(before, t.Actor.Current);
        Assert.Equal(updates, t.Updates.Count);

        // O prazo antigo passa sem efeito: o timer foi cancelado quando o turno mudou.
        await t.AdvanceToAsync(first.DeadlineMs);
        Assert.Same(before, t.Actor.Current);
        Assert.Empty(t.Events.OfType<AutoActionTaken>());

        // O turno atual estoura no prazo dele.
        await t.AdvanceToAsync(second.DeadlineMs);
        var auto = Assert.Single(t.Events.OfType<AutoActionTaken>());
        Assert.Equal(second.Seat, auto.Seat);
    }

    [Fact]
    public async Task Timeout_from_a_previous_hand_is_ignored()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        await t.AdvanceAsync(1_000);
        await ChooseAllAsync(t);
        var oldTurn = t.State.Hand!.TurnId;

        // Todos desistem até sobrar 1: W.O. encerra a mão.
        while (t.State.Phase == TablePhase.InHand && t.State.Hand!.Phase == HandPhase.Betting)
        {
            var h = t.State.Hand!;
            var legal = BettingRules.Legal(h, h.ToActSeat!.Value)!;
            var action = legal.CanFold ? BetAction.Fold : BetAction.Bet;
            var amount = action == BetAction.Bet ? legal.MinBet : null;
            Assert.True((await t.Actor.SubmitAsync(new PlayHand(new PlaceBet(h.ToActSeat.Value, h.TurnId, action, amount)))).Ok);
        }
        Assert.Equal(TablePhase.HandComplete, t.State.Phase);

        var before = t.Actor.Current;
        t.Actor.Post(new TurnTimeoutDue(oldTurn, Start + 11_000));
        await t.SyncAsync();
        Assert.Same(before, t.Actor.Current);
    }

    [Fact]
    public async Task Hand_cleanup_runs_at_NextHandAtMs_and_the_next_hand_starts()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        await t.AdvanceAsync(1_000);
        await ChooseAllAsync(t);
        while (t.State.Phase == TablePhase.InHand)
        {
            var h = t.State.Hand!;
            var legal = BettingRules.Legal(h, h.ToActSeat!.Value)!;
            var cmd = legal.CanFold
                ? new PlaceBet(h.ToActSeat.Value, h.TurnId, BetAction.Fold)
                : new PlaceBet(h.ToActSeat.Value, h.TurnId, BetAction.Bet, legal.MinBet);
            Assert.True((await t.Actor.SubmitAsync(new PlayHand(cmd))).Ok);
        }

        var ended = Assert.Single(t.Events.OfType<HandEnded>());
        await t.AdvanceToAsync(ended.NextHandAtMs - 1);
        Assert.Equal(TablePhase.HandComplete, t.State.Phase);

        await t.AdvanceToAsync(ended.NextHandAtMs);
        Assert.Equal(TablePhase.InHand, t.State.Phase);
        Assert.Equal(2, t.State.HandNumber);
        var started = t.Updates.Single(u => u.Events.OfType<HandStarted>().Any(s => s.HandNumber == 2));
        Assert.Equal(ended.NextHandAtMs, started.ServerTimeMs);
    }

    [Fact]
    public async Task Two_timeouts_in_a_row_remove_the_player_across_the_timer()
    {
        // AFK-03 no nível do actor: estouro na revelação + estouro na aposta = 2 strikes → remoção.
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        await t.AdvanceAsync(10_000); // revelação estoura para todos (1 strike cada)
        var turn = t.Events.OfType<TurnStarted>().Last();

        await t.AdvanceToAsync(turn.DeadlineMs);
        var removed = Assert.Single(t.Events.OfType<PlayerRemoved>());
        Assert.Equal(turn.Seat, removed.Seat);
        Assert.Equal(RemovalReason.Afk, removed.Reason);
    }

    private static async Task ChooseAllAsync(TableHarness t)
    {
        foreach (var seat in t.State.Hand!.ActionOrder)
            Assert.True((await t.Actor.SubmitAsync(new PlayHand(new ChooseReveal(seat, 0)))).Ok);
        Assert.Equal(HandPhase.Betting, t.State.Hand!.Phase);
    }
}
