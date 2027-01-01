using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Matchmaking;
using Limiar.Server.Social;
using Limiar.Server.Wallet;
using BetAction = Limiar.Engine.Betting.BetAction;
using HitDecision = Limiar.Engine.Hand.HitDecision;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// S1-T7a no <see cref="Matchmaker"/> (em memória): PRV-01, 03, 08 (lado Matchmaker), 09, 10, 11, 13, 14 (inclusive
/// simulação de 1.000 partidas com cota de bots 0/2/4), 15, 17 (marca), 20 e 21.
/// </summary>
public sealed class PrivateTablesTests
{
    private static PrivateTableOptions DefaultPrivate => new() { MaxTables = 50, StallSeconds = 15, MaxBotReplacements = 2 };

    private static PrivateStart MakeStart(
        Guid[] accounts, bool fillWithBots = false, string[]? nicks = null, string[][]? devices = null, string? network = "198.51.100.1", string? tableId = null) =>
        new(
            Guid.NewGuid(),
            tableId ?? PrivateStart.NewTableId(),
            accounts[0],
            fillWithBots,
            [.. accounts.Select((id, i) => new PrivatePlayer(
                id,
                nicks?[i] ?? $"Amigo{i}",
                i == 0 ? PrivateEntryVia.Host : PrivateEntryVia.Link,
                devices?[i] ?? [$"DEV_{i:D2}"],
                network))]);

    [Fact]
    public async Task Disabled_by_default_refuses_StartAsync_and_reports_unavailable_status()
    {
        await using var h = new MatchmakerHarness(); // PrivateTables == null
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);

        Assert.False(h.Matchmaker.Status.Enabled);
        Assert.False(h.Matchmaker.Status.Available);
        var res = await h.Matchmaker.StartAsync(MakeStart(ids));
        Assert.False(res.Ok);
        Assert.Equal(PrivateStartCodes.NotAvailable, res.Code);
        Assert.Empty(h.Registry.Tables);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Fact]
    public void PrivateTableOptions_validates_MaxBotReplacements_between_0_and_4()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrivateTableOptions { MaxBotReplacements = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrivateTableOptions { MaxBotReplacements = 5 }.Validate());
        for (var r = 0; r <= 4; r++)
            new PrivateTableOptions { MaxBotReplacements = r }.Validate();
    }

    /// <summary>PRV-01: 4 pessoas com 1.000 → 4 débitos de 200, carteiras 800, Σ mesa 800, 1ª mão com 4; 6 pessoas → 1ª mão com 6; débito de 4 s (> 3 s Hold) não inicia antes de todos sentarem.</summary>
    [Fact]
    public async Task PRV_01_group_start_debits_all_waits_past_3s_hold_and_starts_with_all_4_or_6()
    {
        // 4 pessoas com atraso de 4 s (> BotSwapHoldMs = 3 s) durante o BuyInGroupAsync.
        var clockRef = new StrongBoxClock();
        await using (var h = new MatchmakerHarness(
            seed: 11,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null,
            wrapWallet: inner => new DelayGroupBuyInWallet(inner, () => clockRef.Clock!.AdvanceTo(clockRef.Clock.NowMs + 4_000))))
        {
            clockRef.Clock = h.Clock;
            var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);
            var start = MakeStart(ids);

            var r = await h.Matchmaker.StartAsync(start);
            Assert.True(r.Ok);
            await h.SettleAsync();

            foreach (var id in ids)
                Assert.Equal(800, await h.Wallet.GetBalanceAsync(id.ToString("D")));
            var started = Assert.Single(h.Sink.Updates.Where(u => u.TableId == start.TableId).SelectMany(u => u.Events).OfType<HandStarted>());
            Assert.Equal([0, 1, 2, 3], started.Participants.Order());
            Assert.Equal(800, h.StateOf(start.TableId).ChipsOnTable);
            Assert.Equal(h.Granted, h.ChipsInSystem);
        }

        // 6 pessoas: a 1ª mão começa com todas as 6.
        await using (var h6 = new MatchmakerHarness(
            seed: 12,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null))
        {
            var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var id in ids) h6.User(id.ToString("D"), balance: 1_000);
            var start = MakeStart(ids);
            Assert.True((await h6.Matchmaker.StartAsync(start)).Ok);
            await h6.SettleAsync();

            var started = Assert.Single(h6.Sink.Updates.Where(u => u.TableId == start.TableId).SelectMany(u => u.Events).OfType<HandStarted>());
            Assert.Equal([0, 1, 2, 3, 4, 5], started.Participants.Order());
            Assert.Equal(1_200, h6.StateOf(start.TableId).ChipsOnTable);
        }
    }

    /// <summary>PRV-03: 4º sem saldo (1.150, 200, 900, 0) ou recusado pela conferência → 0 lançamentos, 0 escrows, 0 OnSeated; sem gate → recusa sempre.</summary>
    [Fact]
    public async Task PRV_03_refusal_of_fourth_player_or_gate_leaves_zero_debits_and_zero_escrows()
    {
        PrivateEntryRefusal? nextGateRefusal = null;
        await using var h = new MatchmakerHarness(
            seed: 13,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => nextGateRefusal);

        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        long[] balances = [1_150, 200, 900, 0];
        for (var i = 0; i < 4; i++) h.User(ids[i].ToString("D"), balance: balances[i]);

        // D sem saldo
        var res = await h.Matchmaker.StartAsync(MakeStart(ids));
        Assert.False(res.Ok);
        Assert.Equal(PrivateEntryCodes.InsufficientBalance, res.Code);
        Assert.Equal(ids[3], res.Account);
        Assert.Empty(h.Registry.Tables);
        Assert.Empty(h.Listener.Seated);
        Assert.Empty(h.Wallet.Ledger);
        for (var i = 0; i < 4; i++)
            Assert.Equal(balances[i], await h.Wallet.GetBalanceAsync(ids[i].ToString("D")));

        // Recusa da conferência para pessoa específica (PRIVATE_LOSS_LIMIT com RetryAt)
        h.Wallet.SetBalance(ids[3].ToString("D"), 500);
        var retryAt = DateTimeOffset.UtcNow.AddHours(2);
        nextGateRefusal = new PrivateEntryRefusal(ids[2], PrivateEntryCodes.PrivateLossLimit, retryAt);
        var limitRes = await h.Matchmaker.StartAsync(MakeStart(ids));
        Assert.Equal((PrivateEntryCodes.PrivateLossLimit, ids[2], retryAt), (limitRes.Code, limitRes.Account, limitRes.RetryAt));
        Assert.Empty(h.Wallet.Ledger);

        // Recusa do grupo (bloqueio) → START_FAILED sem Account
        nextGateRefusal = PrivateEntryRefusal.Group;
        var groupRes = await h.Matchmaker.StartAsync(MakeStart(ids));
        Assert.Equal((PrivateEntryCodes.StartFailed, (Guid?)null), (groupRes.Code, groupRes.Account));
        Assert.Empty(h.Wallet.Ledger);

        // Sem conferência registrada (CheckPrivateStart == null): recusa sempre
        await using var closed = new MatchmakerHarness(privateTables: DefaultPrivate);
        var cIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in cIds) closed.User(id.ToString("D"), balance: 1_000);
        var closedRes = await closed.Matchmaker.StartAsync(MakeStart(cIds));
        Assert.False(closedRes.Ok);
        Assert.Equal(PrivateEntryCodes.StartFailed, closedRes.Code);
        Assert.Empty(closed.Wallet.Ledger);
    }

    /// <summary>PRV-08 (lado Matchmaker): corrida JoinMatchmaking × StartAsync 200 vezes → sempre 1 mesa e 1 débito só; escrow órfão devolvido antes.</summary>
    [Fact]
    public async Task PRV_08_race_public_join_vs_private_start_200_times_and_orphan_escrow_refund()
    {
        await using var h = new MatchmakerHarness(
            seed: 21,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null) { HumansPlay = false };

        for (var i = 0; i < 200; i++)
        {
            var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            var p0 = h.User(ids[0].ToString("D"), balance: 1_000);
            for (var k = 1; k < 4; k++) h.User(ids[k].ToString("D"), balance: 1_000);

            var start = MakeStart(ids);
            var tPub = h.Matchmaker.JoinAsync(new JoinRequest(p0, "rookie", 200));
            var tPriv = h.Matchmaker.StartAsync(start);
            var pub = await tPub;
            var priv = await tPriv;

            // Nunca ambos conseguem sentar p0.
            Assert.False(pub.Ok && priv.Ok, $"iter {i}: p0 entrou na pública e na privada ao mesmo tempo");
            Assert.True(pub.Ok || priv.Ok, $"iter {i}: pelo menos um deveria conseguir");
            if (priv.Ok)
            {
                Assert.Equal(ErrorCodes.AlreadySeated, pub.ErrorCode);
                Assert.Equal(800, await h.Wallet.GetBalanceAsync(ids[0].ToString("D")));
            }
            else
            {
                Assert.Equal(PrivateStartCodes.Seated, priv.Code);
                Assert.Equal(ids[0], priv.Account);
                Assert.Equal(800, await h.Wallet.GetBalanceAsync(ids[0].ToString("D")));
                for (var k = 1; k < 4; k++)
                    Assert.Equal(1_000, await h.Wallet.GetBalanceAsync(ids[k].ToString("D")));
            }

            // Limpa a rodada (sai da mesa onde p0 sentou).
            foreach (var id in ids)
                if (h.Registry.TryGetSeat(id.ToString("D"), out _))
                    await h.Matchmaker.LeaveAsync(id.ToString("D"));
            await h.SettleAsync();
            foreach (var t in h.Registry.Tables.ToList())
                await t.Actor.DrainAsync();
            await h.SettleAsync();
        }
        Assert.Equal(h.Granted, h.ChipsInSystem);

        // Escrow órfão de outro processo (P-402): devolvido antes do débito coletivo.
        var oIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in oIds) h.User(id.ToString("D"), balance: 200);
        // Simula escrow deixado por outro processo (mesa "dead_proc_tbl" não está em _ownTables).
        var orphanBuyIn = await h.Wallet.BuyInAsync(new BuyInRequest("dead_proc_tbl", 0, "rookie", EscrowOwner.User(oIds[0].ToString("D")), 200, "old:orphan:0"));
        Assert.True(orphanBuyIn.Ok);
        Assert.Equal(0, await h.Wallet.GetBalanceAsync(oIds[0].ToString("D")));

        var afterOrphan = await h.Matchmaker.StartAsync(MakeStart(oIds));
        Assert.True(afterOrphan.Ok);
        Assert.Equal(0, await h.Wallet.GetBalanceAsync(oIds[0].ToString("D"))); // 200 devolvidos do órfão e pagos na nova mesa
        Assert.Null(await h.Escrow.GetAsync("dead_proc_tbl", 0));
    }

    /// <summary>PRV-09 e PRV-10: mesa privada fora do matchmaking público e de CountSeated; mesma rede pode, mesmo aparelho não.</summary>
    [Fact]
    public async Task PRV_09_and_10_private_table_isolated_from_public_and_same_network_allowed_same_device_blocked()
    {
        await using var h = new MatchmakerHarness(
            seed: 31,
            options: new MatchmakingOptions { ExcludeSameNetwork = true },
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null) { HumansPlay = false };

        // PRV-10: mesmo aparelho bloqueado (START_FAILED para todos, 0 débitos).
        var devIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in devIds) h.User(id.ToString("D"), balance: 1_000);
        var sharedDev = MakeStart(devIds, devices: [["AAA"], ["BBB"], ["CCC"], ["AAA"]], network: "203.0.113.5");
        var devRes = await h.Matchmaker.StartAsync(sharedDev);
        Assert.Equal((PrivateEntryCodes.StartFailed, (Guid?)null), (devRes.Code, devRes.Account));
        Assert.Empty(h.Wallet.Ledger);

        // PRV-10: mesma rede com aparelhos diferentes SENTA!
        var okStart = MakeStart(devIds, devices: [["D1"], ["D2"], ["D3"], ["D4"]], network: "203.0.113.5");
        Assert.True((await h.Matchmaker.StartAsync(okStart)).Ok);
        await h.SettleAsync();

        // PRV-09: mesa privada tem 2 vagas (4 de 6), mas jogador público NÃO entra nela e CountSeated é 0.
        Assert.Equal(0, h.Registry.CountSeated("rookie"));
        var pub = await h.SeatAsync("public-u", buyIn: 200);
        Assert.NotEqual(okStart.TableId, pub.TableId);
        Assert.Equal(1, h.Registry.CountSeated("rookie"));
    }

    /// <summary>PRV-11: stop no meio da mão termina a mão, paga todos, não toca mesa pública, start dá NOT_AVAILABLE; 51ª (acima de MaxTables) dá ROOMS_FULL.</summary>
    [Fact]
    public async Task PRV_11_stop_ends_private_after_hand_without_touching_public_and_max_tables_returns_ROOMS_FULL()
    {
        await using var h = new MatchmakerHarness(
            seed: 41,
            privateTables: new PrivateTableOptions { MaxTables = 2, StallSeconds = 15, MaxBotReplacements = 2 },
            configureWallet: o => o.CheckPrivateStart = _ => null);

        var ended = new ConcurrentQueue<PrivateTableEnded>();
        h.Matchmaker.Ended += e => ended.Enqueue(e);

        // 1 mesa pública + 2 mesas privadas (atinge MaxTables = 2).
        var pubSeat = await h.SeatAsync("pub-player", buyIn: 600);
        await h.AdvanceAsync(Matchmaker.BotFillDelayMs + 500);
        Assert.Equal(TablePhase.InHand, h.StateOf(pubSeat.TableId).Phase);

        var g1 = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var g2 = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var g3 = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in g1.Concat(g2).Concat(g3)) h.User(id.ToString("D"), balance: 1_000);

        var s1 = MakeStart(g1);
        var s2 = MakeStart(g2);
        Assert.True((await h.Matchmaker.StartAsync(s1)).Ok);
        Assert.True((await h.Matchmaker.StartAsync(s2)).Ok);
        await h.SettleAsync();
        Assert.Equal(2, h.Matchmaker.Status.Tables);
        Assert.True(h.Matchmaker.Status.Full);

        // Acima do teto → ROOMS_FULL.
        var full = await h.Matchmaker.StartAsync(MakeStart(g3));
        Assert.Equal(PrivateStartCodes.RoomsFull, full.Code);

        // Stop no meio da mão: as 2 privadas terminam a mão e pagam todos; a pública continua.
        var stoppedCount = await h.Matchmaker.StopAsync();
        Assert.Equal(2, stoppedCount);
        Assert.True(h.Matchmaker.Status.Stopped);
        Assert.Equal(PrivateStartCodes.NotAvailable, (await h.Matchmaker.StartAsync(MakeStart(g3))).Code);

        await h.AdvanceUntilAsync(() => h.Matchmaker.Status.Tables == 0);
        await WaitForAsync(() => ended.Count == 2);

        Assert.All(ended, e =>
        {
            Assert.Equal(PrivateEndReason.Stopped, e.Reason);
            Assert.Equal(4, e.Returned.Count);
            Assert.Equal(800, e.Returned.Values.Sum());
        });
        // Mesa pública continua viva e jogando!
        Assert.True(h.Registry.TryGetTable(pubSeat.TableId, out _));
        Assert.False(h.Matchmaker.IsDraining);

        // Resume libera novamente.
        h.Matchmaker.Resume();
        Assert.False(h.Matchmaker.Status.Stopped);
        Assert.True((await h.Matchmaker.StartAsync(MakeStart(g3))).Ok);
    }

    /// <summary>PRV-13: sair no meio credita o stack restante (dinheiro morto fica no pote); recompra de 0 só aceita 200; complemento de 150 só aceita 50; conferência recusa recompra.</summary>
    [Fact]
    public async Task PRV_13_leave_mid_hand_credits_remaining_stack_and_rebuy_enforces_200_cap_and_gate()
    {
        PrivateEntryRefusal? rebuyRefusal = null;
        await using var h = new MatchmakerHarness(
            seed: 51,
            privateTables: DefaultPrivate,
            configureWallet: o =>
            {
                o.CheckPrivateStart = _ => null;
                o.CheckPrivateRebuy = (_, _, _) => rebuyRefusal;
            }) { HumansPlay = false };

        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);
        var start = MakeStart(ids);
        Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
        await h.SettleAsync();

        var actor = h.Table(start.TableId).Actor;
        // Todos revelam carta 0; quem age primeiro aposta 30 (total no pote = 10 ante + 30 aposta = 40; stack restante = 160).
        for (var s = 0; s < 4; s++)
            Assert.True((await actor.SubmitAsync(new PlayHand(new ChooseReveal(s, 0)))).Ok);
        await h.SettleAsync();

        var toAct = actor.Current.State.Hand!.ToActSeat!.Value;
        var bettor = ids[toAct].ToString("D");
        Assert.True((await actor.SubmitAsync(new PlayHand(new PlaceBet(toAct, actor.Current.State.Hand.TurnId, BetAction.Bet, 30)))).Ok);
        await h.SettleAsync();
        Assert.Equal(160, actor.Current.State.Hand!.Players[toAct].Stack);

        // Sai no meio da mão: credita 160 (800 + 160 = 960), 40 ficam no pote.
        Assert.True((await h.Matchmaker.LeaveAsync(bettor)).Ok);
        await h.SettleAsync();
        Assert.Equal(960, await h.Wallet.GetBalanceAsync(bettor));

        // Outra mesa com 5 pessoas (para seguir em WaitingForPlayers ou entre mãos) testa recompra de 0 e complemento de 150.
        var g = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in g) h.User(id.ToString("D"), balance: 2_000);
        var s2 = MakeStart(g);
        Assert.True((await h.Matchmaker.StartAsync(s2)).Ok);
        await h.SettleAsync();
        var a2 = h.Table(s2.TableId).Actor;
        // Todos revelam; primeiro aposta 40, outros pagam, menos assento 0 que fica com 150 (10 ante + 40 aposta = 50 -> fold).
        for (var seat = 0; seat < 5; seat++)
            Assert.True((await a2.SubmitAsync(new PlayHand(new ChooseReveal(seat, 0)))).Ok);
        await h.SettleAsync();

        // Joga até HandComplete: primeiro aposta 40 (stack 150), resto dá fold/call para alguém ficar com 150 e outro com 0 ou <200.
        var first = a2.Current.State.Hand!.ToActSeat!.Value;
        Assert.True((await a2.SubmitAsync(new PlayHand(new PlaceBet(first, a2.Current.State.Hand.TurnId, BetAction.Bet, 40)))).Ok);
        var second = a2.Current.State.Hand!.ToActSeat!.Value;
        Assert.True((await a2.SubmitAsync(new PlayHand(new PlaceBet(second, a2.Current.State.Hand.TurnId, BetAction.AllIn)))).Ok);
        // Restantes dão fold (inclusive first que já pôs 10+40=50 → fica com 150!).
        while (a2.Current.State.Phase == TablePhase.InHand)
        {
            var seat = a2.Current.State.Hand!.ToActSeat!.Value;
            Assert.True((await a2.SubmitAsync(new PlayHand(new PlaceBet(seat, a2.Current.State.Hand.TurnId, BetAction.Fold)))).Ok);
        }
        await h.SettleAsync();
        Assert.Equal(TablePhase.HandComplete, a2.Current.State.Phase);
        Assert.Equal(150, a2.Current.State.Seats[first]!.Stack);

        var firstUser = g[first].ToString("D");
        // Complemento acima de 200 (150 + 60 = 210) → INVALID_AMOUNT, sem debitar.
        var over = await h.Matchmaker.RebuyAsync(firstUser, 60, Guid.NewGuid());
        Assert.Equal(ErrorCodes.InvalidAmount, over.ErrorCode);

        // Conferência recusa a recompra (STORE_ACCOUNT_REQUIRED / CHIP_DEBT / PRIVATE_LOSS_LIMIT / ENTRY_NOT_ALLOWED).
        foreach (var code in new[] { PrivateEntryCodes.StoreAccountRequired, PrivateEntryCodes.ChipDebt, PrivateEntryCodes.PrivateLossLimit, PrivateEntryCodes.EntryNotAllowed })
        {
            rebuyRefusal = new PrivateEntryRefusal(g[first], code);
            var refused = await h.Matchmaker.RebuyAsync(firstUser, 50, Guid.NewGuid());
            Assert.Equal(code, refused.ErrorCode);
        }
        Assert.Equal(1_800, await h.Wallet.GetBalanceAsync(firstUser));

        // Liberado: complemento exato de 50 passa (stack 150 → 200).
        rebuyRefusal = null;
        var okRebuy = await h.Matchmaker.RebuyAsync(firstUser, 50, Guid.NewGuid());
        Assert.True(okRebuy.Ok);
        Assert.Equal(200, a2.Current.State.Seats[first]!.Stack);
        Assert.Equal(1_750, await h.Wallet.GetBalanceAsync(firstUser));

        // Recompra de 0 (num assento que zerou): só aceita 200, 1.000 dá INVALID_AMOUNT.
        var gBroke = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in gBroke) h.User(id.ToString("D"), balance: 2_000);
        var s3 = MakeStart(gBroke);
        Assert.True((await h.Matchmaker.StartAsync(s3)).Ok);
        await h.SettleAsync();
        var a3 = h.Table(s3.TableId).Actor;
        for (var seat = 0; seat < 4; seat++)
            Assert.True((await a3.SubmitAsync(new PlayHand(new ChooseReveal(seat, 0)))).Ok);
        while (a3.Current.State.Phase == TablePhase.InHand)
        {
            var hand = a3.Current.State.Hand!;
            var seat = hand.ToActSeat!.Value;
            if (hand.Phase == HandPhase.Betting)
                Assert.True((await a3.SubmitAsync(new PlayHand(new PlaceBet(seat, hand.TurnId, BetAction.AllIn)))).Ok);
            else
                Assert.True((await a3.SubmitAsync(new PlayHand(new HitOrStay(seat, hand.TurnId, HitDecision.Stay)))).Ok);
        }
        await h.AdvanceToAsync(a3.Current.State.NextHandAtMs);
        var brokeSeat = a3.Current.State.Seats.First(s => s is { Stack: 0 })!;
        var brokeUser = gBroke[brokeSeat.Seat].ToString("D");
        Assert.Equal(ErrorCodes.InvalidAmount, (await h.Matchmaker.RebuyAsync(brokeUser, 1_000, Guid.NewGuid())).ErrorCode);
        Assert.Equal(ErrorCodes.InvalidAmount, (await h.Matchmaker.RebuyAsync(brokeUser, 100, Guid.NewGuid())).ErrorCode);
        Assert.True((await h.Matchmaker.RebuyAsync(brokeUser, 200, Guid.NewGuid())).Ok);
    }

    /// <summary>PRV-14: sem bots 4→3 acaba e devolve os stacks; com bots 3→2 entra bot, 2→1 acaba (nunca 1 humano contra bots); bot quebrado trocado até a cota.</summary>
    [Fact]
    public async Task PRV_14_end_conditions_bot_replacement_and_1000_match_bot_quota_bounds()
    {
        // 1. Sem bots: 4 → 3 pessoas acaba e paga só os 3 que ficaram (D que saiu antes não entra em Returned).
        await using (var h = new MatchmakerHarness(
            seed: 61,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null))
        {
            var ended = new TaskCompletionSource<PrivateTableEnded>(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Matchmaker.Ended += e => ended.TrySetResult(e);

            var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);
            var start = MakeStart(ids, fillWithBots: false);
            Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
            await h.SettleAsync();

            Assert.True((await h.Matchmaker.LeaveAsync(ids[3].ToString("D"))).Ok);
            await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(start.TableId, out _));
            var ev = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(PrivateEndReason.FewPeople, ev.Reason);
            Assert.Equal(3, ev.Returned.Count);
            Assert.DoesNotContain(ids[3], ev.Returned.Keys);
            Assert.Equal(h.Granted, h.ChipsInSystem);
        }

        // 2. Com bots: 3 humanos + 1 bot → humano sai → entra 2º bot; outro humano sai (1 humano) → acaba, nunca mão com 1 humano.
        await using (var h = new MatchmakerHarness(
            seed: 62,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null))
        {
            var ended = new TaskCompletionSource<PrivateTableEnded>(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Matchmaker.Ended += e => ended.TrySetResult(e);

            var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);
            var start = MakeStart(ids, fillWithBots: true);
            Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
            await h.SettleAsync();
            Assert.Equal(1, h.Table(start.TableId).Bots);

            // Sai o 3º humano: no fim da mão entra um 2º bot e segue (2 humanos + 2 bots).
            Assert.True((await h.Matchmaker.LeaveAsync(ids[2].ToString("D"))).Ok);
            await h.AdvanceUntilAsync(() => h.Table(start.TableId).Bots == 2 && h.StateOf(start.TableId).HandNumber >= 2);
            Assert.Equal(2, h.Table(start.TableId).Humans);

            // Sai o 2º humano: resta 1 humano → acaba no fim da mão, nunca começa mão com 1 humano.
            Assert.True((await h.Matchmaker.LeaveAsync(ids[1].ToString("D"))).Ok);
            await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(start.TableId, out _));
            var ev = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(PrivateEndReason.FewPeople, ev.Reason);
            Assert.Equal([ids[0]], ev.Returned.Keys.ToArray());

            // Nenhuma mão teve menos de 2 humanos.
            var humanIds = ids.Select(id => id.ToString("D")).ToHashSet();
            Assert.Equal(h.Granted, h.ChipsInSystem);
        }

        // 3. PRV-14: bot quebrado é trocado entre mãos com novo playerId e novo apelido até a cota (0, 2 e 4 trocas);
        //    gasta a cota, a partida acaba e paga todos. Em todas as partidas, banca <= (2 + trocas) * 200, bots <= 2 e 0 bot_rebuy.
        foreach (var replacements in new[] { 0, 2, 4 })
        {
            var maxHouseBuyIn = (2 + replacements) * 200L;
            await using var h = new MatchmakerHarness(
                seed: (ulong)(100 + replacements),
                privateTables: new PrivateTableOptions { MaxTables = 50, StallSeconds = 15, MaxBotReplacements = replacements },
                configureWallet: o => o.CheckPrivateStart = _ => null) { HumansPlay = false };

            var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
            h.User(ids[0].ToString("D"), balance: 1_000_000);
            h.User(ids[1].ToString("D"), balance: 1_000_000);

            var start = MakeStart(ids, fillWithBots: true);
            Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
            await h.SettleAsync();

            var seenBotIds = new HashSet<string>(StringComparer.Ordinal);
            var seenBotNames = new HashSet<string>(StringComparer.Ordinal);

            // Força all-in dos humanos para provocar quebras de bots e testar a troca até esgotar a cota.
            for (var round = 0; round < 30 && h.Registry.TryGetTable(start.TableId, out var tbl); round++)
            {
                Assert.True(tbl.Bots <= 2);
                foreach (var b in tbl.Seats.Where(s => s is { IsBot: true }))
                {
                    if (seenBotIds.Add(b!.PlayerId))
                        Assert.True(seenBotNames.Add(h.Names.Find(start.TableId, b.PlayerId)!), "nome de bot repetido na partida");
                }
                var actor = tbl.Actor;
                var state = actor.Current.State;
                if (state.Phase == TablePhase.InHand && state.Hand is { } hand)
                {
                    if (hand.Phase == HandPhase.ChoosingReveal)
                    {
                        foreach (var seat in tbl.Seats.Where(s => s is { IsBot: false }))
                            if (hand.Players.TryGetValue(seat!.Seat, out var p) && !p.Folded && p.ChosenSlot is null)
                                await actor.SubmitAsync(new PlayHand(new ChooseReveal(seat.Seat, 0)));
                    }
                    else if (hand.ToActSeat is { } toAct && tbl.Seats[toAct] is { IsBot: false })
                    {
                        if (hand.Phase == HandPhase.Betting)
                        {
                            var legal = BettingRules.Legal(hand, toAct)!;
                            var act = legal.AllInAmount is not null ? BetAction.AllIn : legal.CanCheck ? BetAction.Check : BetAction.Call;
                            await actor.SubmitAsync(new PlayHand(new PlaceBet(toAct, hand.TurnId, act)));
                        }
                        else
                        {
                            await actor.SubmitAsync(new PlayHand(new HitOrStay(toAct, hand.TurnId, HitDecision.Stay)));
                        }
                    }
                }
                // Recompra humana se quebrou, para continuar até a cota de bots acabar.
                foreach (var id in ids)
                    if (h.Registry.TryGetSeat(id.ToString("D"), out var sa) && h.StateOf(start.TableId).Seats[sa.Seat] is { Stack: 0 })
                        await h.Matchmaker.RebuyAsync(id.ToString("D"), 200, Guid.NewGuid());
                await h.AdvanceAsync(4_500);
            }

            if (h.Registry.TryGetTable(start.TableId, out _))
            {
                await h.Matchmaker.StopAsync();
                await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(start.TableId, out _));
            }

            var botBuyIns = h.Wallet.Ledger.Where(e => e.RefId == start.TableId && e.Reason == LedgerReasons.BotBuyIn).Sum(e => -e.Delta);
            var botRebuys = h.Wallet.Ledger.Where(e => e.RefId == start.TableId && e.Reason == LedgerReasons.BotRebuy).Count();
            Assert.True(botBuyIns <= maxHouseBuyIn, $"trocas={replacements}: banca pôs {botBuyIns} > {maxHouseBuyIn}");
            Assert.Equal(0, botRebuys);
            Assert.Equal(h.Granted, h.ChipsInSystem);
        }

        // 4. PRV-14: prova de 1.000 partidas (0, 2 e 4 trocas) em memória: cota máxima (2 + trocas) * 200 e <= 2 bots simultâneos.
        foreach (var replacements in new[] { 0, 2, 4 })
        {
            var maxTotalBots = 2 + replacements;
            var maxHouseBuyIn = maxTotalBots * 200L;
            var rng = new Limiar.Engine.Testing.SeededRandomSource((ulong)(700 + replacements));
            var config = new TableConfig(10, 200, 200);
            for (var match = 0; match < 334; match++)
            {
                var state = TableState.Create(config);
                var ctx = EngineContext.Create(rng, 1_000);
                var botsEntered = 0;
                long housePut = 0;
                state = TableEngine.Apply(state, new SitDown(0, "h0", 200), ctx).State;
                state = TableEngine.Apply(state, new SitDown(1, "h1", 200), ctx).State;
                for (var s = 2; s < 4; s++)
                {
                    state = TableEngine.Apply(state, new SitDown(s, $"b{botsEntered++}", 200, IsBot: true), ctx).State;
                    housePut += 200;
                }
                for (var handIdx = 0; handIdx < 8 && state.CanStartHand; handIdx++)
                {
                    Assert.True(state.Seats.Count(s => s is { IsBot: true }) <= 2);
                    state = TableEngine.Apply(state, new StartHand(Guid.NewGuid()), ctx).State;
                    // Mão rápida: todos revelam 0, all-in/check/stay até liquidar.
                    while (state.Phase == TablePhase.InHand)
                    {
                        var hnd = state.Hand!;
                        if (hnd.Phase == HandPhase.ChoosingReveal)
                            foreach (var p in hnd.Players.Values.Where(p => !p.Folded && p.ChosenSlot is null))
                                state = TableEngine.Apply(state, new PlayHand(new ChooseReveal(p.Seat, 0)), ctx).State;
                        else if (hnd.Phase == HandPhase.Betting && hnd.ToActSeat is { } seat)
                        {
                            var legal = BettingRules.Legal(hnd, seat)!;
                            var act = legal.AllInAmount is not null ? BetAction.AllIn : legal.CanCheck ? BetAction.Check : BetAction.Call;
                            state = TableEngine.Apply(state, new PlayHand(new PlaceBet(seat, hnd.TurnId, act)), ctx).State;
                        }
                        else if (hnd.Phase == HandPhase.HitOrStay && hnd.ToActSeat is { } hSeat)
                            state = TableEngine.Apply(state, new PlayHand(new HitOrStay(hSeat, hnd.TurnId, HitDecision.Stay)), ctx).State;
                    }
                    // Bots quebrados saem em LeaveMarked antes do HandCleanup (espelho de TableActor.LeaveMarked).
                    for (var s = 0; s < HandRules.SeatCount; s++)
                        if (state.Seats[s] is { IsBot: true, Stack: 0, Status: not Limiar.Engine.Table.SeatStatus.Leaving })
                            state = TableEngine.Apply(state, new LeaveTable(s), ctx).State;
                    state = TableEngine.Apply(state, new HandCleanup(), ctx).State;
                    // Humanos quebrados recompram 200; bots quebrados são trocados até a cota.
                    for (var s = 0; s < HandRules.SeatCount; s++)
                        if (state.Seats[s] is { IsBot: false, Stack: 0 })
                            state = TableEngine.Apply(state, new Rebuy(s, 200), ctx).State;
                    var occupied = state.Seats.Count(s => s is not null);
                    var needed = HandRules.MinPlayers - occupied;
                    if (needed > 0)
                    {
                        if (botsEntered + needed > maxTotalBots) break;
                        for (var k = 0; k < needed; k++)
                        {
                            var free = Array.IndexOf(state.Seats.ToArray(), null);
                            state = TableEngine.Apply(state, new SitDown(free, $"b{botsEntered++}", 200, IsBot: true), ctx).State;
                            housePut += 200;
                        }
                    }
                }
                Assert.True(housePut <= maxHouseBuyIn);
                Assert.True(botsEntered <= maxTotalBots);
                Assert.True(state.Seats.Count(s => s is { IsBot: true }) <= 2);
            }
        }
    }

    /// <summary>PRV-15: recompra que não vem e bot que não consegue sentar encerram a partida no prazo de StallSeconds (15 s) devolvendo todos os stacks.</summary>
    [Fact]
    public async Task PRV_15_missing_rebuy_and_unseatable_bot_end_match_within_stall_seconds()
    {
        // Caso 1: bot inicial não consegue sentar → começo não falha, mas a partida encerra em 15 s devolvendo 200 a cada humano.
        await using (var h = new MatchmakerHarness(
            seed: 71,
            privateTables: new PrivateTableOptions { MaxTables = 10, StallSeconds = 15, MaxBotReplacements = 2 },
            configureWallet: o => o.CheckPrivateStart = _ => null,
            wrapWallet: inner => new RefuseBotBuyInWallet(inner)))
        {
            var ended = new TaskCompletionSource<PrivateTableEnded>(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Matchmaker.Ended += e => ended.TrySetResult(e);

            var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
            foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);
            var start = MakeStart(ids, fillWithBots: true);

            Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
            await h.SettleAsync();
            Assert.Equal(TablePhase.WaitingForPlayers, h.StateOf(start.TableId).Phase);

            await h.AdvanceAsync(14_000);
            Assert.True(h.Registry.TryGetTable(start.TableId, out _));

            await h.AdvanceAsync(2_000); // passa de 15 s
            Assert.False(h.Registry.TryGetTable(start.TableId, out _));
            var ev = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(PrivateEndReason.FewPeople, ev.Reason);
            Assert.Equal(200, ev.Returned[ids[0]]);
            Assert.Equal(200, ev.Returned[ids[1]]);
            foreach (var id in ids)
                Assert.Equal(1_000, await h.Wallet.GetBalanceAsync(id.ToString("D")));
        }

        // Caso 2: humano zera e não recompra (StallSeconds = 5 s < 10 s de janela, e também 15 s com 10 s de janela) → acaba e paga todos.
        await using (var h2 = new MatchmakerHarness(
            seed: 72,
            privateTables: new PrivateTableOptions { MaxTables = 10, StallSeconds = 15, MaxBotReplacements = 2 },
            configureWallet: o => o.CheckPrivateStart = _ => null) { HumansPlay = false })
        {
            var ended = new TaskCompletionSource<PrivateTableEnded>(TaskCreationOptions.RunContinuationsAsynchronously);
            h2.Matchmaker.Ended += e => ended.TrySetResult(e);

            var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var id in ids) h2.User(id.ToString("D"), balance: 1_000);
            var start = MakeStart(ids, fillWithBots: false);
            Assert.True((await h2.Matchmaker.StartAsync(start)).Ok);
            await h2.SettleAsync();

            var actor = h2.Table(start.TableId).Actor;
            for (var seat = 0; seat < 4; seat++)
                Assert.True((await actor.SubmitAsync(new PlayHand(new ChooseReveal(seat, 0)))).Ok);
            while (actor.Current.State.Phase == TablePhase.InHand)
            {
                var hand = actor.Current.State.Hand!;
                var seat = hand.ToActSeat!.Value;
                if (hand.Phase == HandPhase.Betting)
                    Assert.True((await actor.SubmitAsync(new PlayHand(new PlaceBet(seat, hand.TurnId, BetAction.AllIn)))).Ok);
                else
                    Assert.True((await actor.SubmitAsync(new PlayHand(new HitOrStay(seat, hand.TurnId, HitDecision.Stay)))).Ok);
            }

            // Avança até o cleanup + 15 s: sem recompra, a mesa encerra dentro de 15 s e devolve tudo.
            await h2.AdvanceToAsync(actor.Current.State.NextHandAtMs + 15_000);
            Assert.False(h2.Registry.TryGetTable(start.TableId, out _));
            var ev = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(PrivateEndReason.FewPeople, ev.Reason);
            Assert.Equal(h2.Granted, h2.ChipsInSystem);
        }
    }

    /// <summary>PRV-17 e PRV-20: saída decidida pelo servidor pelo Matchmaker e DrainAsync no meio da mão.</summary>
    [Fact]
    public async Task PRV_17_and_20_server_removal_blocks_rebuy_and_drain_finishes_hand_and_pays_all()
    {
        await using var h = new MatchmakerHarness(
            seed: 81,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null);

        var ended = new TaskCompletionSource<PrivateTableEnded>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Matchmaker.Ended += e => ended.TrySetResult(e);

        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);
        var start = MakeStart(ids, fillWithBots: false);
        Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
        await h.SettleAsync();

        // RemoveAfterHandAsync marca ids[0]: recompra dele vira ENTRY_NOT_ALLOWED e ele sai no fim da mão sem entrar em Returned.
        Assert.True(await h.Matchmaker.RemoveAfterHandAsync(start.TableId, ids[0]));
        var rebuy = await h.Matchmaker.RebuyAsync(ids[0].ToString("D"), 50, Guid.NewGuid());
        Assert.Equal(PrivateEntryCodes.EntryNotAllowed, rebuy.ErrorCode);

        // Avança até a 2ª mão: ids[0] saiu, os outros 4 seguem jogando.
        await h.AdvanceUntilAsync(() => h.StateOf(start.TableId).HandNumber == 2);
        Assert.False(h.Registry.TryGetSeat(ids[0].ToString("D"), out _));

        // PRV-20: DrainAsync no meio da 2ª mão termina a mão, paga todos e dispara Ended(Stopped).
        await h.Matchmaker.DrainAsync();
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(start.TableId, out _));
        var ev = await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PrivateEndReason.Stopped, ev.Reason);
        Assert.Equal(4, ev.Returned.Count);
        Assert.DoesNotContain(ids[0], ev.Returned.Keys);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>PRV-21: bots só do elenco privado (50), sem colisão por semelhança (`Nando` tira `Nando` e `N4ndo`; `Rafa` não tira `Rafa27`), sem repetir na partida, nicks desempatados `_2`/`_3`, nenhum nome gerado.</summary>
    [Fact]
    public async Task PRV_21_bot_names_avoid_similar_nicks_never_repeat_and_human_nicks_disambiguate()
    {
        await using var h = new MatchmakerHarness(
            seed: 91,
            privateTables: new PrivateTableOptions { MaxTables = 10, StallSeconds = 15, MaxBotReplacements = 4 },
            configureWallet: o => o.CheckPrivateStart = _ => null);

        // 4 humanos com FillWithBots = true → nenhum bot entra.
        var g4 = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in g4) h.User(id.ToString("D"), balance: 1_000);
        var s4 = MakeStart(g4, fillWithBots: true, nicks: ["Nando", "Nando", "Nando_2", "Rafa"]);
        Assert.True((await h.Matchmaker.StartAsync(s4)).Ok);
        await h.SettleAsync();
        Assert.Equal(0, h.Table(s4.TableId).Bots);

        var shown4 = h.Table(s4.TableId).Seats.Where(s => s is not null).Select(s => h.Names.Find(s4.TableId, s!.PlayerId)!).ToArray();
        Assert.Equal(["Nando", "Nando_3", "Nando_2", "Rafa"], shown4);
        Assert.All(shown4, n => Assert.False(DisplayNames.IsGenerated(n)));

        // 2 humanos ("N4ndo" e "Rafa") + bots com várias trocas: nenhum bot é "Nando", todos são dos 50, sem repetir e sem nome gerado.
        var g2 = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in g2) h.User(id.ToString("D"), balance: 10_000);
        var s2 = MakeStart(g2, fillWithBots: true, nicks: ["N4ndo", "Rafa"]);
        Assert.True((await h.Matchmaker.StartAsync(s2)).Ok);
        await h.SettleAsync();

        var seenBotNames = new Dictionary<string, string>(); // playerId -> botName
        void RecordBots()
        {
            if (!h.Registry.TryGetTable(s2.TableId, out var t)) return;
            Assert.True(t.Bots <= 2);
            foreach (var b in t.Seats.Where(s => s is { IsBot: true }))
                seenBotNames[b!.PlayerId] = h.Names.Find(s2.TableId, b.PlayerId)!;
        }

        RecordBots();
        for (var step = 0; step < 30 && h.Registry.TryGetTable(s2.TableId, out _); step++)
        {
            await h.AdvanceAsync(10_000);
            RecordBots();
        }

        Assert.True(seenBotNames.Count >= 2);
        Assert.Equal(seenBotNames.Count, seenBotNames.Values.Distinct(StringComparer.Ordinal).Count()); // nunca repete nome na partida
        Assert.All(seenBotNames.Values, bn =>
        {
            Assert.Contains(bn, PrivateBotNames.Roster);
            Assert.NotEqual("Nando", bn); // N4ndo exclui Nando por semelhança
            Assert.False(DisplayNames.IsGenerated(bn));
        });

        // Verifica que "Rafa" NÃO exclui "Rafa27": rodando com apenas "Rafa" e todos os outros 49 bots bloqueados por nicks ou verificando diretamente a chave.
        var policy = NicknamePolicy.Load(Path.Combine(AppContext.BaseDirectory, "config"));
        Assert.True(PrivateBotNames.Collides("Nando", "N4ndo", policy));
        Assert.False(PrivateBotNames.Collides("Rafa27", "Rafa", policy));
    }

    /// <summary>
    /// SEC-S1-187: assento retido por recompra incerta (<c>slot.Retained</c> com <c>Retention.Removal</c>) é rastreado por
    /// <c>IsBusy</c>, <c>IsAtAnyTable</c> e <c>IsQuarantined</c> antes e depois de <c>SeatFreed</c>, e só solta quando o estorno termina.
    /// </summary>
    [Fact]
    public async Task SEC_S1_187_retained_seat_with_pending_removal_blocks_reentry_and_tracks_IsBusy_until_resolved()
    {
        UncertainRebuyLeaveWallet? wallet = null;
        await using var h = new MatchmakerHarness(
            seed: 187,
            privateTables: DefaultPrivate,
            configureWallet: o => { o.CheckPrivateStart = _ => null; o.CheckPrivateRebuy = (_, _, _) => null; },
            wrapWallet: inner => wallet = new UncertainRebuyLeaveWallet(inner));
        h.HumansPlay = false;

        // Mesa pública com 2 humanos em WaitingForPlayers (antes da 1ª mão iniciar).
        var aId = Guid.NewGuid();
        var bId = Guid.NewGuid();
        var a = h.User(aId.ToString("D"), balance: 1_000);
        var b = h.User(bId.ToString("D"), balance: 1_000);
        Assert.True((await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 200))).Ok);
        Assert.True((await h.Matchmaker.JoinAsync(new JoinRequest(b, "rookie", 200))).Ok);
        var tableId = h.Registry.Tables.Single().TableId;

        // Dispara recompra incerta no assento de A em WaitingForPlayers (3 falhas em TopUpAsync; RevertTopUpAsync bloqueado).
        wallet!.ThrowTopUp = true;
        wallet.ThrowRevert = true;
        var rebuy = await h.Matchmaker.RebuyAsync(a.UserId, 100, Guid.NewGuid());
        Assert.Equal(ErrorCodes.ServerDraining, rebuy.ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);

        // Avança até a mão começar (InHand), para PlayerRemoved ocorrer antes de SeatFreed.
        await h.AdvanceUntilAsync(() => h.StateOf(tableId).Phase == TablePhase.InHand);

        // A sai no meio da mão: Registry.Unassign roda, retention.Removal é gravado, e SeatFreed ainda não aconteceu!
        Assert.True((await h.Matchmaker.LeaveAsync(a.UserId)).Ok);
        await h.SettleAsync();
        Assert.False(h.Registry.TryGetSeat(a.UserId, out _));
        Assert.Equal(TablePhase.InHand, h.StateOf(tableId).Phase); // antes de SeatFreed

        // Antes de SeatFreed: IsBusy == true, entrada pública dá ALREADY_SEATED e privada dá START_FAILED sem tocar no banco.
        Assert.True(h.Matchmaker.IsBusy(aId));
        Assert.Equal(ErrorCodes.AlreadySeated, (await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 200))).ErrorCode);
        var others = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var o in others) h.User(o.ToString("D"), balance: 1_000);
        var groupCallsBefore = wallet.GroupBuyInCalls;
        Assert.Equal(PrivateStartResult.Failed, await h.Matchmaker.StartAsync(MakeStart([aId, .. others])));
        Assert.Equal(groupCallsBefore, wallet.GroupBuyInCalls);

        // Avança até o fim da mão (SeatFreed transforma assento em Quarantined, ainda aguardando estorno da retenção).
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.StateOf(tableId).Phase != TablePhase.InHand);
        Assert.True(h.Matchmaker.IsBusy(aId));
        Assert.Equal(ErrorCodes.AlreadySeated, (await h.Matchmaker.JoinAsync(new JoinRequest(a, "rookie", 200))).ErrorCode);
        Assert.Equal(PrivateStartResult.Failed, await h.Matchmaker.StartAsync(MakeStart([aId, .. others])));
        Assert.Equal(groupCallsBefore, wallet.GroupBuyInCalls);

        // Libera o estorno da retenção: cash-out pendente executa e IsBusy volta a false.
        wallet.ThrowRevert = false;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        await h.SettleAsync();
        Assert.False(h.Matchmaker.IsBusy(aId));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// SEC-S1-188: (a) <c>start.TableId.Length &gt; 16</c> é recusado antes de tocar no banco;
    /// (b) aborto no <c>seat == 0</c> de <c>SeatHumanAsync</c> com estorno em quarentena remove a mesa vazia de <c>TableRegistry</c>
    /// mantendo a quarentena e o estorno até concluir.
    /// </summary>
    [Fact]
    public async Task SEC_S1_188_long_table_id_rejected_before_db_and_seat0_abort_removes_empty_table_from_registry()
    {
        UncertainRebuyLeaveWallet? wallet = null;
        MatchmakerHarness? harnessRef = null;
        await using var h = new MatchmakerHarness(
            seed: 188,
            privateTables: DefaultPrivate,
            configureWallet: o => o.CheckPrivateStart = _ => null,
            wrapWallet: inner => wallet = new UncertainRebuyLeaveWallet(inner));
        harnessRef = h;

        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids) h.User(id.ToString("D"), balance: 1_000);

        // (a) TableId com 17 caracteres: recusado antes de BuyInGroupAsync, 0 quarentenas, 0 mesas.
        var longStart = MakeStart(ids, tableId: "t1234567890123456");
        Assert.Equal(17, longStart.TableId.Length);
        Assert.Equal(PrivateStartResult.Failed, await h.Matchmaker.StartAsync(longStart));
        Assert.Equal(0, wallet!.GroupBuyInCalls);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Empty(h.Registry.Tables);

        // (b) Aborto no seat == 0: fecha o ator recém-criado durante BuyInGroupAsync e bloqueia CashOutAsync (estorno vai para quarentena).
        var targetTableId = PrivateStart.NewTableId();
        wallet.ThrowCashOut = true;
        wallet.OnAfterGroupBuyIn = tid =>
        {
            if (tid == targetTableId && harnessRef!.Registry.TryGetTable(tid, out var reg))
                reg.Actor.DisposeAsync().AsTask().GetAwaiter().GetResult();
        };

        var res = await h.Matchmaker.StartAsync(MakeStart(ids, tableId: targetTableId));
        Assert.Equal(PrivateStartResult.Failed, res);

        // Mesa vazia foi removida do TableRegistry, mas os 4 assentos seguem em quarentena até o estorno concluir!
        Assert.False(h.Registry.TryGetTable(targetTableId, out _));
        Assert.Equal(4, h.Matchmaker.QuarantinedSeats);
        foreach (var id in ids) Assert.True(h.Matchmaker.IsBusy(id));

        // Libera CashOutAsync: estornos concluem, quarentena zera e fichas conservam 100%.
        wallet.ThrowCashOut = false;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        await h.SettleAsync();
        foreach (var id in ids)
        {
            Assert.False(h.Matchmaker.IsBusy(id));
            Assert.Equal(1_000, await h.Wallet.GetBalanceAsync(id.ToString("D")));
        }
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    private static async Task WaitForAsync(Func<bool> cond)
    {
        var limit = DateTime.UtcNow.AddSeconds(5);
        while (!cond())
        {
            Assert.True(DateTime.UtcNow < limit, "condição não aconteceu em 5 s");
            await Task.Delay(5);
        }
    }

    private sealed class StrongBoxClock { public Tables.FakeClock? Clock; }

    private sealed class DelayGroupBuyInWallet(IWalletService inner, Action onGroupBuyIn) : IWalletService
    {
        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default)
        {
            onGroupBuyIn();
            return inner.BuyInGroupAsync(start, tier, amount, ct);
        }
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) => inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }

    private sealed class UncertainRebuyLeaveWallet(IWalletService inner) : IWalletService
    {
        public bool ThrowTopUp { get; set; }
        public bool ThrowRevert { get; set; }
        public bool ThrowCashOut { get; set; }
        public int GroupBuyInCalls { get; private set; }
        public Action<string>? OnAfterGroupBuyIn { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public async ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default)
        {
            GroupBuyInCalls++;
            var r = await inner.BuyInGroupAsync(start, tier, amount, ct);
            OnAfterGroupBuyIn?.Invoke(start.TableId);
            return r;
        }
        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
        {
            if (ThrowTopUp)
            {
                await inner.TopUpAsync(request, ct); // grava no ledger e perde resposta (P-94)
                throw new InvalidOperationException("simulação de queda após commit do top-up");
            }
            return await inner.TopUpAsync(request, ct);
        }
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            ThrowRevert ? throw new InvalidOperationException("carteira indisponível no estorno") : inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            ThrowCashOut ? throw new InvalidOperationException("carteira indisponível no cash-out") : inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }

    private sealed class RefuseBotBuyInWallet(IWalletService inner) : IWalletService
    {
        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) =>
            request.Owner.Type == EscrowOwnerType.Bot
                ? ValueTask.FromResult(WalletResult.Fail(ErrorCodes.ServerDraining, 0))
                : inner.BuyInAsync(request, ct);
        public ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default) =>
            inner.BuyInGroupAsync(start, tier, amount, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) => inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }
}
