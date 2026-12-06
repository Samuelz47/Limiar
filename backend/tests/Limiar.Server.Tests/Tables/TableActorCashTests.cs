using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>
/// <c>TableActor.Cash.cs</c> (M2-T8) no nível do actor: comandos condicionais ao ocupante, pré-checagem da recompra sem
/// efeito e livro de fichas (INV-02 da mesa) conferido a cada lote.
/// </summary>
public sealed class TableActorCashTests
{
    [Fact]
    public async Task Leave_only_hits_the_same_occupant_and_a_second_leave_is_NOT_SEATED()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(3); // sem mão: sair é cash-out e assento livre na hora

        var wrong = await t.Actor.LeaveAsync(0, "someone-else");
        Assert.Equal("NOT_SEATED", wrong.Code);
        Assert.Equal(3, t.Updates.Count);

        var left = await t.Actor.LeaveAsync(0, "human-0");
        Assert.True(left.Ok);
        var removed = Assert.Single(t.Events.OfType<PlayerRemoved>());
        Assert.Equal((RemovalReason.Left, 1000L), (removed.Reason, removed.CashOut));
        Assert.Null(t.State.Seats[0]);

        // Outro jogador senta no mesmo assento: um LeaveTable atrasado do anterior não o atinge.
        Assert.True((await t.Actor.SubmitAsync(new SitDown(0, "newcomer", 500))).Ok);
        Assert.Equal("NOT_SEATED", (await t.Actor.LeaveAsync(0, "human-0")).Code);
        Assert.Equal("NOT_SEATED", (await t.Actor.RebuyAsync(0, "human-0", 100)).Code);
        Assert.Equal("newcomer", t.State.Seats[0]!.PlayerId);
        Assert.Single(t.Events.OfType<PlayerRemoved>());
    }

    [Fact]
    public async Task Leaving_mid_hand_twice_or_racing_the_afk_timeout_removes_once()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(4);
        Assert.Equal(TablePhase.InHand, t.State.Phase);
        var seat = t.State.Hand!.ActionOrder[0];
        var id = t.State.Seats[seat]!.PlayerId;

        // Duas saídas e o prazo da revelação, todos na fila ao mesmo tempo.
        var first = t.Actor.LeaveAsync(seat, id);
        var second = t.Actor.LeaveAsync(seat, id);
        t.Clock.AdvanceTo(t.State.Hand!.TurnDeadlineMs);
        var results = await Task.WhenAll(first, second);
        await t.SyncAsync();

        Assert.True(results[0].Ok);
        Assert.Equal("NOT_SEATED", results[1].Code);
        var removed = Assert.Single(t.Events.OfType<PlayerRemoved>(), p => p.Seat == seat);
        Assert.Equal(1000 - 10, removed.CashOut); // o ante fica no pote
        Assert.Equal(SeatStatus.Leaving, t.State.Seats[seat]!.Status);
        Assert.Equal("NOT_SEATED", (await t.Actor.RebuyAsync(seat, id, 100)).Code);
        var cash = await t.Actor.ReadCashAsync();
        Assert.True(cash.Conserved);
        Assert.Equal(removed.CashOut, cash.Book.CashOuts);
    }

    [Fact]
    public async Task Rebuy_check_has_no_effect_and_matches_what_the_rebuy_would_return()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(3, buyIn: 600);
        var version = t.Actor.Current.StateVersion;

        Assert.Null(await t.Actor.CheckRebuyAsync(0, "human-0", 400));
        Assert.Equal("INVALID_AMOUNT", await t.Actor.CheckRebuyAsync(0, "human-0", 401));
        Assert.Equal("INVALID_AMOUNT", await t.Actor.CheckRebuyAsync(0, "human-0", 0));
        Assert.Equal("NOT_SEATED", await t.Actor.CheckRebuyAsync(0, "human-1", 100));
        Assert.Equal("NOT_SEATED", await t.Actor.CheckRebuyAsync(5, "human-5", 100));
        Assert.Equal(version, t.Actor.Current.StateVersion);
        Assert.Equal(600, t.State.Seats[0]!.Stack);

        Assert.True((await t.Actor.SubmitAsync(new SitDown(3, "human-3", 600))).Ok);
        Assert.Equal(TablePhase.InHand, t.State.Phase);
        Assert.Equal("WRONG_PHASE", await t.Actor.CheckRebuyAsync(0, "human-0", 100));
        Assert.Equal("WRONG_PHASE", (await t.Actor.RebuyAsync(0, "human-0", 100)).Code);
    }

    [Fact]
    public async Task Rebuy_check_does_not_consume_the_game_rng()
    {
        await using var checkedTable = TableHarness.Create(seed: 9);
        await using var plain = TableHarness.Create(seed: 9);
        foreach (var t in new[] { checkedTable, plain })
            await t.SeatHumansAsync(3);
        for (var i = 0; i < 20; i++)
            await checkedTable.Actor.CheckRebuyAsync(i % 3, $"human-{i % 3}", 10 * i);

        foreach (var t in new[] { checkedTable, plain })
            Assert.True((await t.Actor.SubmitAsync(new SitDown(3, "human-3", 1000))).Ok);
        Assert.Equal(plain.State.Hand!.Deck.ToArray(), checkedTable.State.Hand!.Deck.ToArray());
        Assert.Equal(plain.State.ButtonSeat, checkedTable.State.ButtonSeat);
    }

    [Theory]
    [InlineData(21UL)]
    [InlineData(22UL)]
    public async Task Cash_book_matches_the_chips_on_the_table_after_every_batch(ulong seed)
    {
        await using var t = TableHarness.Create(seed: seed);
        await t.SeatBotsAsync(4, buyIn: 600);
        await t.RunWithRefillAsync(120_000, buyIn: 400);
        for (var seat = 0; seat < HandRules.SeatCount; seat++)
            if (t.State.Seats[seat] is { Status: not SeatStatus.Leaving } s)
            {
                // Top-up de quem está fora da mão (sem débito aqui: só o livro da mesa importa neste teste).
                if (!t.State.InHand(seat) && s.Stack < 1000)
                    await t.Actor.RebuyAsync(seat, s.PlayerId, 1000 - s.Stack);
                if (seat % 2 == 0)
                    await t.Actor.LeaveAsync(seat, s.PlayerId);
            }
        await t.AdvanceAsync(30_000);

        // O livro refeito a partir dos lotes publicados bate com as fichas na mesa ao fim de cada lote.
        var book = TableCashBook.Empty;
        foreach (var u in t.Updates)
        {
            book = book.With(u.Events);
            Assert.Equal(book.Expected, u.State.ChipsOnTable);
        }
        var cash = await t.Actor.ReadCashAsync();
        Assert.Equal(book, cash.Book);
        Assert.True(cash.Conserved);
        Assert.Equal(0, cash.Violations);
        Assert.Equal(0, t.Actor.ConservationViolations);
        Assert.True(book.CashOuts > 0 && book.Rebuys >= 0);
    }
}
