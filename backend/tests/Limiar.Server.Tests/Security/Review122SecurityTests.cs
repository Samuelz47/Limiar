using Limiar.Server.Tests.Matchmaking;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #122 (<c>fix/assento-retido-escrow</c>, P-146/P-160/P-161/P-165;
/// <c>docs/reviews/fix-p146-122-security-review.md</c>). <c>SEC_R122_02_*</c> <b>documenta</b> um finding (o que acontece
/// hoje, na <c>main</c> e no #122); quem corrigir (P-181) inverte a asserção marcada.
/// </summary>
public sealed class Review122SecurityTests(ITestOutputHelper output)
{
    /// <summary>
    /// SEC-R122-02 (documenta): a garantia de P-160 ("no gatilho 2 o lado do ledger é conferido antes de gravar, então a
    /// devolução não cria fichas", <c>04</c> A7) só vale para mãos conferidas. Com a <c>INV-02-LEDGER</c> adiada (quarentena ou
    /// assento retido), o fim da mão grava o escrow sem conferir o
    /// ledger. Fichas sem débito que entram na mesa nessa janela (bug injetado, como no INV02-R2) vão para o escrow; quando
    /// a conferência volta, ela acusa e suspende sem gravar, mas o escrow já tem o excesso e a devolução o paga.
    /// O 4404 da mesa registra <c>ledger − escrow = −100</c> (não é silencioso). Correção (P-181): conferir o lado do ledger
    /// também com a auditoria adiada, contra o livro + o que está em voo (cash-out em quarentena: valor conhecido; débito
    /// incerto: 0 ou o valor), ou ajustar o texto da A7. Aqui o adiamento vem de uma quarentena (cash-out sem resposta), que
    /// se comporta igual na <c>main</c> e no #122.
    /// </summary>
    [Fact]
    public async Task SEC_R122_02_chips_without_debit_written_while_the_audit_is_deferred_are_paid_by_the_refund()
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

        // "c" sai entre mãos com a carteira sem resposta no cash-out: quarentena, INV-02-LEDGER adiada.
        var release = false;
        wallet!.CashOut = r => !release && r.IdempotencyKey.StartsWith($"cashout:{t}:{c.Seat}:", StringComparison.Ordinal)
            ? throw new TimeoutException("carteira sem resposta (teste)")
            : null;
        Assert.True((await h.Matchmaker.LeaveAsync("c")).Ok);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);

        // Bug injetado nessa janela: 100 fichas na mesa para "a" sem débito.
        var actor = h.Table(t).Actor;
        Assert.True((await actor.RebuyAsync(a.Seat, a.PlayerId, 100)).Ok);
        await h.SettleAsync();

        // Uma mão termina com a auditoria adiada: o escrow de "a" grava o stack da mesa, com as 100.
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });
        await h.SettleAsync();
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(h.Granted + 100, h.ChipsInSystem); // o estado gravado já tem as 100 (o que o crash recovery pagaria)

        // A carteira volta: a quarentena paga, a auditoria volta, acusa e a mesa é suspensa.
        release = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Contains(h.Log.Entries, e => e.Message.Contains("ledger − escrow = -100", StringComparison.Ordinal));

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(0, h.Escrow.TotalStack);
        // Inverter na correção (P-181): Σ = concedido.
        Assert.Equal(h.Granted + 100, h.ChipsInSystem);
    }
}
