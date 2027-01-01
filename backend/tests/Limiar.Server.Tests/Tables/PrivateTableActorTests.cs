using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Projections;

namespace Limiar.Server.Tests.Tables;

/// <summary>
/// S1-T7a no nível do <see cref="TableActor"/>: trava inicial própria sem timer de 3 s (SEC-S1-179 / PRV-01), saída
/// decidida pelo servidor em <c>InHand</c>, <c>HandComplete</c> e <c>WaitingForPlayers</c> (SEC-S1-180 / PRV-17) e
/// saída imediata de bot quebrado sem janela de recompra (03 §3.12.6).
/// </summary>
public sealed class PrivateTableActorTests
{
    private static readonly TableConfig PrivateConfig = new(10, 200, 200);

    private static (TableActor Actor, FakeClock Clock, RecordingSink Sink) CreatePrivate(ulong seed = 7, bool holdStart = false)
    {
        var clock = new FakeClock(TableHarness.StartMs);
        var sink = new RecordingSink();
        var services = new TableActorServices(
            clock,
            new SeededRandomSource(seed),
            new SeededRandomSource(seed ^ 0x5EED),
            new BotPolicy(BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"))),
            [.. Enumerable.Range(0, 32).Select(i => (byte)i)],
            sink);
        return (new TableActor("priv_1", PrivateConfig, services, privateTable: true, holdStart: holdStart), clock, sink);
    }

    /// <summary>SEC-S1-179 / PRV-01: a trava inicial não expira em BotSwapHoldMs (3 s); só ReleaseInitialHold inicia a mão.</summary>
    [Fact]
    public async Task PRV_01_initial_hold_does_not_expire_after_BotSwapHoldMs_and_starts_with_all_six_on_release()
    {
        var (actor, clock, sink) = CreatePrivate(holdStart: true);
        await using var _ = actor;

        for (var seat = 0; seat < 4; seat++)
            Assert.True((await actor.SitAsync(seat, $"h{seat}", 200)).Ok);

        // Passam 10 s (> 3 s de BotSwapHoldMs): nenhuma mão pode ter começado sozinha.
        clock.AdvanceTo(clock.NowMs + 10_000);
        await actor.InvokeAsync(_ => 0);
        Assert.Equal(TablePhase.WaitingForPlayers, actor.Current.State.Phase);
        Assert.Equal(0, actor.Current.State.HandNumber);

        // ResumeStart (da troca de bot) também não solta a trava inicial privada.
        actor.ResumeStart();
        await actor.InvokeAsync(_ => 0);
        Assert.Equal(TablePhase.WaitingForPlayers, actor.Current.State.Phase);

        // Sentam o 5º e o 6º, ainda sem mão; soltar a trava inicia a 1ª mão com os 6.
        Assert.True((await actor.SitAsync(4, "h4", 200)).Ok);
        Assert.True((await actor.SitAsync(5, "h5", 200)).Ok);
        Assert.Equal(TablePhase.WaitingForPlayers, actor.Current.State.Phase);

        actor.ReleaseInitialHold();
        await actor.InvokeAsync(_ => 0);
        Assert.Equal(TablePhase.InHand, actor.Current.State.Phase);
        Assert.Equal(1, actor.Current.State.HandNumber);
        var started = Assert.Single(sink.Updates.SelectMany(u => u.Events).OfType<HandStarted>());
        Assert.Equal([0, 1, 2, 3, 4, 5], started.Participants.Order());
    }

    /// <summary>SEC-S1-179: abortar com DrainAsync enquanto a trava inicial está ativa devolve 200 sem começar nenhuma mão.</summary>
    [Fact]
    public async Task PRV_01_drain_while_initial_hold_active_leaves_everyone_without_starting_a_hand()
    {
        var (actor, _, sink) = CreatePrivate(holdStart: true);
        await using var _ = actor;

        for (var seat = 0; seat < 4; seat++)
            Assert.True((await actor.SitAsync(seat, $"h{seat}", 200)).Ok);
        await actor.DrainAsync();

        Assert.Equal(0, actor.Current.State.HandNumber);
        var removed = sink.Updates.SelectMany(u => u.Events).OfType<PlayerRemoved>().ToList();
        Assert.Equal(4, removed.Count);
        Assert.All(removed, r => Assert.Equal(200, r.CashOut));
    }

    /// <summary>
    /// SEC-S1-180 / PRV-17: durante a mão (inclusive all-in), a marca do servidor não é desfeita por SetLeaveAfterHand(false),
    /// impede recompra e tira o jogador em LeaveMarked com o stack inteiro antes da próxima mão.
    /// </summary>
    [Fact]
    public async Task PRV_17_server_removal_in_hand_cannot_be_undone_blocks_rebuy_and_pays_full_stack_at_cleanup()
    {
        var (actor, clock, sink) = CreatePrivate(seed: 13);
        await using var _ = actor;
        for (var seat = 0; seat < 5; seat++)
            Assert.True((await actor.SitAsync(seat, $"h{seat}", 200)).Ok);

        Assert.Equal(TablePhase.InHand, actor.Current.State.Phase);
        var handId = actor.Current.State.Hand!.HandId;

        Assert.True(await actor.MarkServerRemovalAsync(0, "h0"));
        Assert.True(await actor.MarkServerRemovalAsync(0, "h0")); // idempotente
        Assert.False(await actor.MarkServerRemovalAsync(0, "outro"));

        // SetLeaveAfterHand(false) não desfaz a marca do servidor.
        Assert.True((await actor.SetLeaveAfterHandAsync(0, "h0", handId, true)).Ok);
        Assert.True((await actor.SetLeaveAfterHandAsync(0, "h0", handId, false)).Ok);
        Assert.False(actor.Current.State.Seats[0]!.LeaveAfterHand);

        await PlayHandAsync(actor, allIn: true);
        Assert.Equal(TablePhase.HandComplete, actor.Current.State.Phase);
        var finalStack = actor.Current.State.Seats[0]!.Stack;

        // Mesmo se tivesse margem para recomprar em HandComplete, o ator recusa recompra de quem tem marca do servidor.
        Assert.Equal("WRONG_PHASE", await actor.CheckRebuyAsync(0, "h0", Math.Max(1, 200 - finalStack)));
        Assert.False((await actor.RebuyAsync(0, "h0", Math.Max(1, 200 - finalStack))).Ok);

        clock.AdvanceTo(actor.Current.State.NextHandAtMs);
        await actor.InvokeAsync(_ => 0);

        var removed = Assert.Single(sink.Updates.SelectMany(u => u.Events).OfType<PlayerRemoved>(), r => r.Seat == 0);
        Assert.Equal(RemovalReason.Left, removed.Reason);
        Assert.Equal(finalStack, removed.CashOut);
        Assert.Null(actor.Current.State.Seats[0]);
        Assert.True((await actor.ReadCashAsync()).Conserved);
    }

    /// <summary>
    /// SEC-S1-180 / PRV-17: em WaitingForPlayers (inclusive na janela de 10 s da recompra de outro), a saída decidida pelo
    /// servidor executa LeaveTable na hora, com o stack inteiro, sem esperar a próxima mão.
    /// </summary>
    [Fact]
    public async Task PRV_17_server_removal_in_waiting_during_another_players_rebuy_window_leaves_immediately()
    {
        var (actor, clock, sink) = CreatePrivate(seed: 17);
        await using var _ = actor;
        for (var seat = 0; seat < 4; seat++)
            Assert.True((await actor.SitAsync(seat, $"h{seat}", 200)).Ok);

        // Todos dão all-in para pelo menos um zerar e abrir a janela de recompra de 10 s em WaitingForPlayers.
        await PlayHandAsync(actor, allIn: true);
        clock.AdvanceTo(actor.Current.State.NextHandAtMs);
        await actor.InvokeAsync(_ => 0);

        Assert.Equal(TablePhase.WaitingForPlayers, actor.Current.State.Phase);
        var alive = actor.Current.State.Seats.First(s => s is { Stack: > 0 })!;
        var expectedStack = alive.Stack;

        Assert.True(await actor.MarkServerRemovalAsync(alive.Seat, alive.PlayerId));
        Assert.Null(actor.Current.State.Seats[alive.Seat]);
        var removed = Assert.Single(sink.Updates.SelectMany(u => u.Events).OfType<PlayerRemoved>(), r => r.Seat == alive.Seat);
        Assert.Equal((RemovalReason.Left, expectedStack), (removed.Reason, removed.CashOut));
        Assert.True((await actor.ReadCashAsync()).Conserved);
    }

    /// <summary>03 §3.12.6: na mesa privada, bot quebrado sai no cleanup com CashOut 0 e sem RebuyOffered.</summary>
    [Fact]
    public async Task Busted_bot_on_private_table_leaves_at_cleanup_without_rebuy_offer()
    {
        var (actor, clock, sink) = CreatePrivate(seed: 19);
        await using var _ = actor;
        Assert.True((await actor.SitAsync(0, "h0", 200)).Ok);
        Assert.True((await actor.SitAsync(1, "h1", 200)).Ok);
        Assert.True((await actor.SeatBotAsync(2, "b2", 200, BotProfile.Aggressive)).Ok);
        Assert.True((await actor.SeatBotAsync(3, "b3", 200, BotProfile.Aggressive)).Ok);

        // Garante que um bot vá all-in e quebre na mão (buscando uma seed ou forçando todos all-in).
        await PlayHandAsync(actor, allIn: true);
        var bustedBots = actor.Current.State.Seats.Where(s => s is { IsBot: true, Stack: 0 }).Select(s => s!.Seat).ToList();
        Assert.NotEmpty(bustedBots);

        clock.AdvanceTo(actor.Current.State.NextHandAtMs);
        await actor.InvokeAsync(_ => 0);

        var events = sink.Updates.SelectMany(u => u.Events).ToList();
        foreach (var seat in bustedBots)
        {
            Assert.Null(actor.Current.State.Seats[seat]);
            Assert.DoesNotContain(events.OfType<RebuyOffered>(), o => o.Seat == seat);
            var rem = Assert.Single(events.OfType<PlayerRemoved>(), r => r.Seat == seat);
            Assert.Equal((RemovalReason.Left, 0L), (rem.Reason, rem.CashOut));
        }
        Assert.True((await actor.ReadCashAsync()).Conserved);
    }

    private static async Task PlayHandAsync(TableActor actor, bool allIn)
    {
        for (var step = 0; step < 200 && actor.Current.State.Phase == TablePhase.InHand; step++)
        {
            var hand = actor.Current.State.Hand!;
            if (hand.Phase == HandPhase.ChoosingReveal)
            {
                foreach (var p in hand.Players.Values.Where(p => !p.Folded && p.ChosenSlot is null))
                    await actor.SubmitAsync(new PlayHand(new ChooseReveal(p.Seat, 0)));
            }
            else if (hand.Phase == HandPhase.Betting && hand.ToActSeat is { } seat)
            {
                var legal = BettingRules.Legal(hand, seat)!;
                var action = allIn && legal.AllInAmount is not null ? BetAction.AllIn
                    : legal.CanCheck ? BetAction.Check
                    : BetAction.Call;
                await actor.SubmitAsync(new PlayHand(new PlaceBet(seat, hand.TurnId, action)));
            }
            else if (hand.Phase == HandPhase.HitOrStay && hand.ToActSeat is { } hitSeat)
            {
                await actor.SubmitAsync(new PlayHand(new HitOrStay(hitSeat, hand.TurnId, HitDecision.Stay)));
            }
        }
    }
}
