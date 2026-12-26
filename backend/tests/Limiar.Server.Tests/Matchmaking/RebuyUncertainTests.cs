using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// M4-T18 (D-075, 03 §5 regras 5 e 7): recompra idempotente até o ledger com a carteira falhando.
/// <list type="bullet">
/// <item><b>P-94</b>: débito sem resposta (3 tentativas esgotadas). Antes, o débito podia estar gravado sem a mesa aplicar,
/// e a repetição da chave achava "débito feito" no <c>FindTopUpAsync</c> e respondia "aplicada" sem ir à mesa: as fichas
/// ficavam no escrow e sumiam no cash-out.</item>
/// <item><b>C3 / SEC-T8-07</b>: a mesa recusou e o estorno falhou (sem resposta ou com erro). Antes, a repetição respondia
/// "aplicada".</item>
/// </list>
/// Agora: a repetição devolve a recusa, nunca debita de novo nem vai à mesa; o assento fica retido até o estorno responder
/// (stack fora do escrow, cash-out adiado, <c>INV-02-LEDGER</c> contando o que está em voo) e nenhuma ficha é criada nem perdida. O harness
/// falha qualquer teste que deixe violação da <c>INV-02-LEDGER</c>.
/// </summary>
public sealed class RebuyUncertainTests
{
    private static int Rebought(MatchmakerHarness h, SeatAssignment seat) =>
        h.Sink.Updates.Where(u => u.TableId == seat.TableId).SelectMany(u => u.Events).OfType<PlayerRebought>().Count(r => r.Seat == seat.Seat);

    private static int KeyEntries(MatchmakerHarness h, string key) =>
        h.Wallet.Ledger.Count(l => l.IdempotencyKey == key || l.IdempotencyKey == "revert:" + key);

    [Fact]
    public async Task P_94_lost_rebuy_debit_is_retained_reverted_out_of_the_loop_and_the_replay_is_refused()
    {
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        var key = Cmd.RebuyKey("a", "k");
        flaky!.Sabotage(key, commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);

        var r1 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"));
        await h.SettleAsync();

        Assert.Equal((ErrorCodes.ServerDraining, ErrorReasons.RebuyPending), (r1.ErrorCode, r1.Reason)); // P-142
        Assert.Equal(3, flaky.TopUpCalls);
        Assert.Equal((1L, 1), (h.Matchmaker.UncertainRebuys, h.Matchmaker.RetainedSeats));
        Assert.Equal(0, Rebought(h, seat));
        Assert.Equal(400, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack); // o débito foi gravado sem resposta
        var ledger = h.Wallet.Ledger.Count;

        // P-94: a repetição não responde "aplicada", não debita e não vai à mesa; outro valor é INVALID_AMOUNT; outra
        // recompra no assento retido espera o estorno.
        var pending = MatchmakingResult.Fail(ErrorCodes.ServerDraining, ErrorReasons.RebuyPending);
        Assert.Equal(pending, await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k")));
        Assert.Equal(MatchmakingResult.Fail(ErrorCodes.InvalidAmount), await h.Matchmaker.RebuyAsync("a", 50, Cmd.Id("k")));
        Assert.Equal(pending, await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k2")));
        await h.SettleAsync();
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(0, Rebought(h, seat));

        // A carteira volta: o estorno, fora do laço, devolve o débito e grava a recusa na chave.
        flaky.RevertThrows = 0;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.Equal(2, KeyEntries(h, key)); // débito + estorno
        Assert.Equal(400, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 400, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);

        // Depois do estorno a recusa vem da carteira; recompra nova vale.
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).ErrorCode);
        Assert.Equal(2, KeyEntries(h, key));
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k2"))).Ok);
        await h.SettleAsync();
        Assert.Equal(1, Rebought(h, seat));
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack);

        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        await h.SettleAsync();
        Assert.Null(await h.Escrow.FindByUserAsync("a"));
        await AfterNextHandAsync(h, seat.TableId, onlyIfInHand: true);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Débito sem resposta que não chegou a ser gravado: o estorno não acha débito, nada é desfeito e a chave fica livre
    /// (como em toda operação que falha, 03 §5 regra 5). A repetição depois disso é a 1ª recompra de verdade: 1 débito.
    /// </summary>
    [Fact]
    public async Task Lost_rebuy_debit_that_was_never_written_frees_the_key_and_the_retry_debits_once()
    {
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        var key = Cmd.RebuyKey("a", "k");
        flaky!.Sabotage(key, commitTopUp: false, topUpThrows: 3, revertThrows: 0);

        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).ErrorCode);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(400, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.Equal(0, KeyEntries(h, key));
        Assert.Equal(400, (await h.Escrow.FindByUserAsync("a"))!.Stack);

        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).Ok);
        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).Ok); // replay
        await h.SettleAsync();
        Assert.Equal(1, KeyEntries(h, key));
        Assert.Equal(1, Rebought(h, seat));
        Assert.Equal(500, (await h.Escrow.FindByUserAsync("a"))!.Stack);
        Assert.Equal(MatchmakerHarness.Balance - 500, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Assento retido atravessando mãos e com saída no meio: o escrow do retido acompanha a mesa por delta e o stack do fim de
    /// mão não apaga o débito incerto dele (P-146); a
    /// <c>INV-02-LEDGER</c> conta o débito como em voo (sem falso positivo); o jogador sai, recebe a saída na hora e o cash-out espera o
    /// estorno. Quando a carteira volta: estorno (tira o débito do escrow), cash-out, assento livre. Nenhuma ficha some.
    /// </summary>
    [Fact]
    public async Task Retained_seat_keeps_the_uncertain_debit_across_hands_and_its_cash_out_waits_for_the_revert()
    {
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        h.HumansPlay = false;
        var b = await h.SeatAsync("b", buyIn: 1000);
        var seat = await h.SeatAsync("a", buyIn: 400);
        Assert.Equal(b.TableId, seat.TableId);
        var key = Cmd.RebuyKey("a", "k");
        flaky!.Sabotage(key, commitTopUp: true, topUpThrows: 3, revertThrows: int.MaxValue);
        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("k"))).ErrorCode);

        // Uma mão inteira com "a" nela, com o assento retido.
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("b").Result is { HandNumber: > 0 });
        await h.SettleAsync();
        var escrowA = (await h.Escrow.FindByUserAsync("a"))!;
        var handB = (await h.Escrow.FindByUserAsync("b"))!.HandNumber;
        var tableA = h.Sink.Updates.Where(u => u.TableId == seat.TableId).SelectMany(u => u.Events).OfType<PotsAwarded>()
            .Last().Stacks.Single(s => s.Seat == seat.Seat).Amount;
        // P-146: o escrow do retido anda com a mesa (mesma mão das outras cadeiras) e guarda o débito incerto (+100).
        Assert.Equal((handB, tableA + 100), (escrowA.HandNumber, escrowA.Stack));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
        // SEC-M4L2-07: a mesa é auditada nos dois lados com o assento retido; o débito incerto está no ledger e no escrow.
        var audit = await h.Wallet.AuditTableAsync(seat.TableId);
        Assert.Equal(audit.LedgerNet, audit.EscrowTotal);

        // Sai com o assento retido: a saída é avisada já; o cash-out espera.
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        await h.SettleAsync();
        var (_, _, cashOut) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == "a");
        Assert.NotNull(await h.Escrow.FindByUserAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance - 500, await h.Wallet.GetBalanceAsync("a"));

        flaky.RevertThrows = 0;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0 && h.Escrow.FindByUserAsync("a").Result is null);
        await h.SettleAsync();
        Assert.Equal(MatchmakerHarness.Balance - 400 + cashOut, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(2, KeyEntries(h, key));
        Assert.Equal(h.Granted, h.ChipsInSystem);

        // Com nada em voo, a INV-02-LEDGER segue valendo na mesa (o harness falha se acusar).
        var hand = (await h.Escrow.FindByUserAsync("b"))!.HandNumber;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("b").Result is { } e && e.HandNumber > hand);
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
    }

    /// <summary>
    /// C3 (SEC-T8-07) com o estorno sem resposta: débito feito → mesa recusa (a mão começou entre a pré-checagem e a
    /// recompra) → estorno esgota as tentativas. A repetição devolve a recusa da mesa, nunca "aplicada", sem débito novo.
    /// Quando a carteira volta, o estorno grava a recusa na chave e as fichas voltam.
    /// </summary>
    [Fact]
    public async Task C3_revert_without_response_keeps_the_table_refusal_for_the_replay_and_reverts_later()
    {
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        var (seat, actor) = await SeatMidHandAsync(h, "a");
        var key = Cmd.RebuyKey("a", "f");
        flaky!.Sabotage(key, commitTopUp: false, topUpThrows: 0, revertThrows: int.MaxValue);
        flaky.BeforeTopUp = () => StartNextHandWithAsync(h, actor, seat.Seat);

        var r1 = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("f"));
        await h.SettleAsync();
        flaky.BeforeTopUp = null;

        Assert.Equal(ErrorCodes.WrongPhase, r1.ErrorCode);
        Assert.Equal(3, flaky.RevertCalls);
        Assert.Equal((1L, 1), (h.Matchmaker.UncertainRebuys, h.Matchmaker.RetainedSeats));
        Assert.Equal(0, Rebought(h, seat));
        var ledger = h.Wallet.Ledger.Count;

        var replay = await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("f"));
        Assert.Equal(ErrorCodes.WrongPhase, replay.ErrorCode); // antes: ok=True (SEC-T8-07)
        Assert.Equal(ledger, h.Wallet.Ledger.Count);
        Assert.Equal(0, Rebought(h, seat));

        flaky.RevertThrows = 0;
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        await h.SettleAsync();
        Assert.Equal(2, KeyEntries(h, key));
        Assert.Equal(ErrorCodes.WrongPhase, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("f"))).ErrorCode); // agora da carteira
        Assert.Equal(2, KeyEntries(h, key));
        Assert.Equal(0, Rebought(h, seat));

        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _) && h.Escrow.FindByUserAsync("a").Result is null);
        await AfterNextHandAsync(h, seat.TableId); // saiu no meio da mão: as fichas que pôs no pote voltam no fim dela
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>C1: o <c>commandId</c> do hub chega ao <c>RebuyAsync</c> pelo gateway real e vira a chave no ledger.</summary>
    [Fact]
    public async Task C1_gateway_passes_the_commandId_to_the_rebuy_key()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        var gateway = new TableGateway(h.Matchmaker, h.Registry, null!, NullLogger<TableGateway>.Instance);
        var location = (await gateway.FindSeatAsync("a", CancellationToken.None))!;
        var commandId = Guid.NewGuid();

        var first = await gateway.SubmitAsync(location, new Rebuy(location.Seat, 100), commandId, null, CancellationToken.None);
        var again = await gateway.SubmitAsync(location, new Rebuy(location.Seat, 100), commandId, null, CancellationToken.None);
        var other = await gateway.SubmitAsync(location, new Rebuy(location.Seat, 50), commandId, null, CancellationToken.None);
        await h.SettleAsync();

        Assert.True(first.Ok);
        Assert.True(again.Ok);
        Assert.Equal(ErrorCodes.InvalidAmount, other.ErrorCode);
        var entry = Assert.Single(h.Wallet.Ledger, l => l.IdempotencyKey.StartsWith("rebuy:", StringComparison.Ordinal));
        Assert.Equal($"rebuy:a:{commandId:D}", entry.IdempotencyKey);
        Assert.Equal(Matchmaker.RebuyKey("a", commandId), entry.IdempotencyKey);
        Assert.Equal(1, Rebought(h, seat));
    }

    [Fact]
    public async Task C1_client_rebuy_without_a_commandId_is_refused_before_the_wallet()
    {
        await using var h = new MatchmakerHarness();
        await Assert.ThrowsAsync<ArgumentException>(() => h.Matchmaker.RebuyAsync("a", 100, Guid.Empty));
        Assert.Equal("rebuy:u:x:00000000-0000-0000-0000-000000000001",
            Matchmaker.RebuyKey("u:x", new Guid("00000000-0000-0000-0000-000000000001"))); // formato fixo no fim (SEC-T8-08 a)
    }

    // ------------------------------------------------------------ apoio

    /// <summary>Mesa com mão em curso (humano "b" + bots) e <paramref name="user"/> sentado no meio dela (fora da mão).</summary>
    internal static async Task<(SeatAssignment Seat, TableActor Actor)> SeatMidHandAsync(MatchmakerHarness h, string user, long buyIn = 400)
    {
        var b = await h.SeatAsync(h.Pg is null ? "b" : Guid.NewGuid().ToString(), buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false; // a mão fica parada até o relógio andar
        var seat = await h.SeatAsync(user, buyIn: buyIn);
        Assert.Equal(b.TableId, seat.TableId);
        Assert.False(actor.Current.State.InHand(seat.Seat));
        return (seat, actor);
    }

    /// <summary>
    /// Espera o próximo fim de mão da mesa (o pote de quem saiu no meio da mão já foi pago aos escrows). Com
    /// <paramref name="onlyIfInHand"/>, só espera se a mesa ainda existe com uma mão em curso (sem humanos não há mão nova).
    /// </summary>
    internal static async Task AfterNextHandAsync(MatchmakerHarness h, string tableId, bool onlyIfInHand = false)
    {
        if (onlyIfInHand && !h.Registry.Tables.Any(t => t.TableId == tableId && t.Actor.Current.State.Phase == TablePhase.InHand))
            return;
        int Hands() => h.Sink.Updates.Count(u => u.TableId == tableId && u.Events.OfType<PotsAwarded>().Any());
        var before = Hands();
        await h.AdvanceUntilAsync(() => Hands() > before);
        await h.SettleAsync();
    }

    /// <summary>Depois da pré-checagem e antes do débito: deixa a mão acabar e a próxima começar com o assento nela.</summary>
    internal static async Task StartNextHandWithAsync(MatchmakerHarness h, TableActor actor, int seat)
    {
        while (!actor.Current.State.InHand(seat) || actor.Current.State.Phase != TablePhase.InHand)
        {
            h.Clock.AdvanceTo(h.Clock.NextDueMs!.Value);
            await actor.InvokeAsync(_ => 0);
        }
    }
}

/// <summary>
/// Carteira que falha de propósito na recompra de uma chave (timeout do banco): <c>TopUpAsync</c> lança
/// <c>topUpThrows</c> vezes (a 1ª pode gravar antes de lançar: commit com a resposta perdida) e o estorno lança
/// <see cref="RevertThrows"/> vezes. O resto passa direto.
/// </summary>
internal sealed class FlakyRebuyWallet(IWalletService inner) : IWalletService
{
    private string? _key;
    private Func<string, bool>? _match;
    private bool _commitTopUp;
    private int _topUpThrows;

    public int RevertThrows { get; set; }
    public int TopUpCalls { get; private set; }
    public int RevertCalls { get; private set; }

    /// <summary>Roda antes do débito da chave sabotada (depois da pré-checagem da mesa).</summary>
    public Func<Task>? BeforeTopUp { get; set; }

    /// <summary>Chave sabotada (<c>null</c> até a 1ª recompra que casar com o <see cref="SabotageFirst"/>).</summary>
    public string? Key => _key;

    /// <summary>Toda chamada de <c>TopUpAsync</c>, na ordem, inclusive as tentativas que lançaram.</summary>
    public ConcurrentQueue<TopUpRequest> TopUps { get; } = new();

    public void Sabotage(string key, bool commitTopUp, int topUpThrows, int revertThrows)
    {
        _key = key;
        _commitTopUp = commitTopUp;
        _topUpThrows = topUpThrows;
        RevertThrows = revertThrows;
    }

    /// <summary>
    /// Como <see cref="Sabotage"/>, na 1ª chave que casar: a da recompra do bot leva o número da mão, que o teste não sabe
    /// antes (P-143).
    /// </summary>
    public void SabotageFirst(Func<string, bool> match, bool commitTopUp, int topUpThrows, int revertThrows)
    {
        _match = match;
        _commitTopUp = commitTopUp;
        _topUpThrows = topUpThrows;
        RevertThrows = revertThrows;
    }

    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
    public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

    public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        TopUps.Enqueue(request);
        if (_key is null && _match?.Invoke(request.IdempotencyKey) == true) _key = request.IdempotencyKey;
        if (request.IdempotencyKey != _key) return await inner.TopUpAsync(request, ct);
        if (BeforeTopUp is { } hook && TopUpCalls == 0) await hook();
        TopUpCalls++;
        if (_topUpThrows <= 0) return await inner.TopUpAsync(request, ct);
        _topUpThrows--;
        if (_commitTopUp)
        {
            _commitTopUp = false;
            await inner.TopUpAsync(request, ct);
        }
        throw new TimeoutException("carteira sem resposta (teste)");
    }

    public async ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
    {
        if (original.IdempotencyKey != _key) return await inner.RevertTopUpAsync(original, refusalCode, ct);
        RevertCalls++;
        if (RevertThrows > 0)
        {
            RevertThrows--;
            throw new TimeoutException("carteira sem resposta (teste)");
        }
        return await inner.RevertTopUpAsync(original, refusalCode, ct);
    }
}
