using System.Collections.Concurrent;
using System.Net;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #127 (M4-T27, <c>GET /admin/integrity</c>) e do #128 (<c>fix/escrow-atrasado</c>, D-090),
/// P-200 (<c>docs/reviews/m4-t27-t128-security-review.md</c>).
/// <para>
/// Os testes <c>SEC_R128_*</c> provaram os achados como o código estava na <c>main</c> (<c>b5a6977</c>); a correção
/// <b>inverte</b> a asserção marcada (M4-T29, D-100: SEC-R128-01 na P-201). Os <c>Property_*</c> provam o que a revisão
/// afirma estar certo.
/// </para>
/// </summary>
public sealed class Review127128SecurityTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ SEC-R128-01: regravação dentro do laço global

    /// <summary>
    /// <b>SEC-R128-01 (Baixo), corrigido na M4-T29 (P-201).</b> Antes, o cash-out que espera a regravação do escrow atrasado
    /// (P-162) voltava da quarentena ao laço e rodava a regravação <b>dentro</b> dele, com as 3 tentativas de cada chamada: com
    /// a leitura do ledger pendurada, o laço — que é <b>global</b>, de todas as mesas — não atendia nem um <c>SyncAsync</c>.
    /// Agora a regravação é uma <b>rodada da mesa</b> (<c>Matchmaker.OnCatchUpDueAsync</c>): uma tentativa, com as leituras
    /// curtas (<see cref="Matchmaker.CatchUpRoundReadTimeoutMs"/>). A leitura pendurada passa do teto, a rodada falha e o laço
    /// segue (asserção invertida). A leitura só é solta depois, então sem o teto o laço nunca responderia; e a contagem de
    /// leituras prova que foi <b>uma</b> tentativa. Nada aqui depende da velocidade da máquina (o prazo de 1 s de antes perdia
    /// para o teto de 500 ms com a CPU disputada).
    /// </summary>
    [Fact]
    public async Task SEC_R128_01_catch_up_round_of_a_waiting_cash_out_does_not_block_the_global_loop()
    {
        StaleEscrowTests.OutageEscrow? escrow = null;
        GateWallet? wallet = null;
        await using var h = new MatchmakerHarness(
            wrapWallet: w => wallet = new GateWallet(w), wrapEscrow: e => escrow = new StaleEscrowTests.OutageEscrow(e));
        var a = await h.SeatAsync("a", buyIn: 1000);
        await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        await StaleEscrowTests.FailOneHandAsync(h, escrow!, t, keepDown: true);
        await h.Matchmaker.LeaveAsync("a");
        await h.Matchmaker.LeaveAsync("b");
        await h.AdvanceAsync(5_000);
        Assert.True(h.Matchmaker.QuarantinedSeats >= 2); // esperando a regravação (escrow fora do ar)

        // A próxima repetição da quarentena roda a regravação; a leitura do ledger dela não responde.
        wallet!.BlockAudits();
        await StepClockUntilAsync(h, wallet.AuditEntered);
        var reads = wallet.Audits.Count;
        var sync = h.Matchmaker.SyncAsync();
        var first = await Task.WhenAny(sync, Task.Delay(20_000));
        var readsAfter = wallet.Audits.Count;
        wallet.ReleaseAudits(); // antes das asserções: sem o teto, o encerramento do harness ficaria preso na leitura
        output.WriteLine($"laço respondeu com a regravação pendurada? {first == sync}");
        Assert.Same(sync, first); // SEC-R128-01 corrigido (P-201): o laço responde com a leitura da regravação pendurada
        Assert.Equal(reads, readsAfter); // uma tentativa por rodada: o laço não esperou por outra leitura
        Assert.InRange(Matchmaker.CatchUpRoundReadTimeoutMs, 1, 500); // e o teto dela continua curto

        await sync;
        escrow!.Down = false;
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// Controle do SEC-R128-01: a repetição da quarentena <b>comum</b> (cash-out sem resposta da carteira, escrow em dia)
    /// roda fora do laço (SEC-M4L-01): com a carteira pendurada na repetição, o laço continua respondendo.
    /// </summary>
    [Fact]
    public async Task Property_plain_quarantine_retry_stays_outside_the_loop()
    {
        GateWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new GateWallet(w));
        var a = await h.SeatAsync("a", buyIn: 1000);
        await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        wallet!.CashOutThrowsFor = $"cashout:{t}:{a.Seat}:";
        await h.Matchmaker.LeaveAsync("a");
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);

        wallet.CashOutThrowsFor = null;
        wallet.BlockCashOuts();
        await StepClockUntilAsync(h, wallet.CashOutEntered);
        var sync = h.Matchmaker.SyncAsync();
        Assert.Same(sync, await Task.WhenAny(sync, Task.Delay(5_000)));

        wallet.ReleaseCashOuts();
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        await h.SettleAsync();
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// SEC-R128-01, segunda metade, corrigida na M4-T29 (P-201): antes, cada assento que esperava (os dois humanos e, depois,
    /// os bots que saem da mesa vazia) rodava a <b>sua</b> regravação, todas da mesma mesa e no mesmo instante (até 4 leituras
    /// do ledger da mesa por instante). Agora os cash-outs esperam a rodada da mesa: no máximo uma leitura do ledger da mesa
    /// por instante, por mais assentos que esperem (asserção invertida).
    /// </summary>
    [Fact]
    public async Task SEC_R128_01_waiting_seats_share_one_catch_up_per_table_per_round()
    {
        StaleEscrowTests.OutageEscrow? escrow = null;
        GateWallet? wallet = null;
        MatchmakerHarness? hh = null;
        await using var h = hh = new MatchmakerHarness(
            wrapWallet: w => wallet = new GateWallet(w, () => hh!.Clock.NowMs), wrapEscrow: e => escrow = new StaleEscrowTests.OutageEscrow(e));
        var a = await h.SeatAsync("a", buyIn: 1000);
        await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        await StaleEscrowTests.FailOneHandAsync(h, escrow!, t, keepDown: true);
        await h.Matchmaker.LeaveAsync("a");
        await h.Matchmaker.LeaveAsync("b");
        await h.SettleAsync();
        var waiting = h.Matchmaker.QuarantinedSeats;
        Assert.True(waiting >= 2);

        wallet!.Audits.Clear();
        await h.AdvanceAsync(60_000);
        var perInstant = wallet.Audits.Where(x => x.TableId == t).GroupBy(x => x.AtMs).Select(g => g.Count()).ToList();
        output.WriteLine($"{waiting} assento(s) esperando; leituras do ledger da mesa em 60 s: {perInstant.Sum()} " +
                         $"em {perInstant.Count} instante(s), máx. {perInstant.Max()} no mesmo instante");
        Assert.Equal(1, perInstant.Max()); // SEC-R128-01 corrigido (P-201): uma regravação por mesa por rodada
        Assert.True(perInstant.Count >= 3); // e as rodadas continuam no ritmo da quarentena enquanto o banco não volta

        escrow!.Down = false;
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    // ------------------------------------------------------------------ SEC-R128-02: 4404 de encerramento pulado

    /// <summary>
    /// <b>SEC-R128-02 (Baixo), corrigido na M4-T29 (P-202, 04 A7.3 da D-099).</b> Antes, o 4404 de encerramento da mesa
    /// suspensa (P-182) só rodava se a mesa ainda não tivesse nenhum 4404 (<c>AdjustReported</c>). Aqui o 1º defeito (escrow com 50 sem débito, INV02-R7) sai no 4404 da mesa com −50; depois
    /// da suspensão um 2º defeito, independente, tira 30 do escrow de outro assento (o caso que a P-182 existe para pegar:
    /// escrow atrás da mesa sem o Matchmaker saber). A devolução paga o escrow, 30 fichas somem, e o encerramento não confere
    /// nada: o único registro continuava dizendo −50, e o ajuste manual feito por ele errava em 30.
    /// Agora o encerramento confere sempre e alerta <c>ledger final − Σ 4404 já dados na mesa</c> (−20 − (−50) = +30):
    /// o 2º 4404 sai com as 30 fichas (asserção invertida).
    /// </summary>
    [Fact]
    public async Task SEC_R128_02_closing_audit_after_an_earlier_4404_reports_the_later_loss()
    {
        await using var h = new MatchmakerHarness { ExpectLedgerViolations = true };
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        Assert.False(actor.Current.State.InHand(a.Seat));
        lock (h.Escrow.Gate)
        {
            var e = h.Escrow.Find(t, a.Seat)!;
            h.Escrow.Replace(e with { Stack = e.Stack + 50 }); // 1º defeito: escrow sem débito
        }

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.LedgerViolations > 0);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        lock (h.Escrow.Gate)
        {
            var e = h.Escrow.Find(t, b.Seat);
            Assert.NotNull(e); // a devolução de "b" ainda não saiu
            h.Escrow.Replace(e with { Stack = e.Stack - 30 }); // 2º defeito, depois do 4404: escrow atrás da mesa
        }

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        var net = await h.Wallet.GetTableNetAsync(t);
        var adjusts = h.Log.Entries.Where(x => x.Level == LogLevel.Critical
            && x.Message.StartsWith($"ALERTA INV-02 mesa {t}", StringComparison.Ordinal)
            && x.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal)).Select(x => x.Message).ToList();
        foreach (var m in adjusts) output.WriteLine(m);
        output.WriteLine($"ledger da mesa no encerramento: {net}; ChipsInSystem − concedido = {h.ChipsInSystem - h.Granted}");

        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted + 50 - 30, h.ChipsInSystem); // 50 pagas a mais (registradas) e 30 sumidas (não registradas)
        Assert.Equal(-20, net);
        Assert.Equal(2, adjusts.Count); // SEC-R128-02 corrigido (P-202): o −50 e o +30 do encerramento
        Assert.StartsWith($"ALERTA INV-02 mesa {t}: -50 fichas para ajuste manual", adjusts[0], StringComparison.Ordinal);
        Assert.StartsWith($"ALERTA INV-02 mesa {t}: 30 fichas para ajuste manual", adjusts[1], StringComparison.Ordinal);
        Assert.Equal(-(-50 + 30), h.ChipsInSystem - h.Granted); // a soma dos alertas acerta exatamente o que divergiu
    }

    // ------------------------------------------------------------------ SEC-R128-03: tolerância do P-181

    /// <summary>
    /// <b>SEC-R128-03 (Info).</b> Com a auditoria adiada, o lado do ledger aceita o livro mais qualquer soma do que está em voo
    /// (P-181, <c>LedgerMatches</c>). O comentário do código diz que um débito sem mesa igual a uma dessas somas "escapa, e aí o
    /// escrow ainda o guarda (o lado do escrow acusa quando a auditoria voltar)". Isso vale para o assento <b>fora</b> da mão;
    /// no assento <b>na</b> mão, a gravação absoluta do fim da mão mascarada apaga o débito do escrow. Aqui: o cash-out de "a"
    /// grava e perde a resposta (quarentena, mas já pago) e um débito de mesmo valor entra no ledger e no escrow de "b", que
    /// está jogando. A mão termina sem acusar (mascarada), o escrow de "b" volta ao stack da mesa, e quando a quarentena
    /// resolve, a mão seguinte acusa pelo lado do ledger: a devolução não paga o débito, que sai no 4404 da mesa (ajuste
    /// manual) em vez de voltar sozinho. Nenhuma ficha some sem alerta; o caminho é o ajuste manual, não a devolução.
    /// <b>Desde a D-167 (SEC-M4L2-07)</b> o lado do escrow vale também com a quarentena em curso: a gravação que apaga o débito
    /// deixa <c>escrow ≠ ledger</c> e é acusada <b>nessa mesma mão</b>, sem esperar a quarentena resolver.
    /// </summary>
    [Fact]
    public async Task SEC_R128_03_debit_masked_by_an_in_flight_sum_is_overwritten_in_an_in_hand_seat_and_comes_back_as_4404()
    {
        GateWallet? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new GateWallet(w)) { ExpectLedgerViolations = true };
        var b = await h.SeatAsync("b", buyIn: 1000);
        var a = await h.SeatAsync("a", buyIn: 1000);
        var t = a.TableId;
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand && actor.Current.State.InHand(b.Seat));
        h.HumansPlay = false;

        wallet!.CashOutCommitThenThrowFor = $"cashout:{t}:{a.Seat}:"; // grava na 1ª tentativa e perde a resposta, e segue sem responder
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        var (_, _, owed) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == "a");
        Assert.Equal(MatchmakerHarness.Balance - 1000 + owed, await h.Wallet.GetBalanceAsync("a")); // já pago
        Assert.True(owed > 0);

        // Débito sem mesa (bug injetado, como no SEC_R117_01_*) de exatamente o valor em voo, no assento que está na mão.
        Assert.True((await h.Wallet.TopUpAsync(new Limiar.Server.Wallet.TopUpRequest(t, b.Seat, owed, "inj:p181"))).Ok);
        var hand = actor.Current.State.HandNumber;
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.GetAsync(t, b.Seat).Result is { } e && e.HandNumber >= hand);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats); // ainda em voo
        Assert.Equal(1, h.Matchmaker.LedgerViolations); // o lado do ledger é mascarado (owed ∈ {0, owed}); o do escrow acusa
        Assert.Equal(actor.Current.State.Seats[b.Seat]!.Stack, (await h.Escrow.GetAsync(t, b.Seat))!.Stack); // débito apagado do escrow

        wallet.CashOutCommitThenThrowFor = null; // a quarentena resolve (replay do que gravou)
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        var adjusts = h.Log.Entries.Where(x => x.Level == LogLevel.Critical
            && x.Message.StartsWith($"ALERTA INV-02 mesa {t}", StringComparison.Ordinal)
            && x.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal)).Select(x => x.Message).ToList();
        foreach (var m in adjusts) output.WriteLine(m);
        output.WriteLine($"devido a \"a\" {owed}; ChipsInSystem − concedido = {h.ChipsInSystem - h.Granted}");

        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(h.Granted - owed, h.ChipsInSystem); // o débito não voltou pela devolução...
        Assert.Contains(adjusts, x => x.StartsWith($"ALERTA INV-02 mesa {t}: {owed} fichas para ajuste manual", StringComparison.Ordinal)); // ...mas saiu no 4404
    }

    // ------------------------------------------------------------------ propriedades do #127 (rota admin)

    /// <summary>
    /// <c>/admin/integrity</c> com o proxy configurado como no compose (<c>ForwardedHeaders__KnownProxies__0</c> = IP fixo do
    /// Caddy): mesmo que a regra <c>handle /admin/*</c> da borda fosse contornada (caixa diferente, barra no fim), a api vê o IP
    /// do cliente (o <c>X-Forwarded-For</c> do proxy conhecido) e devolve <c>404</c> vazio. A barreira não depende só do Caddy.
    /// </summary>
    [Theory]
    [InlineData("/admin/integrity")]
    [InlineData("/ADMIN/Integrity")]
    [InlineData("/admin/integrity/")]
    public async Task Property_integrity_through_the_known_proxy_is_404_for_an_external_client(string path)
    {
        await using var host = new AppHost(
            settings: new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies:0"] = "10.89.10.2" },
            remoteIp: IPAddress.Parse("10.89.10.2"));
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Add("X-Forwarded-For", "203.0.113.7");
        var res = await host.CreateClient().SendAsync(req);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Empty(await res.Content.ReadAsStringAsync());

        // Controle: o roteamento do ASP.NET aceita as três formas (caixa e barra no fim não importam), então de dentro (o
        // cron chama de 127.0.0.1 no container) todas chegam na rota; é por isso que a barreira na api importa.
        await using var inside = new AppHost(remoteIp: IPAddress.Loopback);
        Assert.Equal(HttpStatusCode.OK, (await inside.CreateClient().GetAsync(path)).StatusCode);
    }

    /// <summary>
    /// A rota só lê: chamar <c>/admin/integrity</c> muitas vezes não muda contador nenhum nem o estado de drain (o monitor
    /// chama a cada minuto; um GET não pode virar efeito colateral).
    /// </summary>
    [Fact]
    public async Task Property_integrity_is_read_only()
    {
        await using var host = new AppHost(remoteIp: IPAddress.Loopback);
        var client = host.CreateClient();
        var first = await client.GetStringAsync("/admin/integrity");
        for (var i = 0; i < 20; i++) await client.GetStringAsync("/admin/integrity");
        Assert.Equal(first, await client.GetStringAsync("/admin/integrity"));
        Assert.False(host.Matchmaker.IsDraining);
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Avança o relógio falso prazo a prazo, sem esperar o laço ficar parado, até <paramref name="entered"/>.</summary>
    private static async Task StepClockUntilAsync(MatchmakerHarness h, Func<Task> entered)
    {
        for (var i = 0; i < 1_000 && !entered().IsCompleted; i++)
        {
            if (h.Clock.NextDueMs is { } due) h.Clock.AdvanceTo(due);
            await Task.WhenAny(entered(), Task.Delay(10));
        }
        Assert.True(entered().IsCompleted, "a chamada esperada não aconteceu");
    }

    /// <summary>
    /// Carteira com a leitura da <c>INV-02-LEDGER</c> e o cash-out que podem ficar pendurados (banco sem resposta), e o
    /// registro de cada leitura (mesa e instante do relógio falso).
    /// </summary>
    private sealed class GateWallet(IWalletService inner, Func<long>? now = null) : IWalletService
    {
        private volatile TaskCompletionSource? _auditGate;
        private volatile TaskCompletionSource? _cashOutGate;
        private TaskCompletionSource _auditEntered = New();
        private TaskCompletionSource _cashOutEntered = New();

        public ConcurrentQueue<(long AtMs, string TableId)> Audits { get; } = new();
        public string? CashOutThrowsFor { get; set; }
        public string? CashOutCommitThenThrowFor { get; set; }
        private int _committed;

        public Task AuditEntered() => _auditEntered.Task;
        public Task CashOutEntered() => _cashOutEntered.Task;

        public void BlockAudits()
        {
            _auditEntered = New();
            _auditGate = New();
        }

        public void ReleaseAudits()
        {
            var g = _auditGate;
            _auditGate = null;
            g?.TrySetResult();
        }

        public void BlockCashOuts()
        {
            _cashOutEntered = New();
            _cashOutGate = New();
        }

        public void ReleaseCashOuts()
        {
            var g = _cashOutGate;
            _cashOutGate = null;
            g?.TrySetResult();
        }

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default)
        {
            Audits.Enqueue((now?.Invoke() ?? 0, tableId));
            if (_auditGate is { } g)
            {
                _auditEntered.TrySetResult();
                await g.Task;
            }
            return await inner.AuditTableAsync(tableId, ct);
        }

        public async ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
        {
            if (CashOutThrowsFor is { } prefix && request.IdempotencyKey.StartsWith(prefix, StringComparison.Ordinal))
                throw new TimeoutException("carteira sem resposta (teste)");
            if (CashOutCommitThenThrowFor is { } commit && request.IdempotencyKey.StartsWith(commit, StringComparison.Ordinal))
            {
                if (Interlocked.Exchange(ref _committed, 1) == 0)
                    await inner.CashOutAsync(request, ct); // grava e "perde a resposta"
                throw new TimeoutException("carteira sem resposta (teste)");
            }
            if (_cashOutGate is { } g)
            {
                _cashOutEntered.TrySetResult();
                await g.Task;
            }
            return await inner.CashOutAsync(request, ct);
        }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
    }
}
