using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using RemovalReason = Limiar.Engine.Table.RemovalReason;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>M2-T7: matchmaking (03 §4), bots (03 §2.2, 01 §9) e fichas em carteira/escrow (regras de ouro 5 e 6).</summary>
public sealed class MatchmakerTests
{
    private const long Start = MatchmakerHarness.StartMs;

    private static IEnumerable<PlayerSeated> BotSeats(MatchmakerHarness h, string tableId) =>
        h.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<PlayerSeated>().Where(s => s.IsBot);

    [Fact]
    public async Task One_human_gets_three_bots_after_the_fill_delay()
    {
        await using var h = new MatchmakerHarness();
        var seat = await h.SeatAsync("ana");

        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs - 100);
        Assert.Empty(BotSeats(h, seat.TableId));
        Assert.Equal(TablePhase.WaitingForPlayers, h.StateOf(seat.TableId).Phase);

        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs + 100);
        var botUpdates = h.Sink.Updates.Where(u => u.TableId == seat.TableId && u.Events.OfType<PlayerSeated>().Any(s => s.IsBot)).ToList();
        Assert.Equal(3, botUpdates.Sum(u => u.Events.OfType<PlayerSeated>().Count(s => s.IsBot)));
        Assert.All(botUpdates, u => Assert.InRange(u.ServerTimeMs, Start + Matchmaker.BotFillDelayMs - 100, Start + Matchmaker.BotFillDelayMs + 100));
        Assert.Equal(3, h.Table(seat.TableId).Bots);
        Assert.Equal(TablePhase.InHand, h.StateOf(seat.TableId).Phase); // 4 prontos → mão começa
        Assert.True(await h.Wallet.GetHouseBalanceAsync("rookie") < 0); // bots compram da banca (02 §6)
        h.AssertSeatInvariants();
    }

    [Fact]
    public async Task Bot_buy_in_is_within_the_room_range_and_a_multiple_of_the_ante()
    {
        await using var h = new MatchmakerHarness(seed: 9);
        var seat = await h.SeatAsync("ana");
        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs);
        var room = MatchmakerHarness.Rookie;
        Assert.All(BotSeats(h, seat.TableId), b =>
        {
            Assert.InRange(b.Stack, room.MinBuyIn, room.MaxBuyIn);
            Assert.Equal(0, b.Stack % room.Ante);
        });
    }

    [Fact]
    public async Task Table_with_four_humans_never_gets_a_bot()
    {
        await using var h = new MatchmakerHarness();
        var seats = new List<SeatAssignment>();
        foreach (var id in new[] { "a", "b", "c", "d" })
            seats.Add(await h.SeatAsync(id));

        Assert.Single(seats.Select(s => s.TableId).Distinct()); // humanos desc: todos na mesma mesa
        await h.AdvanceAsync(120_000);

        Assert.DoesNotContain(h.Sink.Updates.SelectMany(u => u.Events).OfType<PlayerSeated>(), s => s.IsBot);
        Assert.True(h.StateOf(seats[0].TableId).HandNumber >= 1);
        h.AssertSeatInvariants();
    }

    [Fact]
    public async Task Bots_stop_at_four_and_the_fifth_and_sixth_seats_go_to_humans()
    {
        await using var h = new MatchmakerHarness();
        var first = await h.SeatAsync("a");
        await h.SeatAsync("b");
        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs);
        Assert.Equal(2, h.Table(first.TableId).Bots);

        var e = await h.SeatAsync("e");
        var f = await h.SeatAsync("f");
        Assert.Equal(first.TableId, e.TableId);
        Assert.Equal(first.TableId, f.TableId);

        await h.AdvanceAsync(180_000);
        var table = h.Table(first.TableId);
        Assert.Equal(4, table.Humans);
        Assert.Equal(2, table.Bots);
        h.AssertSeatInvariants();
    }

    [Fact]
    public async Task Same_device_hash_never_sits_at_the_same_table()
    {
        await using var h = new MatchmakerHarness();
        var a = await h.SeatAsync("a", device: "same-device");
        var b = await h.SeatAsync("b", device: "same-device");
        var c = await h.SeatAsync("c");

        Assert.NotEqual(a.TableId, b.TableId);
        Assert.Equal(a.TableId, c.TableId); // 2 mesas com 1 humano: desempate por menos assentos livres/ordem
    }

    [Theory]
    [InlineData("200.10.20.5", "200.10.20.250", false)]   // mesmo /24
    [InlineData("200.10.20.5", "200.10.21.5", true)]      // /24 diferente
    [InlineData("::ffff:200.10.20.5", "200.10.20.9", false)] // IPv4 mapeado
    [InlineData("2001:db8:1:2::10", "2001:db8:1:2:ffff::1", false)] // mesmo /64
    [InlineData("2001:db8:1:2::10", "2001:db8:1:3::10", true)]      // /64 diferente
    public async Task Same_network_never_sits_at_the_same_table(string ipA, string ipB, bool together)
    {
        await using var h = new MatchmakerHarness();
        var a = await h.SeatAsync("a", ip: ipA);
        var b = await h.SeatAsync("b", ip: ipB);
        Assert.Equal(together, a.TableId == b.TableId);
    }

    [Fact]
    public async Task Network_exclusion_can_be_turned_off_for_dev_but_device_exclusion_cannot()
    {
        await using var h = new MatchmakerHarness(options: new MatchmakingOptions { ExcludeSameNetwork = false });
        var a = await h.SeatAsync("a", ip: "127.0.0.1");
        var b = await h.SeatAsync("b", ip: "127.0.0.1");
        var c = await h.SeatAsync("c", device: "dev-a", ip: "127.0.0.1");
        Assert.Equal(a.TableId, b.TableId);
        Assert.NotEqual(a.TableId, c.TableId);
    }

    [Theory]
    [InlineData("rookie", 199)]
    [InlineData("rookie", 1001)]
    [InlineData("rookie", 0)]
    [InlineData("nope", 500)]
    public async Task Buy_in_outside_the_room_range_is_rejected(string tier, long buyIn)
    {
        await using var h = new MatchmakerHarness();
        var r = await h.JoinAsync(h.User("a"), buyIn, tier);
        Assert.Equal(JoinStatus.Rejected, r.Status);
        Assert.Equal(ErrorCodes.InvalidBuyIn, r.ErrorCode);
        Assert.Empty(h.Registry.Tables);
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
    }

    [Fact]
    public async Task Insufficient_balance_is_rejected_without_touching_the_wallet()
    {
        await using var h = new MatchmakerHarness();
        var r = await h.JoinAsync(h.User("a", balance: 999), 1000);
        Assert.Equal(ErrorCodes.InsufficientBalance, r.ErrorCode);
        Assert.Equal(999, await h.Wallet.GetBalanceAsync("a"));
        Assert.Empty(h.Wallet.Ledger);
        Assert.Empty(h.Registry.Tables);
    }

    [Fact]
    public async Task Joining_twice_is_already_seated_and_the_buy_in_moves_wallet_to_escrow()
    {
        await using var h = new MatchmakerHarness();
        var player = h.User("a");
        var seat = (await h.JoinAsync(player, 600)).Seat!;
        var again = await h.JoinAsync(player, 600);

        Assert.Equal(ErrorCodes.AlreadySeated, again.ErrorCode);
        Assert.Equal(MatchmakerHarness.Balance - 600, await h.Wallet.GetBalanceAsync("a"));
        var escrow = await h.Escrow.FindByUserAsync("a");
        Assert.Equal((seat.TableId, seat.Seat, 600L), (escrow!.TableId, escrow.Seat, escrow.Stack));
        Assert.NotEqual("a", seat.PlayerId); // id público opaco
        Assert.Equal(seat.PlayerId, h.StateOf(seat.TableId).Seats[seat.Seat]!.PlayerId);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Fact]
    public async Task Concurrent_joins_never_overflow_seats_or_balances()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var players = Enumerable.Range(0, 60)
            .Select(i => h.User($"u{i}", balance: i % 5 == 0 ? 500 : 3_000))
            .ToList();

        // Cada usuário tenta 3 vezes ao mesmo tempo, de threads diferentes.
        var tasks = players.SelectMany(p => Enumerable.Range(0, 3).Select(_ =>
            Task.Run(() => h.Matchmaker.JoinAsync(new JoinRequest(p, "rookie", 1000))))).ToList();
        var results = await Task.WhenAll(tasks);
        await h.SettleAsync();

        var seated = results.Where(r => r.Status == JoinStatus.Seated).ToList();
        Assert.Equal(48, seated.Count); // 12 sem saldo; os demais sentam exatamente uma vez
        Assert.Equal(48, seated.Select(s => s.Seat!.UserId).Distinct().Count());
        Assert.All(results.Where(r => !r.Ok), r => Assert.Contains(r.ErrorCode, new[] { ErrorCodes.AlreadySeated, ErrorCodes.InsufficientBalance }));
        Assert.All(h.Registry.Tables, t => Assert.True(t.Actor.Current.State.Occupied.Count() <= 6));
        Assert.Equal(48, seated.Select(s => (s.Seat!.TableId, s.Seat.Seat)).Distinct().Count());
        foreach (var p in players)
            Assert.InRange(await h.Wallet.GetBalanceAsync(p.UserId), 0, 3_000);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        h.AssertSeatInvariants();
    }

    [Fact]
    public async Task Full_table_with_a_bot_swaps_the_bot_for_a_queued_human_at_cleanup()
    {
        await using var h = new MatchmakerHarness();
        var first = await h.SeatAsync("a");
        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs); // 1 humano + 3 bots, mão em curso
        await h.SeatAsync("b");
        await h.SeatAsync("c"); // 6 ocupados: 3 humanos + 3 bots
        Assert.Equal(6, h.StateOf(first.TableId).Occupied.Count());

        var r = await h.JoinAsync(h.User("d"));
        Assert.Equal(JoinStatus.Queued, r.Status);
        Assert.Equal(ErrorCodes.AlreadySeated, (await h.JoinAsync(h.User("d"))).ErrorCode);
        Assert.Equal(3, h.Table(first.TableId).Bots); // o bot termina a mão
        var handBefore = h.StateOf(first.TableId).HandNumber;

        await h.AdvanceUntilAsync(() => h.Listener.Seated.Any(s => s.UserId == "d"));
        var d = h.Listener.Seated.Single(s => s.UserId == "d");
        Assert.Equal(first.TableId, d.TableId);
        Assert.Equal(2, h.Table(first.TableId).Bots);
        var removedBot = h.Sink.Updates.Where(u => u.TableId == first.TableId).SelectMany(u => u.Events)
            .OfType<PlayerRemoved>().First(p => p.Seat == d.Seat);
        Assert.Equal(d.Seat, removedBot.Seat);
        Assert.Equal(RemovalReason.Left, removedBot.Reason);

        // O humano entra antes da próxima mão começar e recebe cartas nela.
        await h.AdvanceUntilAsync(() => h.StateOf(first.TableId).HandNumber > handBefore);
        Assert.Contains(d.Seat, h.StateOf(first.TableId).Hand!.ActionOrder);
        Assert.Equal(handBefore + 1, h.StateOf(first.TableId).HandNumber);
        h.AssertSeatInvariants();
    }

    [Fact]
    public async Task Cancelling_the_queue_leaves_the_bot_seat_free()
    {
        await using var h = new MatchmakerHarness();
        var first = await h.SeatAsync("a");
        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs);
        await h.SeatAsync("b");
        await h.SeatAsync("c");
        Assert.Equal(JoinStatus.Queued, (await h.JoinAsync(h.User("d"))).Status);

        Assert.True((await h.Matchmaker.CancelAsync("d")).Ok);
        Assert.Equal(ErrorCodes.NotSeated, (await h.Matchmaker.CancelAsync("d")).ErrorCode);
        Assert.Equal(ErrorCodes.AlreadySeated, (await h.Matchmaker.CancelAsync("a")).ErrorCode);

        var hand = h.StateOf(first.TableId).HandNumber;
        await h.AdvanceUntilAsync(() => h.StateOf(first.TableId).HandNumber > hand);
        Assert.Equal(5, h.StateOf(first.TableId).Occupied.Count());
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("d"));
        Assert.Empty(h.Listener.QueueFailed);
    }

    [Fact]
    public async Task Leaving_cashes_out_and_the_last_human_leaving_closes_the_table_with_bots_back_to_the_house()
    {
        await using var h = new MatchmakerHarness();
        var seat = await h.SeatAsync("a");
        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs);
        await h.AdvanceAsync(60_000);

        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(seat.TableId, out _));

        Assert.False(h.Registry.TryGetSeat("a", out _));
        Assert.Equal(ErrorCodes.NotSeated, (await h.Matchmaker.LeaveAsync("a")).ErrorCode);
        Assert.Single(h.Listener.Unseated);
        Assert.Empty(await h.Escrow.ListAsync());
        Assert.Equal(h.Granted, h.ChipsInSystem); // a = carteira; o resto voltou à banca
        Assert.Equal(h.Granted, await h.Wallet.GetBalanceAsync("a") + await h.Wallet.GetHouseBalanceAsync("rookie"));
        Assert.All(h.Wallet.Ledger, l => Assert.NotEqual(0, l.Delta));
        Assert.Equal(h.Wallet.Ledger.Count, h.Wallet.Ledger.Select(l => l.IdempotencyKey).Distinct().Count());
    }

    [Fact]
    public async Task Leaving_mid_hand_and_rejoining_the_same_table_keeps_the_new_seat_after_cleanup()
    {
        await using var h = new MatchmakerHarness();
        var player = h.User("a");
        var first = (await h.JoinAsync(player)).Seat!;
        await h.SeatAsync("b");
        await h.AdvanceToAsync(Start + Matchmaker.BotFillDelayMs);
        Assert.Equal(TablePhase.InHand, h.StateOf(first.TableId).Phase);

        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        var again = (await h.JoinAsync(player)).Seat!;
        Assert.Equal(first.TableId, again.TableId);
        Assert.NotEqual(first.Seat, again.Seat); // o antigo ainda está Leaving

        var hand = h.StateOf(first.TableId).HandNumber;
        await h.AdvanceUntilAsync(() => h.StateOf(first.TableId).HandNumber > hand);
        Assert.True(h.Registry.TryGetSeat("a", out var now));
        Assert.Equal((again.TableId, again.Seat), (now.TableId, now.Seat));
        Assert.Null(h.Table(first.TableId).Seats[first.Seat]);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Fact]
    public async Task Rebuy_goes_through_the_wallet_and_is_reverted_when_the_table_refuses()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);

        Assert.True((await h.Matchmaker.RebuyAsync("a", 300, Guid.NewGuid())).Ok);
        await h.SettleAsync();
        Assert.Equal(700, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(700, (await h.Escrow.FindByUserAsync("a"))!.Stack);

        var refused = await h.Matchmaker.RebuyAsync("a", 400, Guid.NewGuid()); // passaria do máximo (1000)
        Assert.Equal(ErrorCodes.InvalidAmount, refused.ErrorCode);
        await h.SettleAsync();
        Assert.Equal(MatchmakerHarness.Balance - 700, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(700, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(ErrorCodes.NotSeated, (await h.Matchmaker.RebuyAsync("zz", 100, Guid.NewGuid())).ErrorCode);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    public async Task Chips_are_conserved_through_joins_failures_hands_leaves_and_swaps(ulong seed)
    {
        await using var h = new MatchmakerHarness(seed);
        var rng = new Random((int)seed);
        var users = Enumerable.Range(0, 14).Select(i => $"s{seed}-{i}").ToList();
        foreach (var u in users) h.User(u, balance: rng.Next(0, 4) == 0 ? 300 : 5_000);

        for (var step = 0; step < 40; step++)
        {
            var u = users[rng.Next(users.Count)];
            if (h.Registry.TryGetSeat(u, out _))
                await h.Matchmaker.LeaveAsync(u);
            else
                await h.Matchmaker.JoinAsync(new JoinRequest(
                    new MatchmakingPlayer(u, u, "dev-" + u, $"10.{rng.Next(3)}.0.1"), "rookie", rng.Next(15, 110) * 10L));
            await h.AdvanceAsync(rng.Next(1_000, 20_000));

            if (h.Registry.Tables.All(t => t.Actor.Current.State.Phase != TablePhase.InHand))
                Assert.Equal(h.Granted, h.ChipsInSystem);
        }

        // Todo mundo sai (quem estava na fila pode sentar no meio do caminho: repete).
        for (var round = 0; round < 20 && h.Registry.Tables.Count > 0; round++)
        {
            foreach (var u in users)
            {
                await h.Matchmaker.CancelAsync(u);
                if (h.Registry.TryGetSeat(u, out _)) await h.Matchmaker.LeaveAsync(u);
            }
            await h.AdvanceAsync(30_000);
        }
        Assert.True(h.Registry.Tables.Count == 0, string.Join("; ", h.Registry.Tables.Select(t =>
            $"{t.TableId} {t.Actor.Current.State.Phase} seats=[{string.Join(",", t.Seats.Select(x => x is null ? "-" : x.IsBot ? "B" : "H:" + x.UserId))}] " +
            $"state=[{string.Join(",", t.Actor.Current.State.Seats.Select(x => x is null ? "-" : $"{(x.IsBot ? "B" : "H")}{x.Status}"))}]")));

        Assert.Empty(await h.Escrow.ListAsync());
        Assert.Equal(h.Granted, h.ChipsInSystem);
        foreach (var u in users)
            Assert.True(await h.Wallet.GetBalanceAsync(u) >= 0);
        h.AssertSeatInvariants();
    }
}
