using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Tests.Persistence;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// M4-T18 com a carteira PostgreSQL real (Testcontainers): a mesma prova de <see cref="RebuyUncertainTests"/> para a P-94
/// (débito sem resposta) e a C3 (estorno sem resposta), mais o que só o banco mostra: a recusa gravada na chave em
/// <c>wallet_operations.outcome</c> pelo estorno (mesma transação do crédito de volta, C2) e o total de fichas no banco.
/// </summary>
[Collection("pg")]
public sealed class PgRebuyUncertainTests(PgContainerFixture pg)
{
    private static int Rebought(MatchmakerHarness h, string tableId, int seat) =>
        h.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<PlayerRebought>().Count(r => r.Seat == seat);

    private static Task<long> KeyEntriesAsync(PgDatabase db, string key) =>
        db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key IN ('{key}', 'revert:{key}')");

    private static Task<long> OutcomeIsAsync(PgDatabase db, string key, string code) =>
        db.ScalarAsync($"SELECT count(*) FROM wallet_operations WHERE idempotency_key = '{key}' AND outcome = '{code}'");

    [Fact]
    public async Task P_94_pg_lost_rebuy_debit_is_reverted_and_the_replay_is_refused_without_a_second_debit()
    {
        await using var db = await pg.CreateAsync();
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        h.HumansPlay = false;
        var a = Guid.NewGuid().ToString();
        var seat = await h.SeatAsync(a, buyIn: 400);
        var granted = await db.GrantedAsync();
        var key = Cmd.RebuyKey(a, "k");
        flaky!.Sabotage(key, commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);

        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(1, await KeyEntriesAsync(db, key)); // o débito foi gravado; a resposta se perdeu
        Assert.Equal(500, (await db.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);

        // P-94: antes, o FindTopUpAsync achava "débito feito" e a repetição respondia "aplicada" sem ir à mesa.
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
        await h.SettleAsync();
        Assert.Equal(1, await KeyEntriesAsync(db, key));
        Assert.Equal(0, Rebought(h, seat.TableId, seat.Seat));

        flaky.RevertThrows = 0;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.Equal(2, await KeyEntriesAsync(db, key));
        Assert.Equal(1, await OutcomeIsAsync(db, key, ErrorCodes.ServerDraining));
        Assert.Equal(400, (await db.Escrow.GetAsync(seat.TableId, seat.Seat))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 400, await db.Wallet.GetBalanceAsync(a));
        Assert.Equal(granted, await db.ChipsInSystemAsync());

        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("k"))).ErrorCode);
        Assert.Equal(2, await KeyEntriesAsync(db, key));

        Assert.True((await h.Matchmaker.LeaveAsync(a)).Ok);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat(a, out _));
        await h.SettleAsync();
        Assert.Null(await db.Escrow.GetAsync(seat.TableId, seat.Seat));
        // O estorno é assíncrono no Pg: enquanto ele roda, o relógio pode passar dos 10 s e os bots abrirem uma mão com "a"
        // nela (que não joga). Saindo no meio dela, o ante fica no pote; o cash-out é o que a mesa decidiu.
        var (_, _, cashOut) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == a);
        Assert.InRange(cashOut, 400 - MatchmakerHarness.Rookie.Ante, 400);
        Assert.Equal(MatchmakerHarness.Balance - 400 + cashOut, await db.Wallet.GetBalanceAsync(a));
        await RebuyUncertainTests.AfterNextHandAsync(h, seat.TableId, onlyIfInHand: true);
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }

    [Fact]
    public async Task C3_pg_revert_without_response_answers_the_refusal_and_reverts_with_the_outcome_in_the_same_transaction()
    {
        await using var db = await pg.CreateAsync();
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        var a = Guid.NewGuid().ToString();
        var (seat, actor) = await RebuyUncertainTests.SeatMidHandAsync(h, a);
        var granted = await db.GrantedAsync();
        var key = Cmd.RebuyKey(a, "f");
        flaky!.Sabotage(key, commitTopUp: false, topUpThrows: 0, revertThrows: int.MaxValue);
        flaky.BeforeTopUp = () => RebuyUncertainTests.StartNextHandWithAsync(h, actor, seat.Seat);

        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("f"))).ErrorCode);
        await h.SettleAsync();
        flaky.BeforeTopUp = null;
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(1, await KeyEntriesAsync(db, key));
        Assert.Equal(0, await OutcomeIsAsync(db, key, ErrorCodes.WrongPhase)); // a chave ainda diz "débito feito" no banco

        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("f"))).ErrorCode); // nunca "aplicada"
        Assert.Equal(1, await KeyEntriesAsync(db, key));
        Assert.Equal(0, Rebought(h, seat.TableId, seat.Seat));

        flaky.RevertThrows = 0;
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        await h.SettleAsync();
        Assert.Equal(2, await KeyEntriesAsync(db, key));
        Assert.Equal(1, await OutcomeIsAsync(db, key, ErrorCodes.WrongPhase));
        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("f"))).ErrorCode);
        Assert.Equal(2, await KeyEntriesAsync(db, key));

        await h.Matchmaker.LeaveAsync(a);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat(a, out _) && h.Matchmaker.RetainedSeats == 0);
        await RebuyUncertainTests.AfterNextHandAsync(h, seat.TableId);
        Assert.Null(await db.Escrow.FindByUserAsync(a));
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }
}
