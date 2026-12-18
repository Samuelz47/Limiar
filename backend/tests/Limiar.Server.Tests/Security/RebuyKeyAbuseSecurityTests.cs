using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Verificação do Security do PR #41 (SEC-T8-01/02, D-030; <c>docs/reviews/m2-t8-security-review.md</c>, "Verificação do #41").
/// Caminhos alternativos ao Apêndice A que a M4-T18 abre quando a chave de recompra passar a ser o <c>commandId</c> do
/// cliente: a mesma chave em paralelo, chaves distintas em paralelo, a chave reusada depois de sair e voltar ao mesmo assento,
/// a chave reusada durante o drain, e a falha do estorno (débito feito → mesa recusa → estorno falha). Em todos: nenhuma ficha
/// criada (regra de ouro 6), no máximo 1 débito por chave (regra de ouro 5), e divergência mesa × ledger acusada pela
/// <c>INV-02-LEDGER</c> nos dois sentidos.
/// </summary>
public sealed class RebuyKeyAbuseSecurityTests(ITestOutputHelper output)
{
    private static int Rebought(MatchmakerHarness h, string tableId, int seat) =>
        h.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<PlayerRebought>().Count(r => r.Seat == seat);

    private static int UserDebits(MatchmakerHarness h, string userId) =>
        h.Wallet.Ledger.Count(l => l.Account == "user:" + userId && l.Delta < 0);

    /// <summary>
    /// Cliente que dispara o mesmo <c>commandId</c> várias vezes ao mesmo tempo (várias conexões, ou reenvio depois de 60 s
    /// em paralelo com o original). O Matchmaker serializa: 1 débito, 1 aplicação, todas as respostas iguais.
    /// </summary>
    [Fact]
    public async Task Same_key_fired_concurrently_debits_and_applies_once()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-par"))));
        await h.SettleAsync();

        Assert.All(results, r => Assert.True(r.Ok));
        Assert.Equal(1, Rebought(h, seat.TableId, seat.Seat));
        Assert.Equal(2, UserDebits(h, "a")); // buy-in + 1 recompra
        Assert.Equal(500, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Chaves distintas em paralelo (recompras legítimas diferentes): cada pré-checagem vê a anterior já aplicada, então o
    /// máximo do buy-in (rookie: 1000) vale e cada recompra aplicada tem exatamente um débito.
    /// </summary>
    [Fact]
    public async Task Distinct_keys_fired_concurrently_respect_the_max_buy_in_and_debit_once_each()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 700);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => h.Matchmaker.RebuyAsync("a", 100, Cmd.Id($"cmd-{i}"))));
        await h.SettleAsync();

        var applied = results.Count(r => r.Ok);
        Assert.Equal(3, applied); // 700 → 1000
        Assert.All(results.Where(r => !r.Ok), r => Assert.Equal(ErrorCodes.InvalidAmount, r.ErrorCode));
        Assert.Equal(applied, Rebought(h, seat.TableId, seat.Seat));
        Assert.Equal(1 + applied, UserDebits(h, "a"));
        Assert.Equal(1000, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(1000, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Chave de uma recompra de uma estadia anterior (já saiu, cash-out feito) reusada depois de voltar ao <b>mesmo</b>
    /// assento da mesma mesa (o conteúdo gravado bate): devolve o desfecho gravado, sem débito e sem ir à mesa. Noutro
    /// conteúdo (outro valor), <c>INVALID_AMOUNT</c>. Nenhuma ficha criada, nenhum escrow órfão.
    /// </summary>
    [Fact]
    public async Task Key_from_a_previous_sitting_replayed_after_cash_out_and_rejoin_changes_nothing()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var b = await h.SeatAsync("b", buyIn: 1000); // mantém a mesa viva: a volta cai no mesmo assento
        var first = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(b.TableId, first.TableId);
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-old"))).Ok);
        await h.SettleAsync();
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Null(await h.Escrow.FindByUserAsync("a"));

        var again = await h.JoinAsync(h.User("a", balance: await h.Wallet.GetBalanceAsync("a")), 400);
        Assert.Equal((JoinStatus.Seated, first.TableId, first.Seat), (again.Status, again.Seat!.TableId, again.Seat.Seat));
        var ledger = h.Wallet.Ledger.Count;
        var rebought = Rebought(h, first.TableId, first.Seat);

        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-old"));
        var otherAmount = await h.Matchmaker.RebuyAsync("a", 50, Cmd.Id("cmd-old"));
        await h.SettleAsync();
        output.WriteLine($"replay mesma estadia anterior: ok={replay.Ok} code={replay.ErrorCode}; outro valor: {otherAmount.ErrorCode}");

        Assert.Equal(ErrorCodes.InvalidAmount, otherAmount.ErrorCode);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(rebought, Rebought(h, first.TableId, first.Seat));
        Assert.Equal(400, h.StateOf(first.TableId).Seats[first.Seat]!.Stack);
        Assert.Equal(400, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Chave de outra mesa: o usuário sai e senta numa mesa nova (outro <c>tableId</c>); reusar a chave dá
    /// <c>INVALID_AMOUNT</c> sem efeito (a chave fica presa a mesa, assento e valor).
    /// </summary>
    [Fact]
    public async Task Key_replayed_at_another_table_is_invalid_amount_without_effect()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var first = await h.SeatAsync("a", buyIn: 400);
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-t"))).Ok);
        await h.SettleAsync();
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();

        var again = await h.JoinAsync(h.User("a", balance: await h.Wallet.GetBalanceAsync("a")), 400);
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.NotEqual(first.TableId, again.Seat!.TableId); // a 1ª mesa foi destruída ao esvaziar
        var ledger = h.Wallet.Ledger.Count;

        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-t"));
        await h.SettleAsync();

        Assert.Equal(ErrorCodes.InvalidAmount, replay.ErrorCode);
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(0, Rebought(h, again.Seat.TableId, again.Seat.Seat));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Recompra durante o drain (03 §9): o drain tira da mesa quem não está numa mão (cash-out pelo <c>PlayerRemoved</c>);
    /// depois disso, nem a repetição de uma chave aplicada antes do drain nem uma chave nova mexem em dinheiro
    /// (<c>NOT_SEATED</c> antes de consultar a carteira). Tudo volta à carteira, sem escrow órfão.
    /// </summary>
    [Fact]
    public async Task Replay_and_new_rebuy_during_drain_mint_nothing()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-pre"))).Ok);
        await h.SettleAsync();

        await h.Matchmaker.DrainAsync();
        await h.SettleAsync();
        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-pre"));
        var fresh = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-drain"));
        await h.SettleAsync();
        output.WriteLine($"drain: replay ok={replay.Ok} code={replay.ErrorCode}; nova ok={fresh.Ok} code={fresh.ErrorCode}");

        Assert.False(fresh.Ok);
        Assert.Equal(1, Rebought(h, seat.TableId, seat.Seat));
        Assert.Equal(2, UserDebits(h, "a")); // buy-in + a recompra de antes do drain
        if (h.Registry.TryGetSeat("a", out _))
        {
            await h.Matchmaker.LeaveAsync("a");
            await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        }
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Falha no meio: débito feito → mesa recusa (a mão começou entre a pré-checagem e a recompra) → o estorno falha (no M4:
    /// erro de banco). Propriedades de segurança: nenhuma ficha criada e a <c>INV-02-LEDGER</c> acusa no fim da mão seguinte
    /// (o ledger tem um débito que a mesa nunca recebeu: o sentido contrário ao teste de <c>RebuyReplayTests</c>).
    /// A repetição da chave devolve a recusa da mesa, nunca "aplicada" (SEC-T8-07, condição C3 da M4-T18, D-075: o desfecho
    /// "estorno pendente" fica no Matchmaker, porque a carteira ainda diz "débito feito"); as fichas do débito somem do escrow
    /// no <c>PersistHandAsync</c> (nunca são criadas) e a reação é da M4-T20.
    /// </summary>
    [Fact]
    public async Task Debit_then_table_refusal_then_failed_revert_mints_nothing_and_is_flagged_by_INV_02_ledger()
    {
        FailingRevertWallet? hooked = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => hooked = new FailingRevertWallet(w)) { ExpectLedgerViolations = true };
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(b.TableId, seat.TableId);
        Assert.False(actor.Current.State.InHand(seat.Seat));

        hooked!.BeforeTopUp = async request =>
        {
            if (request.IdempotencyKey != Cmd.RebuyKey("a", "cmd-f")) return;
            while (!actor.Current.State.InHand(seat.Seat) || actor.Current.State.Phase != TablePhase.InHand)
            {
                h.Clock.AdvanceTo(h.Clock.NextDueMs!.Value);
                await actor.InvokeAsync(_ => 0);
            }
        };
        var r1 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-f"));
        await h.SettleAsync();
        hooked.BeforeTopUp = null;
        Assert.Equal(ErrorCodes.WrongPhase, r1.ErrorCode);
        Assert.Equal(1, hooked.FailedReverts);
        Assert.Equal(0, Rebought(h, seat.TableId, seat.Seat));

        var ledger = h.Wallet.Ledger.Count;
        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("cmd-f"));
        await h.SettleAsync();
        output.WriteLine($"estorno falhou; repetição da chave: ok={replay.Ok} code={replay.ErrorCode}");
        Assert.Equal(ErrorCodes.WrongPhase, replay.ErrorCode); // C3: nunca "aplicada"
        Assert.Equal(1, h.Matchmaker.UncertainRebuys);
        Assert.Equal(0, h.Matchmaker.RetainedSeats); // a carteira respondeu (recusou): não há o que repetir
        Assert.Equal(ledger, h.Wallet.Ledger.Count); // a repetição não debita de novo
        Assert.Equal(0, Rebought(h, seat.TableId, seat.Seat)); // nem vai à mesa

        h.HumansPlay = true;
        // A mão anterior pode ter acabado durante o gancho: o PotsAwarded dela é processado depois do débito e já acusa.
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        await h.SettleAsync();
        output.WriteLine($"INV-02-LEDGER: {h.Matchmaker.LedgerViolations} violações; ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");

        Assert.True(h.Matchmaker.LedgerViolations >= 1);
        Assert.Equal(0, actor.ConservationViolations); // a INV-02 da mesa (autorreferente) não vê nada
        Assert.True(h.ChipsInSystem <= h.Granted); // falha segura em dinheiro: pode perder (escrow sobrescrito), nunca criar
        Assert.Contains(h.Log.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Critical
            && e.Message.Contains("INV-02-LEDGER", StringComparison.Ordinal));

        // Saída: o cash-out é o stack da mesa (sem os 100), o escrow é apagado e os 100 debitados somem (SEC-T8-07).
        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        await h.SettleAsync();
        output.WriteLine($"depois da saída: escrow={(await h.Escrow.FindByUserAsync("a"))?.Stack} ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.True(h.ChipsInSystem <= h.Granted);
    }

    /// <summary>Carteira cujo estorno de recompra falha (simula erro do banco no M4), com gancho antes do débito.</summary>
    private sealed class FailingRevertWallet(IWalletService inner) : IWalletService
    {
        public Func<TopUpRequest, Task>? BeforeTopUp { get; set; }
        public int FailedReverts { get; private set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
        {
            if (original.IdempotencyKey.StartsWith("botrebuy:", StringComparison.Ordinal))
                return inner.RevertTopUpAsync(original, refusalCode, ct);
            FailedReverts++;
            return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
        }

        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
        {
            if (BeforeTopUp is { } hook) await hook(request);
            return await inner.TopUpAsync(request, ct);
        }
    }
}
