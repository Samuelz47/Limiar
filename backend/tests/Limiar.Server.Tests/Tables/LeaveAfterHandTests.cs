using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>CASH-05 e PROJ-11 (D-305) no nível do actor: marca de saída ao fim, saída no intervalo e as corridas com a limpeza.</summary>
public sealed class LeaveAfterHandTests
{
    [Fact]
    public async Task CASH_05_marking_and_cancelling_sets_a_state_without_version_or_events()
    {
        await using var t = await StartedAsync();
        var hand = t.State.Hand!.HandId;
        var (version, updates) = (t.Actor.Current.StateVersion, t.Updates.Count);

        foreach (var enabled in new[] { true, true, false, false, true, false })
        {
            Assert.True((await MarkAsync(t, 0, hand, enabled)).Ok);
            Assert.Equal(enabled, t.State.Seats[0]!.LeaveAfterHand);
            Assert.All(t.State.Seats.Skip(1), s => Assert.False(s?.LeaveAfterHand ?? false));
        }
        Assert.Equal(version, t.Actor.Current.StateVersion);
        Assert.Equal(updates, t.Updates.Count);

        await PlayAsync(t);
        Assert.True((await MarkAsync(t, 0, hand)).Ok); // no intervalo também vale
        Assert.True((await MarkAsync(t, 0, hand, false)).Ok);
        await CleanupAsync(t);
        Assert.Equal(2, t.State.HandNumber); // cancelou a tempo: joga a próxima e paga o ante
        Assert.Equal(10, t.State.Hand!.Players[0].HandContrib);
        Assert.Empty(t.Events.OfType<PlayerRemoved>());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CASH_05_marked_players_leave_once_with_the_final_stack_before_the_next_ante(bool allIn, bool drain)
    {
        await using var t = await StartedAsync(5);
        var hand = t.State.Hand!.HandId;
        for (var seat = 0; seat < 5; seat++) Assert.True((await MarkAsync(t, seat, hand)).Ok);
        await PlayAsync(t, allIn);
        Assert.True((await MarkAsync(t, 4, hand, false)).Ok);
        var stacks = t.State.Seats.Select(s => s?.Stack ?? 0).ToArray();
        if (allIn) Assert.Contains(0, stacks.Take(4)); // há quem saia zerado
        Assert.Empty(t.Events.OfType<PlayerRemoved>());
        if (drain) await t.Actor.DrainAsync();
        await CleanupAsync(t);

        var removed = t.Events.OfType<PlayerRemoved>().OrderBy(r => r.Seat).ToList();
        Assert.Equal(drain ? 5 : 4, removed.Count);
        Assert.All(removed, r => Assert.Equal((stacks[r.Seat], RemovalReason.Left), (r.CashOut, r.Reason)));
        Assert.DoesNotContain(t.Events.OfType<RebuyOffered>(), o => o.Seat < 4);
        for (var seat = 0; seat < 4; seat++) Assert.Null(t.State.Seats[seat]);
        Assert.Equal(1, t.State.HandNumber);
        // A saída vem antes da limpeza da mão, com ela ainda liquidada.
        var events = t.Events.ToList();
        Assert.True(events.FindIndex(e => e is PlayerRemoved) < events.FindIndex(e => e is HandCleared));
        Assert.True((await t.Actor.ReadCashAsync()).Conserved);

        if (drain) return;
        Assert.True((await t.Actor.SitAsync(0, "newcomer", 500)).Ok); // PROJ-11: o novo ocupante não herda
        Assert.False(t.State.Seats[0]!.LeaveAfterHand);
        Assert.Equal("NOT_SEATED", (await MarkAsync(t, 0, hand)).Code);
    }

    [Fact]
    public async Task CASH_05_marked_human_leaves_in_the_bot_swap_cleanup_too()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(3);
        Assert.True((await t.Actor.SeatBotAsync(3, "bot-3", 1000, BotProfile.Conservative)).Ok);
        Assert.True((await MarkAsync(t, 1, t.State.Hand!.HandId)).Ok);
        var swap = t.Actor.ReleaseBotAtCleanupAsync(3);
        await PlayAsync(t);
        await CleanupAsync(t);

        Assert.True(await swap);
        Assert.Equal([1, 3], t.Events.OfType<PlayerRemoved>().Select(r => r.Seat));
        Assert.Null(t.State.Seats[1]);
        Assert.Null(t.State.Seats[3]);
    }

    [Fact]
    public async Task CASH_05_leaving_normally_or_by_afk_clears_the_mark_and_removes_once()
    {
        await using var t = await StartedAsync(6);
        var hand = t.State.Hand!.HandId;
        Assert.True((await MarkAsync(t, 0, hand)).Ok);
        Assert.True((await MarkAsync(t, 1, hand)).Ok);
        Assert.True((await t.Actor.LeaveAsync(0, "human-0")).Ok);
        Assert.False(t.State.Seats[0]!.LeaveAfterHand);
        Assert.Equal("NOT_SEATED", (await MarkAsync(t, 0, hand)).Code); // já está saindo
        Assert.Equal("NOT_SEATED", (await SettledAsync(t, 0, hand)).Code);
        // Mão 1 joga até a limpeza: assento 0 já saiu (LeaveAsync), assento 1 sai pela marca; 4 seguem para a mão 2.
        await PlayAsync(t);
        await CleanupAsync(t);
        Assert.Equal((2L, TablePhase.InHand), (t.State.HandNumber, t.State.Phase));
        Assert.Single(t.Events.OfType<PlayerRemoved>(), r => r.Seat == 0);
        Assert.Single(t.Events.OfType<PlayerRemoved>(), r => r.Seat == 1); // a marca o tirou na limpeza
        // Na mão 2, o primeiro da ordem é marcado e estoura 2 prazos seguidos (revelação + aposta): sai por AFK, sem remoção dupla.
        var afk = t.State.Hand!.ActionOrder[0];
        Assert.True((await MarkAsync(t, afk, t.State.Hand.HandId)).Ok);
        for (var i = 0; i < 40 && t.Clock.NextDueMs is not null; i++) await NextDueAsync(t);
        Assert.Equal(RemovalReason.Afk, Assert.Single(t.Events.OfType<PlayerRemoved>(), r => r.Seat == afk).Reason);
        Assert.All(t.State.Seats, s => Assert.False(s?.LeaveAfterHand ?? false));
        Assert.True((await t.Actor.ReadCashAsync()).Conserved);
    }

    [Fact]
    public async Task CASH_05_refusals_have_no_effect_and_never_fold()
    {
        await using var t = await StartedAsync();
        Assert.True((await t.Actor.SitAsync(4, "human-4", 1000)).Ok); // espera a próxima: não participa desta
        var hand = t.State.Hand!.HandId;
        var before = t.Actor.Current;

        Assert.Equal("WRONG_PHASE", (await SettledAsync(t, 0, hand)).Code);
        foreach (var wrong in new[] { Guid.Empty, Guid.NewGuid() })
        {
            Assert.Equal("STALE_TURN", (await SettledAsync(t, 0, wrong)).Code);
            Assert.Equal("STALE_TURN", (await MarkAsync(t, 0, wrong)).Code);
        }
        foreach (var seat in new[] { 4, 5 })
        {
            Assert.Equal("NOT_SEATED", (await SettledAsync(t, seat, hand)).Code);
            Assert.Equal("NOT_SEATED", (await MarkAsync(t, seat, hand)).Code);
        }
        Assert.Equal("NOT_SEATED", (await t.Actor.SetLeaveAfterHandAsync(0, "human-1", hand, true)).Code);
        Assert.Equal("NOT_SEATED", (await t.Actor.LeaveSettledHandAsync(-1, "human-1", hand)).Code);
        Assert.Same(before, t.Actor.Current);

        await PlayAsync(t);
        var stack = t.State.Seats[0]!.Stack;
        Assert.True((await SettledAsync(t, 0, hand)).Ok);
        Assert.Equal("NOT_SEATED", (await SettledAsync(t, 0, hand)).Code);
        Assert.Equal(stack, Assert.Single(t.Events.OfType<PlayerRemoved>()).CashOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CASH_05_the_queue_orders_cancel_and_cleanup(bool cancelFirst)
    {
        await using var t = await StartedAsync(6);
        var hand = t.State.Hand!.HandId;
        Assert.True((await MarkAsync(t, 0, hand)).Ok);
        await PlayAsync(t);

        Task<TableResult> cancel, late;
        using (var gate = new ManualResetEventSlim())
        {
            var held = t.Actor.InvokeAsync(_ => { gate.Wait(TimeSpan.FromSeconds(20)); return 0; });
            if (cancelFirst)
            {
                cancel = MarkAsync(t, 0, hand, false);
                t.Clock.AdvanceTo(t.State.NextHandAtMs);
            }
            else
            {
                t.Clock.AdvanceTo(t.State.NextHandAtMs);
                cancel = MarkAsync(t, 0, hand, false);
            }
            late = SettledAsync(t, 1, hand); // perdeu para a limpeza
            gate.Set();
            await held;
        }

        Assert.Equal(cancelFirst ? null : "NOT_SEATED", (await cancel).Code);
        Assert.Equal("STALE_TURN", (await late).Code);
        await t.SyncAsync();
        Assert.Equal((2L, TablePhase.InHand), (t.State.HandNumber, t.State.Phase));
        Assert.False(t.State.Hand!.Players[1].Folded);
        Assert.Equal(cancelFirst, t.State.InHand(0));
        Assert.Equal(cancelFirst ? 0 : 1, t.Events.OfType<PlayerRemoved>().Count());
    }

    [Fact]
    public async Task CASH_05_client_inbox_limit_and_cancelled_claim_leave_the_table_untouched()
    {
        await using var t = await StartedAsync();
        var hand = t.State.Hand!.HandId;
        await PlayAsync(t);
        using var gate = new ManualResetEventSlim();
        var held = t.Actor.InvokeAsync(_ => { gate.Wait(TimeSpan.FromSeconds(20)); return 0; });
        var claim = new TableClaim();
        _ = t.Actor.LeaveSettledHandAsync(0, "human-0", hand, claim);
        Assert.True(claim.TryCancel());

        var refused = 0;
        for (var i = 0; i < 200 && refused == 0; i++)
            if (MarkAsync(t, 1, hand, false) is { IsFaulted: true } f)
            {
                Assert.IsType<TableBusyException>(f.Exception!.InnerException);
                refused++;
            }
        Assert.Equal(1, refused);
        await Assert.ThrowsAsync<TableBusyException>(() => SettledAsync(t, 1, hand));
        gate.Set();
        await held;
        await t.SyncAsync();
        Assert.Equal(0, t.Actor.ClientPending);
        Assert.Empty(t.Events.OfType<PlayerRemoved>());
    }

    // ------------------------------------------------------------ apoio

    private static Task<TableResult> MarkAsync(TableHarness t, int seat, Guid hand, bool enabled = true) =>
        t.Actor.SetLeaveAfterHandAsync(seat, $"human-{seat}", hand, enabled);

    private static Task<TableResult> SettledAsync(TableHarness t, int seat, Guid hand) =>
        t.Actor.LeaveSettledHandAsync(seat, $"human-{seat}", hand);

    /// <summary>1ª mão em curso com <paramref name="players"/> humanos.</summary>
    private static async Task<TableHarness> StartedAsync(int players = 4)
    {
        var t = TableHarness.Create();
        if (players > 4)
        {
            // Segura o início com a troca de bot, para todos entrarem na 1ª mão.
            Assert.True((await t.Actor.SeatBotAsync(5, "bot-hold", 1000, BotProfile.Conservative)).Ok);
            Assert.True(await t.Actor.ReleaseBotAtCleanupAsync(5));
        }
        await t.SeatHumansAsync(players);
        t.Actor.ResumeStart();
        await t.SyncAsync();
        Assert.Equal((TablePhase.InHand, players), (t.State.Phase, t.State.Hand!.Players.Count));
        return players > 4 ? Forget(t) : t;
    }

    /// <summary>O bot que segurou o início já saiu: os testes contam só as remoções seguintes.</summary>
    private static TableHarness Forget(TableHarness t)
    {
        t.Sink.Clear();
        return t;
    }

    /// <summary>Joga até a liquidação: passa/paga, ou tudo; bots agem pelo relógio.</summary>
    private static async Task PlayAsync(TableHarness t, bool allIn = false)
    {
        for (var i = 0; i < 300 && t.State.Phase == TablePhase.InHand; i++)
        {
            var h = t.State.Hand!;
            var seat = h.Phase == HandPhase.ChoosingReveal
                ? h.ActionOrder.FirstOrDefault(s => !h.Players[s].Folded && h.Players[s].ChosenSlot is null && !t.State.Seats[s]!.IsBot, -1)
                : h.ToActSeat is { } s && !t.State.Seats[s]!.IsBot ? s : -1;
            if (seat < 0)
            {
                t.Clock.AdvanceTo(t.Clock.NextDueMs!.Value);
                await t.SyncAsync();
                continue;
            }
            EngineCommand[] options = h.Phase switch
            {
                HandPhase.ChoosingReveal => [new ChooseReveal(seat, 0)],
                HandPhase.HitOrStay => [new HitOrStay(seat, h.TurnId, HitDecision.Stay)],
                _ when allIn => [new PlaceBet(seat, h.TurnId, BetAction.AllIn), new PlaceBet(seat, h.TurnId, BetAction.Call)],
                _ => [new PlaceBet(seat, h.TurnId, BetAction.Check), new PlaceBet(seat, h.TurnId, BetAction.Call)],
            };
            var ok = false;
            foreach (var c in options)
                if (ok = (await t.Actor.SubmitAsync(new PlayHand(c))).Ok) break;
            Assert.True(ok, $"{h.Phase} no assento {seat}");
        }
        Assert.Equal(TablePhase.HandComplete, t.State.Phase);
    }

    private static async Task NextDueAsync(TableHarness t)
    {
        t.Clock.AdvanceTo(t.Clock.NextDueMs!.Value);
        await t.SyncAsync();
    }

    private static async Task CleanupAsync(TableHarness t)
    {
        t.Clock.AdvanceTo(t.State.NextHandAtMs);
        await t.SyncAsync();
    }
}
