using Limiar.Server.Tests.Matchmaking;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #122 (<c>fix/assento-retido-escrow</c>, P-146/P-160/P-161/P-165;
/// <c>docs/reviews/fix-p146-122-security-review.md</c>). <c>SEC_R122_02_*</c> foi <b>invertido</b> pelo
/// <c>fix/escrow-atrasado</c> (P-181).
/// </summary>
public sealed class Review122SecurityTests(ITestOutputHelper output)
{
    /// <summary>
    /// SEC-R122-02 (invertido na P-181): com a <c>INV-02-LEDGER</c> adiada (aqui, um cash-out em quarentena), o fim da mão
    /// gravava o escrow sem conferir o ledger, e fichas sem débito que entravam na mesa nessa janela (bug injetado, como no
    /// INV02-R2) iam para o escrow e eram pagas pela devolução (Σ = concedido + 100, 4404 de −100). Agora só o lado do
    /// escrow fica adiado: o lado do ledger é conferido contra o livro mais o que está em voo (o cash-out em quarentena pode
    /// ou não ter sido pago: 0 ou o valor dele). As 100 sem débito deixam o ledger abaixo de qualquer soma possível: a mão
    /// não é gravada, a mesa é suspensa já nesse fim de mão, a devolução paga o escrow sem o excesso e Σ = concedido.
    /// </summary>
    [Fact]
    public async Task SEC_R122_02_chips_without_debit_while_the_audit_is_deferred_are_caught_before_the_hand_is_written()
    {
        Review117SecurityTests.ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w))
        {
            ExpectLedgerViolations = true,
        };
        h.HumansPlay = false;
        var b = await h.SeatAsync("b", buyIn: 1000);
        var c = await h.SeatAsync("c", buyIn: 400);
        var a = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(a.TableId, b.TableId);
        Assert.Equal(a.TableId, c.TableId);
        var t = a.TableId;

        // "c" sai entre mãos com a carteira sem resposta no cash-out: quarentena, lado do escrow da INV-02-LEDGER adiado.
        var release = false;
        wallet!.CashOut = r => !release && r.IdempotencyKey.StartsWith($"cashout:{t}:{c.Seat}:", StringComparison.Ordinal)
            ? throw new TimeoutException("carteira sem resposta (teste)")
            : null;
        Assert.True((await h.Matchmaker.LeaveAsync("c")).Ok);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        var escrowA = (await h.Escrow.FindByUserAsync("a"))!;

        // Bug injetado nessa janela: 100 fichas na mesa para "a" sem débito.
        var actor = h.Table(t).Actor;
        Assert.True((await actor.RebuyAsync(a.Seat, a.PlayerId, 100)).Ok);
        await h.SettleAsync();

        // A mão termina com a auditoria adiada: o lado do ledger acusa antes de gravar.
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(escrowA, await h.Escrow.FindByUserAsync("a")); // a mão não foi gravada: o escrow não tem as 100
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Contains(h.Log.Entries, e => e.Message.StartsWith($"ALERTA INV-02 [INV-02-LEDGER] mesa {t}: ", StringComparison.Ordinal)
            && e.Message.Contains("ledger − escrow = 0", StringComparison.Ordinal)
            && e.Message.Contains("em voo", StringComparison.Ordinal)
            && e.Message.Contains("o fim da mão não foi gravado", StringComparison.Ordinal));

        // A carteira volta: a quarentena paga "c" (valor da mesa, decidido antes da suspensão) e os outros saem pelo escrow.
        release = true;
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("c"));
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Equal(h.Granted, h.ChipsInSystem); // P-181: o excesso não é pago
    }
}
