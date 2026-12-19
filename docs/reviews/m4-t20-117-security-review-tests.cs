// Testes da revisão do Security do #117 (docs/reviews/m4-t20-117-security-review.md, §9). Compilam só com o código
// do #117 (M4-T20), por isso ficam aqui fora do build. Destino: backend/tests/Limiar.Server.Tests/Security/Review117SecurityTests.cs
// (P-164); ao mover, apagar esta cópia e estas três linhas.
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
/// Os dois primeiros testes <b>documentam</b> findings (o que acontece hoje); quem corrigir inverte a asserção marcada.
/// O terceiro confere no PostgreSQL o caminho do gatilho 3 (devolução pelo escrow com <c>{chave}:e</c>), que o #117 só
/// testa em memória.
/// </summary>
public sealed class Review117SecurityTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ SEC-R117-01

    /// <summary>
    /// SEC-R117-01 (documenta): gatilho 2 no sentido "débito que a mesa nunca recebeu" (o contrário do INV02-R2). Desde o
    /// #117 o único teste desse sentido (<c>RebuyKeyAbuseSecurityTests</c>) passou a parar no gatilho 4, antes da
    /// <c>INV-02-LEDGER</c>; este mantém a prova de que o detector acusa. A auditoria roda depois de gravar o escrow da mão,
    /// então o escrow é o número da mesa e a devolução não paga o débito: os 100 saem só no 4401 (ledger − escrow = 100),
    /// sem 4404, embora A7.3 diga que o 4404 é o alerta das "fichas que a reação não devolve".
    /// </summary>
    [Fact]
    public async Task SEC_R117_01_debit_the_table_never_received_is_caught_by_INV_02_LEDGER_and_left_out_of_the_refund()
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
            && e.Message.Contains("ledger − escrow = 100", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Equal(h.Granted - 100, h.ChipsInSystem); // o débito não volta pela reação (ajuste manual pelo 4401)
    }

    // ------------------------------------------------------------------ SEC-R117-02

    /// <summary>
    /// SEC-R117-02 (documenta): o escrow da mão H não foi gravado (carteira fora do ar no fim da mão; aqui simulado
    /// deslocando 50 fichas entre dois escrows, que é o estado que a falha deixa). O perdedor sai primeiro e recebe o
    /// número da mesa (≤ escrow, a carteira aceita); o vencedor sai depois, o cash-out passa do escrow (<c>INVALID_AMOUNT</c>)
    /// e vira o gatilho 3: mesa suspensa, vencedor pago pelo escrow antigo. A mão H conta para um e é anulada para o outro:
    /// 50 fichas somem (nunca são criadas), sem 4404. Antes do #117 o resultado em fichas era o mesmo (escrow órfão até o
    /// crash recovery); o #117 só torna a falha visível e suspende a mesa por um motivo que não é bug.
    /// </summary>
    [Fact]
    public async Task SEC_R117_02_stale_escrow_after_a_failed_hand_persist_suspends_on_the_winner_cash_out_and_loses_the_pot()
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

        // "Gravação do fim da mão H falhou": o escrow ficou no ponto em que o perdedor tinha 50 a mais e o vencedor 50 a menos.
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

        Assert.Equal(1, h.Matchmaker.CashOutRefusals); // gatilho 3 sem bug de mesa nem de carteira
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(0, h.Escrow.TotalStack);
        // Inverter na correção (P-162): Σ = concedido.
        Assert.Equal(granted - 50, h.ChipsInSystem);
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Warning
            && e.Message.Contains($"devolução pelo escrow cashout:{t}:{winner.Seat}:", StringComparison.Ordinal)
            && e.Message.Contains($"de {tableWinner - 50} (a mesa dizia {tableWinner})", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ SEC-R117-03

    /// <summary>
    /// SEC-R117-03 (documenta): gatilho 4 <b>fora do laço</b>, que o #117 não testa. Débito da recompra gravado sem
    /// resposta (assento retido), uma mão termina durante a retenção (o stack guardado anda) e o estorno, quando responde,
    /// é recusado com o débito confirmado no ledger (<c>FindTopUpAsync</c> = <c>Ok</c>). O Matchmaker grava o stack guardado
    /// por cima do escrow (que tinha o débito) e os 100 ficam para o ajuste manual (4404), embora o débito esteja
    /// confirmado e somá-lo ao stack guardado não crie fichas.
    /// </summary>
    [Fact]
    public async Task SEC_R117_03_revert_refused_outside_the_loop_drops_a_confirmed_debit_to_manual_adjust()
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

        // Uma mão termina com o assento retido (o stack guardado anda; o escrow do retido não).
        h.HumansPlay = true;
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.HandNumber >= 1 && actor.Current.State.Phase != TablePhase.InHand
                                        && h.Escrow.ListAsync().Result.Any(e => e.TableId == t && e.Seat != a.Seat && e.HandNumber >= 1));
        Assert.Equal(1, h.Matchmaker.RetainedSeats);

        wallet.Revert = r => r.IdempotencyKey == key ? RevertMode.Refuse : RevertMode.Pass;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.True(await h.Wallet.FindTopUpAsync(new TopUpRequest(t, a.Seat, 100, key)) is { Ok: true }); // débito confirmado no ledger
        Assert.Equal(1, h.Matchmaker.SuspendedTables);

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 mesa {t} assento {a.Seat}: 100 fichas para ajuste manual ({key})", StringComparison.Ordinal));
        // Inverter na correção (P-161): gravar o stack guardado + o débito confirmado → Σ = concedido, sem 4404.
        Assert.Equal(h.Granted - 100, h.ChipsInSystem);
    }

    // ------------------------------------------------------------------ apoio

    internal enum RevertMode { Pass, Throw, Refuse }

    /// <summary>Carteira com ganchos: cash-out roteirizado, débito de recompra gravado sem resposta, estorno que lança ou recusa.</summary>
    internal sealed class ReviewWallet(IWalletService inner) : IWalletService
    {
        private int _topUpThrows = Matchmaker.WalletAttempts;

        public Func<CashOutRequest, WalletResult?>? CashOut { get; set; }
        public string? TopUpCommitThenThrow { get; set; }
        public Func<TopUpRequest, RevertMode>? Revert { get; set; }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);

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
