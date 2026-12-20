using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Proposto pela revisão do Security do #122 (<c>docs/reviews/fix-p146-122-security-review.md</c>, condição C2).
/// Carteira PostgreSQL real (Testcontainers). Cobre o cruzamento que o #122 não testa junto: P-146 (assento retido gravado
/// por delta) × P-165 (quem sai no meio da mão tem o valor devido gravado no escrow), com o débito incerto gravado.
/// </summary>
[Collection("pg")]
public sealed class RetainedSeatLeaverPgTests(PgContainerFixture pg)
{
    /// <summary>
    /// Assento retido (débito da recompra gravado sem resposta, estorno sem resposta) e o jogador sai <b>no meio da mão</b>
    /// (forfeit: stack 0 no <c>PotsAwarded</c>). O fim da mão grava o delta <c>devido − gravado</c>, então o escrow dele fica
    /// <c>devido + débito</c> na mão das outras cadeiras. <paramref name="crash"/>: o processo cai antes do estorno e o crash
    /// recovery paga o escrow; senão o estorno responde e o cash-out que esperava paga o devido. Nos dois: o jogador termina
    /// com <c>saldo − buy-in + devido</c> e Σ fichas = concedido (sem a P-165, o escrow ficaria só com o débito e o devido
    /// sumiria no crash).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retained_seat_leaving_mid_hand_keeps_owed_plus_debit_in_the_escrow(bool crash)
    {
        await using var db = await pg.CreateAsync();
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        var a = Guid.NewGuid().ToString();
        var b = await h.SeatAsync(Guid.NewGuid().ToString(), buyIn: 1000);
        var seat = await h.SeatAsync(a, buyIn: 400);
        Assert.Equal(b.TableId, seat.TableId);
        var t = seat.TableId;
        var granted = await db.GrantedAsync();

        h.HumansPlay = false;
        flaky!.Sabotage(Cmd.RebuyKey(a, "r122"), commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync(a, 100, Cmd.Id("r122"))).ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(500, (await db.Escrow.GetAsync(t, seat.Seat))!.Stack);

        // Uma mão começa com "a" nela (assento retido).
        var actor = h.Table(t).Actor;
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand && actor.Current.State.InHand(seat.Seat));
        h.HumansPlay = false;
        var hand = actor.Current.State.HandNumber;

        // Sai no meio da mão com o assento retido: forfeit, a saída é avisada já e o cash-out espera o estorno.
        Assert.True((await h.Matchmaker.LeaveAsync(a)).Ok);
        await h.SettleAsync();
        var (_, _, owed) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == a);

        // A mão termina (e o assento fica livre na mesa): o escrow de "a" = devido + débito, na mão das outras cadeiras.
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => db.Escrow.GetAsync(b.TableId, b.Seat).AsTask().Result is { } e && e.HandNumber >= hand
            && h.Sink.Updates.Where(u => u.TableId == t).SelectMany(u => u.Events).OfType<SeatFreed>().Any(f => f.Seat == seat.Seat));
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        var escrowA = (await db.Escrow.GetAsync(t, seat.Seat))!;
        Assert.Equal(((await db.Escrow.GetAsync(b.TableId, b.Seat))!.HandNumber, owed + 100), (escrowA.HandNumber, escrowA.Stack));
        Assert.Equal(granted, await db.ChipsInSystemAsync());

        if (crash)
        {
            await h.Matchmaker.DisposeAsync();
            await db.Ledger.RecoverEscrowAsync();
            Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        }
        else
        {
            flaky.RevertThrows = 0;
            await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0 && db.Escrow.GetAsync(t, seat.Seat).AsTask().Result is null);
            await h.SettleAsync();
        }
        Assert.Equal(MatchmakerHarness.Balance - 400 + owed, await db.Wallet.GetBalanceAsync(a));
        Assert.Equal(granted, await db.ChipsInSystemAsync()); // regra de ouro 6
    }
}
