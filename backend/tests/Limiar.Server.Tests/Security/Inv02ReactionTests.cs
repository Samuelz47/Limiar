using System.Reflection;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Reação à violação da INV-02 (04 A7, M4-T20, D-079), com a violação injetada em cada um dos quatro gatilhos e numa
/// quarentena: a mesa é suspensa (sem mão nova, sem dinheiro novo), o escrow fica congelado, cada cash-out é pago pelo
/// escrow (crash recovery de uma mesa só) e o alerta sai com o <c>EventId</c> fixo de <see cref="IntegrityLog"/>.
/// </summary>
public sealed class Inv02ReactionTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ INV02-R1: INV-02 da mesa

    /// <summary>
    /// INV02-R1: o "engine" cria 10 fichas no stack de um assento no meio da mão. A mesa não inicia outra mão, todos saem
    /// no cleanup, cada um recebe o escrow do último fim de mão bom (a mão da violação é anulada no dinheiro) e as 10 fichas
    /// não saem da mesa: <c>Σ carteiras + bancas + escrow</c> = concedido.
    /// </summary>
    [Fact]
    public async Task INV02_R1_table_conservation_violation_suspends_and_refunds_the_last_good_escrow()
    {
        await using var h = new MatchmakerHarness();
        var a = await h.SeatAsync("a", buyIn: 1000);
        var actor = h.Table(a.TableId).Actor;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 }
                                        && actor.Current.State.Phase == TablePhase.InHand);
        var hand = actor.Current.State.HandNumber;
        var escrowBefore = h.Escrow.TotalStack;
        Assert.Equal(h.Granted, h.ChipsInSystem);

        await InjectChipsInHandAsync(actor, 10);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        output.WriteLine($"mão {hand}; escrow antes {escrowBefore}; ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");

        Assert.True(actor.ConservationViolations >= 1);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(0, h.Matchmaker.LedgerViolations); // escrow congelado: a INV-02-LEDGER não roda na mesa suspensa
        Assert.Equal(hand, MaxHand(h, a.TableId)); // nenhuma mão nova
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem); // as 10 fichas criadas não foram pagas
        Assert.False(h.Registry.TryGetSeat("a", out _));
        AssertAlert(h, IntegrityLog.TableInv02, a.TableId);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("devolução pelo escrow", StringComparison.Ordinal));

        // O jogador fica livre: entra noutra mesa.
        var again = await h.JoinAsync(h.User("a2"), 400);
        Assert.Equal(JoinStatus.Seated, again.Status);
        Assert.NotEqual(a.TableId, again.Seat!.TableId);
    }

    // ------------------------------------------------------------------ INV02-R2: INV-02-LEDGER

    /// <summary>
    /// INV02-R2: recompra aplicada na mesa sem débito (bug injetado; sem caminho de produção desde a M4-T19). A
    /// <c>INV-02-LEDGER</c> confere o ledger no fim da mão, <b>antes</b> de gravar o escrow (P-160): acusa, a mesa é
    /// suspensa sem gravar a mão, a recompra seguinte é recusada antes de debitar e os cash-outs pagam o escrow do último
    /// fim de mão bom. O excesso sem débito (100) não sai da mesa: Σ = concedido.
    /// </summary>
    [Fact]
    public async Task INV02_R2_ledger_violation_suspends_before_persisting_and_does_not_pay_the_excess()
    {
        await using var h = new MatchmakerHarness { ExpectLedgerViolations = true };
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        var actor = h.Table(a.TableId).Actor;
        Assert.True((await actor.RebuyAsync(a.Seat, a.PlayerId, 100)).Ok); // bug injetado: sem débito
        await h.SettleAsync();

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.True(h.Registry.TryGetSeat("a", out _)); // a mão acabou; o cleanup ainda não

        var ledger = h.Wallet.Ledger.Count;
        var rebuy = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("r2-depois"));
        Assert.Equal((ErrorCodes.ServerDraining, ErrorReasons.TableSuspended), (rebuy.ErrorCode, rebuy.Reason)); // P-142/P-151
        Assert.Equal(ledger, h.Wallet.Ledger.Count); // sem débito

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal([a.TableId], h.Listener.Suspended); // um aviso por mesa
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem); // P-160: o excesso do bug injetado não é pago
        AssertAlert(h, IntegrityLog.LedgerInv02, a.TableId);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.Contains("(sem esta mão)", StringComparison.Ordinal) && e.Message.Contains("ledger − escrow = 0", StringComparison.Ordinal)
            && e.Message.Contains("o fim da mão não foi gravado", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ INV02-R3: cash-out recusado (SEC-T8-03)

    /// <summary>
    /// INV02-R3 (SEC-T8-03): a carteira recusa o cash-out de quem saiu (<c>INVALID_AMOUNT</c>). Antes: escrow órfão e o
    /// usuário preso em <c>ALREADY_SEATED</c>. Agora: o escrow volta na hora com <c>{chave}:e</c>, a mesa é suspensa e o
    /// usuário entra noutra mesa.
    /// </summary>
    [Fact]
    public async Task INV02_R3_refused_cash_out_refunds_the_escrow_and_frees_the_user()
    {
        ScriptedWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new ScriptedWallet(w));
        var player = h.User("a");
        var a = (await h.JoinAsync(player, 1000)).Seat!;
        var actor = h.Table(a.TableId).Actor;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });

        var refused = 0;
        wallet!.CashOut = r =>
            r.IdempotencyKey.StartsWith($"cashout:{a.TableId}:{a.Seat}:", StringComparison.Ordinal) && refused++ == 0
                ? WalletResult.Fail(ErrorCodes.InvalidAmount, 0)
                : null;
        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        await h.SettleAsync();

        Assert.Equal(1, h.Matchmaker.CashOutRefusals);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Null(await h.Escrow.FindByUserAsync("a")); // devolvido, não órfão
        Assert.Contains(h.Wallet.Ledger, l => l.Account == "user:a" && l.Delta > 0 && l.IdempotencyKey.EndsWith(":e", StringComparison.Ordinal));
        AssertAlert(h, IntegrityLog.CashOutRefused, a.TableId);

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        Assert.Equal(h.Granted, h.ChipsInSystem);

        var again = await h.JoinAsync(player, 400);
        Assert.Equal(JoinStatus.Seated, again.Status); // sem ALREADY_SEATED
        Assert.NotEqual(a.TableId, again.Seat!.TableId);
    }

    // ------------------------------------------------------------------ INV02-R4: estorno recusado (SEC-T8-07)

    /// <summary>
    /// INV02-R4 (SEC-T8-07): débito → a mesa recusa (a mão começou entre a pré-checagem e a recompra) → a carteira recusa o
    /// estorno. A repetição da chave devolve a recusa (C3); a mesa é suspensa antes do próximo fim de mão, então o escrow
    /// ainda tem o débito e a devolução pelo escrow o paga de volta: nenhuma ficha some (antes sumiam 100).
    /// </summary>
    [Fact]
    public async Task INV02_R4_refused_rebuy_revert_suspends_and_the_debit_comes_back_through_the_escrow()
    {
        ScriptedWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new ScriptedWallet(w));
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(b.TableId, a.TableId);

        wallet!.BeforeTopUp = async request =>
        {
            if (request.IdempotencyKey != Cmd.RebuyKey("a", "r4")) return;
            while (!actor.Current.State.InHand(a.Seat) || actor.Current.State.Phase != TablePhase.InHand)
            {
                h.Clock.AdvanceTo(h.Clock.NextDueMs!.Value);
                await actor.InvokeAsync(_ => 0);
            }
        };
        wallet.Revert = r => r.IdempotencyKey == Cmd.RebuyKey("a", "r4") ? WalletResult.Fail(ErrorCodes.NotSeated, 0) : null;

        var r1 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("r4"));
        wallet.BeforeTopUp = null;
        Assert.Equal(ErrorCodes.WrongPhase, r1.ErrorCode);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(1, h.Matchmaker.UncertainRebuys);
        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("r4"));
        Assert.Equal(ErrorCodes.WrongPhase, replay.ErrorCode); // C3: nunca "aplicada"

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem); // o débito de 100 voltou
        AssertAlert(h, IntegrityLog.RevertRefused, a.TableId);
    }

    // ------------------------------------------------------------------ INV02-R5: quarentena recusada

    /// <summary>
    /// INV02-R5: o cash-out esgota as tentativas no laço (quarentena) e, na repetição fora dele, a carteira recusa. Antes:
    /// o escrow ficava para o crash recovery e o assento, bloqueado para sempre. Agora: gatilho 3, devolução pelo escrow
    /// com <c>{chave}:e</c>, assento solto e mesa suspensa e destruída.
    /// </summary>
    [Fact]
    public async Task INV02_R5_quarantined_cash_out_refused_on_retry_refunds_the_escrow()
    {
        ScriptedWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new ScriptedWallet(w));
        var player = h.User("a");
        var a = (await h.JoinAsync(player, 1000)).Seat!;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });

        var calls = 0;
        wallet!.CashOut = r =>
        {
            if (!r.IdempotencyKey.StartsWith($"cashout:{a.TableId}:{a.Seat}:", StringComparison.Ordinal) || r.IdempotencyKey.EndsWith(":e", StringComparison.Ordinal))
                return null;
            return ++calls <= Matchmaker.WalletAttempts
                ? throw new TimeoutException("banco fora do ar (teste)")
                : WalletResult.Fail(ErrorCodes.InvalidAmount, 0);
        };
        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 1);
        Assert.False(h.Registry.TryGetSeat("a", out _)); // saiu do registro na hora (quarentena)
        Assert.Equal(0, h.Matchmaker.SuspendedTables);

        await h.AdvanceUntilAsync(() => h.Matchmaker.CashOutRefusals == 1);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();

        Assert.Equal(Matchmaker.WalletAttempts + 1, calls);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        AssertAlert(h, IntegrityLog.CashOutRefused, a.TableId);
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(player, 400)).Status);
    }

    // ------------------------------------------------------------------ INV02-R6: estorno recusado fora do laço (P-161)

    /// <summary>
    /// INV02-R6 (P-161, SEC-R117-03): gatilho 4 <b>fora do laço</b>. O débito da recompra grava sem resposta (assento retido),
    /// "a" joga mãos com o assento retido (o escrow dele anda por delta: stack da mesa + o débito incerto, P-146) e o
    /// estorno, quando a carteira responde, é recusado com o débito confirmado no ledger. A mesa é suspensa, a devolução
    /// pelo escrow paga o stack da mesa e o débito de volta: Σ = concedido, sem 4404; 4401 e 4402.
    /// </summary>
    [Fact]
    public async Task INV02_R6_refused_revert_outside_the_loop_pays_the_confirmed_debit_back_through_the_escrow()
    {
        Review117SecurityTests.ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w));
        h.HumansPlay = false;
        var b = await h.SeatAsync("b", buyIn: 1000);
        var a = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(b.TableId, a.TableId);
        var t = a.TableId;
        var key = Cmd.RebuyKey("a", "r6");
        wallet!.TopUpCommitThenThrow = key;
        wallet.Revert = r => r.IdempotencyKey == key ? Review117SecurityTests.RevertMode.Throw : Review117SecurityTests.RevertMode.Pass;
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("r6"))).ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);

        // Duas mãos com o assento retido: o escrow de "a" fica na mão das outras cadeiras, com o débito.
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("b").Result is { HandNumber: >= 2 });
        await h.SettleAsync();
        var hand = (await h.Escrow.FindByUserAsync("b"))!.HandNumber;
        var tableA = LastStack(h, t, a.Seat);
        Assert.Equal((hand, tableA + 100), ((await h.Escrow.GetAsync(t, a.Seat))!.HandNumber, (await h.Escrow.GetAsync(t, a.Seat))!.Stack));
        Assert.Equal(h.Granted, h.ChipsInSystem);

        wallet.Revert = r => r.IdempotencyKey == key ? Review117SecurityTests.RevertMode.Refuse : Review117SecurityTests.RevertMode.Pass;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"mão {hand}; stack de a {tableA}; ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");

        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        AssertAlert(h, IntegrityLog.RevertRefused, t);
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Equal(ErrorCodes.NotSeated, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("r6"))).ErrorCode); // recusa, nunca "aplicada"
    }

    // ------------------------------------------------------------------ INV02-R7: escrow sem débito, depois de gravar (P-160)

    /// <summary>
    /// INV02-R7 (P-160): o ledger bate antes de gravar, mas o escrow gravado não (escrow de um assento fora da mão com 50
    /// fichas sem débito no ledger). A mesa é suspensa depois de gravar, e como <c>ledger ≠ escrow</c> sai o 4404 da mesa com
    /// <c>ledger − escrow = −50</c> (a devolução pelo escrow paga as 50; o registro é para o ajuste manual).
    /// </summary>
    [Fact]
    public async Task INV02_R7_escrow_without_ledger_after_persisting_suspends_and_reports_the_gap()
    {
        await using var h = new MatchmakerHarness { ExpectLedgerViolations = true };
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        Assert.False(actor.Current.State.InHand(a.Seat)); // fora da mão: o fim dela não grava o escrow de "a"
        lock (h.Escrow.Gate)
        {
            var e = h.Escrow.Find(a.TableId, a.Seat)!;
            h.Escrow.Replace(e with { Stack = e.Stack + 50 }); // bug injetado: escrow sem débito
        }

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 [INV-02-LEDGER] mesa {a.TableId}: ", StringComparison.Ordinal)
            && e.Message.Contains("(com esta mão)", StringComparison.Ordinal) && e.Message.Contains("ledger − escrow = -50", StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 mesa {a.TableId}: -50 fichas para ajuste manual", StringComparison.Ordinal));

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted + 50, h.ChipsInSystem); // pagas pela devolução, como o 4404 registra
        AssertAlert(h, IntegrityLog.LedgerInv02, a.TableId);
    }

    // ------------------------------------------------------------------ contrato do alerta (04 A7.3)

    [Fact]
    public void Alert_event_ids_and_levels_are_fixed()
    {
        var log = new EventLogger();
        IntegrityLog.Violation(log, IntegrityLog.TableInv02, "t1", "x");
        IntegrityLog.TableSuspended(log, IntegrityLog.TableInv02, "t1");
        IntegrityLog.EscrowRefund(log, "t1", 0, "k", 10, 20);
        IntegrityLog.ManualAdjust(log, "t1", 0, "k", 10, "y");

        Assert.Equal(
            [(4401, "IntegrityViolation", LogLevel.Critical), (4402, "IntegrityTableSuspended", LogLevel.Critical),
             (4403, "IntegrityEscrowRefund", LogLevel.Warning), (4404, "IntegrityManualAdjust", LogLevel.Critical)],
            log.Entries.Select(e => (e.Id.Id, e.Id.Name!, e.Level)).ToList());
        Assert.All(log.Entries, e => Assert.StartsWith("ALERTA INV-02", e.Message, StringComparison.Ordinal));
        Assert.Equal(4401, IntegrityLog.ViolationId.Id);
        Assert.Equal(4404, IntegrityLog.ManualAdjustId.Id);
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Alerta 4401 (violação) e 4402 (mesa suspensa) do gatilho, em <c>Critical</c>.</summary>
    private static void AssertAlert(MatchmakerHarness h, string trigger, string tableId)
    {
        var critical = h.Log.Entries.Where(e => e.Level == LogLevel.Critical).Select(e => e.Message).ToList();
        Assert.Contains(critical, m => m.StartsWith($"ALERTA INV-02 [{trigger}] mesa {tableId}: ", StringComparison.Ordinal));
        Assert.Contains(critical, m => m.StartsWith($"ALERTA INV-02 [{trigger}] mesa {tableId} suspensa", StringComparison.Ordinal));
    }

    /// <summary>Stack do assento no último <c>PotsAwarded</c> da mesa.</summary>
    private static long LastStack(MatchmakerHarness h, string tableId, int seat) =>
        h.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<PotsAwarded>().Last()
            .Stacks.Single(x => x.Seat == seat).Amount;

    private static long MaxHand(MatchmakerHarness h, string tableId) =>
        h.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<HandStarted>().Select(e => e.HandNumber).DefaultIfEmpty().Max();

    private static readonly FieldInfo CurrentField =
        typeof(TableActor).GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)!;

    /// <summary>Bug de engine simulado: <paramref name="chips"/> fichas a mais no stack vivo de um assento da mão, sem evento.</summary>
    private static Task InjectChipsInHandAsync(TableActor actor, long chips) => actor.InvokeAsync(current =>
    {
        var hand = current.State.Hand!;
        var (seat, player) = hand.Players.First(p => !p.Value.Folded);
        var state = current.State with { Hand = hand with { Players = hand.Players.SetItem(seat, player with { Stack = player.Stack + chips }) } };
        CurrentField.SetValue(actor, current with { State = state });
        return 0;
    });

    /// <summary>Carteira com respostas roteirizadas por chamada (<c>null</c> = segue para a de verdade).</summary>
    private sealed class ScriptedWallet(IWalletService inner) : IWalletService
    {
        public Func<CashOutRequest, WalletResult?>? CashOut { get; set; }
        public Func<TopUpRequest, WalletResult?>? Revert { get; set; }
        public Func<TopUpRequest, Task>? BeforeTopUp { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
        {
            if (BeforeTopUp is { } hook) await hook(request);
            return await inner.TopUpAsync(request, ct);
        }

        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            Revert?.Invoke(original) is { } scripted ? ValueTask.FromResult(scripted) : inner.RevertTopUpAsync(original, refusalCode, ct);

        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            CashOut?.Invoke(request) is { } scripted ? ValueTask.FromResult(scripted) : inner.CashOutAsync(request, ct);
    }

    private sealed class EventLogger : ILogger
    {
        public List<(EventId Id, LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((eventId, logLevel, formatter(state, exception)));
    }
}
