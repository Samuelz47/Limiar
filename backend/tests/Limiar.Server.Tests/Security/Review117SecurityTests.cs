using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #117 (M4-T20, reação à violação da INV-02; <c>docs/reviews/m4-t20-117-security-review.md</c>).
/// <c>SEC_R117_01_*</c> e <c>SEC_R117_03_*</c> foram <b>invertidos</b> pelo <c>fix/assento-retido-escrow</c> (P-160, P-161) e
/// <c>SEC_R117_02_*</c> pelo <c>fix/escrow-atrasado</c> (P-162, P-182).
/// O terceiro confere no PostgreSQL o caminho do gatilho 3 (devolução pelo escrow com <c>{chave}:e</c>), que o #117 só
/// testa em memória.
/// </summary>
public sealed class Review117SecurityTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ SEC-R117-01

    /// <summary>
    /// SEC-R117-01 (invertido na P-160): gatilho 2 no sentido "débito que a mesa nunca recebeu" (o contrário do INV02-R2).
    /// Desde o #117 o único teste desse sentido (<c>RebuyKeyAbuseSecurityTests</c>) passou a parar no gatilho 4, antes da
    /// <c>INV-02-LEDGER</c>; este mantém a prova de que o detector acusa. O lado do ledger é conferido <b>antes</b> de gravar
    /// o escrow da mão: a mesa é suspensa sem gravar, o escrow ainda tem o débito e a devolução o paga de volta
    /// (Σ = concedido). Ledger = escrow, então não há 4404.
    /// </summary>
    [Fact]
    public async Task SEC_R117_01_debit_the_table_never_received_is_caught_by_INV_02_LEDGER_and_paid_back_by_the_refund()
    {
        await using var h = new MatchmakerHarness { ExpectLedgerViolations = true };
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        // Bug injetado: o ledger e o escrow recebem 100 para a mesa, e a mesa não (sem PlayerRebought).
        Assert.True((await h.Wallet.TopUpAsync(new TopUpRequest(t, a.Seat, 100, "inj:r117-01"))).Ok);
        Assert.Equal(h.Granted, h.ChipsInSystem);

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");

        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 [INV-02-LEDGER] mesa {t}: ", StringComparison.Ordinal)
            && e.Message.Contains("ledger − escrow = 0", StringComparison.Ordinal)
            && e.Message.Contains("o fim da mão não foi gravado", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Equal(h.Granted, h.ChipsInSystem); // P-160: o débito volta pela devolução do escrow
    }

    // ------------------------------------------------------------------ SEC-R117-02

    /// <summary>
    /// SEC-R117-02 (invertido na P-162, <c>fix/escrow-atrasado</c>): a gravação do fim de uma mão falha de verdade (as
    /// tentativas do laço lançam, com ou sem commit), ou falha a leitura do ledger antes dela (SEC-R122-03), e os dois humanos
    /// saem no cleanup dessa mão (os bots saem depois, com a mesa vazia). Antes, quem perdeu a mão recebia o número da mesa
    /// contra o escrow antigo, o cash-out de quem ganhou (humano ou bot) passava do escrow (<c>INVALID_AMOUNT</c>, gatilho 3),
    /// a mesa era suspensa e o pote sumia sem 4404. Agora o escrow da
    /// mesa está marcado como atrasado e é regravado (a mesa inteira, na mesma mão) antes do 1º cash-out: cada um recebe o
    /// valor da mesa, ninguém cai no gatilho 3, a mesa não é suspensa e Σ = concedido.
    /// </summary>
    [Theory]
    [InlineData("gravação sem commit")]
    [InlineData("gravação com commit")]
    [InlineData("leitura do ledger")]
    public async Task SEC_R117_02_failed_hand_persist_is_rewritten_before_the_cash_outs(string failure)
    {
        StaleEscrowTests.OutageEscrow? escrow = null;
        ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(
            wrapWallet: w => wallet = new ReviewWallet(w), wrapEscrow: e => escrow = new StaleEscrowTests.OutageEscrow(e));
        var a = await h.SeatAsync("a", buyIn: 1000);
        var b = await h.SeatAsync("b", buyIn: 1000);
        Assert.Equal(a.TableId, b.TableId);
        var t = a.TableId;
        var actor = h.Table(t).Actor;

        long hand;
        if (failure == "leitura do ledger")
        {
            await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
            hand = actor.Current.State.HandNumber;
            wallet!.AuditThrows = Matchmaker.WalletAttempts; // a próxima leitura é a do fim desta mão
            await h.AdvanceUntilAsync(() => wallet.AuditThrows == 0 && actor.Current.State.Phase == TablePhase.HandComplete);
            await h.SettleAsync();
            Assert.Equal(hand, actor.Current.State.HandNumber);
        }
        else
        {
            hand = (await StaleEscrowTests.FailOneHandAsync(h, escrow!, t, commit: failure == "gravação com commit")).Hand;
        }
        // Quem ganhou a mão (humano ou bot) tem na mesa mais do que no escrow; quem perdeu, menos.
        var state = actor.Current.State;
        var behind = Enumerable.Range(0, state.Seats.Length).Where(s => state.Seats[s] is not null)
            .Select(s => (Seat: s, Table: state.Seats[s]!.Stack, Escrow: h.Escrow.GetAsync(t, s).Result!)).ToList();
        if (failure != "gravação com commit")
            Assert.Contains(behind, x => x.Escrow.HandNumber < hand && x.Escrow.Stack < x.Table); // o escrow do vencedor ficou atrás
        var (loser, winner) = state.Seats[a.Seat]!.Stack <= state.Seats[b.Seat]!.Stack ? (a, b) : (b, a);
        var tableLoser = state.Seats[loser.Seat]!.Stack;
        var tableWinner = state.Seats[winner.Seat]!.Stack;
        var granted = h.Granted;
        Assert.Equal(granted, h.ChipsInSystem);

        await h.Matchmaker.LeaveAsync(loser.UserId);
        await h.Matchmaker.LeaveAsync(winner.UserId);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"{failure}: mão {hand}; " + string.Join("; ", behind.Select(x =>
                             $"assento {x.Seat} mesa {x.Table} escrow {x.Escrow.Stack} (mão {x.Escrow.HandNumber})")) +
                         $"; ChipsInSystem={h.ChipsInSystem} granted={granted}");

        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(MatchmakerHarness.Balance - 1000 + tableLoser, await h.Wallet.GetBalanceAsync(loser.UserId));
        Assert.Equal(MatchmakerHarness.Balance - 1000 + tableWinner, await h.Wallet.GetBalanceAsync(winner.UserId));
        Assert.Equal(granted, h.ChipsInSystem); // P-162: o pote não some
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Message.Contains($"escrow atrasado da mesa {t} regravado na mão {hand}", StringComparison.Ordinal));
    }

    /// <summary>
    /// SEC-R117-02, o mínimo da P-182: o escrow atrás da mesa <b>sem o Matchmaker saber</b> (bug: aqui, 50 fichas deslocadas
    /// à mão entre dois escrows, sem falha de gravação; o espelho acha que o escrow está em dia). O perdedor sai primeiro e
    /// recebe o número da mesa; o cash-out do vencedor passa do escrow e vira o gatilho 3, e ele recebe o escrow antigo. O
    /// pote some (Σ = concedido − 50), mas não em silêncio: quando a mesa suspensa é encerrada, o ledger dela não voltou a 0
    /// e sai o 4404 da mesa com as 50 fichas (antes: nenhum alerta).
    /// </summary>
    [Fact]
    public async Task SEC_R117_02_escrow_behind_without_the_matchmaker_knowing_ends_in_a_4404_for_the_lost_pot()
    {
        await using var h = new MatchmakerHarness();
        var a = await h.SeatAsync("a", buyIn: 1000);
        var b = await h.SeatAsync("b", buyIn: 1000);
        Assert.Equal(a.TableId, b.TableId);
        var t = a.TableId;
        var actor = h.Table(t).Actor;

        // Fim de uma mão já processado pelo Matchmaker (escrow na mão atual), antes do cleanup.
        await h.AdvanceUntilAsync(() =>
            actor.Current.State.Phase == TablePhase.HandComplete
            && h.Escrow.GetAsync(t, a.Seat).Result is { } ea && ea.HandNumber == actor.Current.State.HandNumber
            && h.Escrow.GetAsync(t, b.Seat).Result is { Stack: >= 50 } eb && eb.HandNumber == actor.Current.State.HandNumber);
        var (loser, winner) = a.Seat < b.Seat ? (a, b) : (b, a); // o de assento menor sai primeiro no cleanup
        var tableLoser = actor.Current.State.Seats[loser.Seat]!.Stack;
        var tableWinner = actor.Current.State.Seats[winner.Seat]!.Stack;

        lock (h.Escrow.Gate)
        {
            var el = h.Escrow.Find(t, loser.Seat)!;
            var ew = h.Escrow.Find(t, winner.Seat)!;
            h.Escrow.Replace(el with { Stack = tableLoser + 50 });
            h.Escrow.Replace(ew with { Stack = tableWinner - 50 });
        }
        var granted = h.Granted;
        Assert.Equal(granted, h.ChipsInSystem); // Σ escrow não mudou

        await h.Matchmaker.LeaveAsync(loser.UserId);
        await h.Matchmaker.LeaveAsync(winner.UserId);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"perdedor {loser.Seat} mesa {tableLoser}; vencedor {winner.Seat} mesa {tableWinner}; " +
                         $"ChipsInSystem={h.ChipsInSystem} granted={granted}");

        Assert.Equal(1, h.Matchmaker.CashOutRefusals); // gatilho 3: o Matchmaker não sabia do atraso
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(granted - 50, h.ChipsInSystem);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 mesa {t}: 50 fichas para ajuste manual (ledger − escrow da mesa): mesa suspensa encerrada",
                StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Warning
            && e.Message.Contains($"devolução pelo escrow cashout:{t}:{winner.Seat}:", StringComparison.Ordinal)
            && e.Message.Contains($"de {tableWinner - 50} (a mesa dizia {tableWinner})", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ SEC-R117-03

    /// <summary>
    /// SEC-R117-03 (invertido na P-161): gatilho 4 <b>fora do laço</b>. Débito da recompra gravado sem resposta (assento
    /// retido), uma mão termina durante a retenção e o estorno, quando responde, é recusado com o débito confirmado no
    /// ledger (<c>FindTopUpAsync</c> = <c>Ok</c>). O escrow do retido acompanhou a mesa por delta e ainda guarda o débito
    /// (<c>stack da mesa + débito</c>): a devolução pelo escrow paga os 100 de volta, sem 4404.
    /// </summary>
    [Fact]
    public async Task SEC_R117_03_revert_refused_outside_the_loop_pays_the_confirmed_debit_back_through_the_escrow()
    {
        ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new ReviewWallet(w));
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        var key = Cmd.RebuyKey("a", "r117-03");
        wallet!.TopUpCommitThenThrow = key;
        wallet.Revert = r => r.IdempotencyKey == key ? RevertMode.Throw : RevertMode.Pass;

        Assert.Equal(ErrorCodes.ServerDraining, (await h.Matchmaker.RebuyAsync("a", 100, Cmd.Id("r117-03"))).ErrorCode);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        Assert.Equal(500, (await h.Escrow.GetAsync(t, a.Seat))!.Stack); // o débito está no escrow

        // Uma mão termina com o assento retido (o escrow do retido anda por delta, com o débito).
        h.HumansPlay = true;
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.HandNumber >= 1 && actor.Current.State.Phase != TablePhase.InHand
                                        && h.Escrow.ListAsync().Result.Any(e => e.TableId == t && e.Seat != a.Seat && e.HandNumber >= 1));
        Assert.Equal(1, h.Matchmaker.RetainedSeats);
        var hand = (await h.Escrow.ListAsync()).Where(e => e.TableId == t && e.Seat != a.Seat).Max(e => e.HandNumber);
        Assert.Equal(hand, (await h.Escrow.GetAsync(t, a.Seat))!.HandNumber); // a mesma mão das outras cadeiras
        Assert.Equal(h.Granted, h.ChipsInSystem);

        wallet.Revert = r => r.IdempotencyKey == key ? RevertMode.Refuse : RevertMode.Pass;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.True(await h.Wallet.FindTopUpAsync(new TopUpRequest(t, a.Seat, 100, key)) is { Ok: true }); // débito confirmado no ledger
        Assert.Equal(1, h.Matchmaker.SuspendedTables);

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 [{IntegrityLog.RevertRefused}] mesa {t}: ", StringComparison.Ordinal));
        Assert.Equal(h.Granted, h.ChipsInSystem); // P-161: o débito confirmado volta pela devolução do escrow
    }

    // ------------------------------------------------------------------ apoio

    internal enum RevertMode { Pass, Throw, Refuse }

    /// <summary>Carteira com ganchos: cash-out roteirizado, débito de recompra gravado sem resposta, estorno que lança ou recusa.</summary>
    internal sealed class ReviewWallet(IWalletService inner) : IWalletService
    {
        private int _topUpThrows = Matchmaker.WalletAttempts;

        public Func<CashOutRequest, WalletResult?>? CashOut { get; set; }
        public string? TopUpCommitThenThrow { get; set; }

        /// <summary>Quantas das próximas leituras da <c>INV-02-LEDGER</c> lançam (carteira sem resposta).</summary>
        public int AuditThrows
        {
            get => Volatile.Read(ref _auditThrows);
            set => Volatile.Write(ref _auditThrows, value);
        }

        private int _auditThrows;
        public Func<TopUpRequest, RevertMode>? Revert { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) =>
            Interlocked.Decrement(ref _auditThrows) >= 0
                ? throw new TimeoutException("carteira sem resposta (teste)")
                : Restore(inner.AuditTableAsync(tableId, ct));

        private ValueTask<TableLedgerAudit> Restore(ValueTask<TableLedgerAudit> audit)
        {
            Interlocked.Increment(ref _auditThrows); // não passa de 0 para baixo
            return audit;
        }

        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            CashOut?.Invoke(request) is { } scripted ? ValueTask.FromResult(scripted) : inner.CashOutAsync(request, ct);

        public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
        {
            if (request.IdempotencyKey != TopUpCommitThenThrow || _topUpThrows <= 0)
                return await inner.TopUpAsync(request, ct);
            if (_topUpThrows-- == Matchmaker.WalletAttempts)
                await inner.TopUpAsync(request, ct); // 1ª tentativa: grava e "perde a resposta"
            throw new TimeoutException("carteira sem resposta (teste)");
        }

        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            (Revert?.Invoke(original) ?? RevertMode.Pass) switch
            {
                RevertMode.Throw => throw new TimeoutException("carteira sem resposta (teste)"),
                RevertMode.Refuse => ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0)),
                _ => inner.RevertTopUpAsync(original, refusalCode, ct),
            };
    }
}

/// <summary>Gatilho 3 do #117 no PostgreSQL real (Testcontainers), revisão do Security (<c>docs/reviews/m4-t20-117-security-review.md</c>).</summary>
[Collection("pg")]
public sealed class Review117PgSecurityTests(PgContainerFixture pg)
{
    /// <summary>
    /// Gatilho 3 (SEC-T8-03) com a carteira PostgreSQL real: a carteira recusa o cash-out de quem saiu; a devolução pelo
    /// escrow grava <c>{chave}:e</c> em <c>chip_ledger</c> e <c>wallet_operations</c>, apaga o escrow, conserva as fichas no
    /// banco e deixa o usuário entrar noutra mesa. A repetição da devolução (mesma chave, mesmo valor) é replay sem efeito.
    /// </summary>
    [Fact]
    public async Task Trigger_3_pg_refused_cash_out_refunds_the_escrow_once_with_the_e_key()
    {
        await using var db = await pg.CreateAsync();
        Review117SecurityTests.ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(pg: db, wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w));
        var id = Guid.NewGuid().ToString();
        var player = h.User(id);
        var a = (await h.JoinAsync(player, 1000)).Seat!;
        await h.AdvanceUntilAsync(() => db.Escrow.GetAsync(a.TableId, a.Seat).AsTask().Result is { HandNumber: > 0 });
        var granted = await db.GrantedAsync();

        var refused = 0;
        wallet!.CashOut = r =>
            r.IdempotencyKey.StartsWith($"cashout:{a.TableId}:{a.Seat}:", StringComparison.Ordinal)
            && !r.IdempotencyKey.EndsWith(":e", StringComparison.Ordinal) && refused++ == 0
                ? WalletResult.Fail(ErrorCodes.InvalidAmount, 0)
                : null;
        await h.Matchmaker.LeaveAsync(id);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat(id, out _));
        await h.SettleAsync();

        Assert.Equal(1, h.Matchmaker.CashOutRefusals);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Null(await db.Escrow.GetAsync(a.TableId, a.Seat));
        var like = $"cashout:{a.TableId}:{a.Seat}:%:e";
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key LIKE '{like}' AND delta > 0"));
        var version = await db.ScalarAsync($"SELECT split_part(idempotency_key, ':', 4)::bigint FROM chip_ledger WHERE idempotency_key LIKE '{like}'");
        var eKey = $"cashout:{a.TableId}:{a.Seat}:{version}:e";
        Assert.True(eKey.Length <= 100);
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM wallet_operations WHERE idempotency_key = '{eKey}'"));

        // A mesma devolução de novo (ex.: repetição da quarentena): replay, sem segundo crédito.
        var paid = await db.ScalarAsync($"SELECT delta FROM chip_ledger WHERE idempotency_key = '{eKey}'");
        var again = await db.Wallet.CashOutAsync(new CashOutRequest(a.TableId, a.Seat, paid, eKey));
        Assert.True(again is { Ok: true, Replayed: true });
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE idempotency_key = '{eKey}'"));

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        Assert.Equal(granted, await db.ChipsInSystemAsync());
        Assert.Equal(JoinStatus.Seated, (await h.JoinAsync(player, 400)).Status); // sem ALREADY_SEATED
    }
}
