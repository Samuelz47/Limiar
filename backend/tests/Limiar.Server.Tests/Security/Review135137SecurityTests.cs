using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #137 e do #138 (M4-T29), D-109 (<c>docs/reviews/m4-135-137-security-review.md</c>).
/// <para>
/// Os <c>SEC_R137_*</c> nasceram <b>documentando</b> o comportamento da <c>main</c> (<c>18457a3</c>); os do monitor (02 e 03)
/// já estão invertidos pela P-257, e o 01 pela P-256 (D-119). Os <c>Property_*</c> provam o que a revisão afirma estar certo.
/// </para>
/// </summary>
public sealed class Review135137SecurityTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ P-201: regravação e cash-out sob falhas

    /// <summary>
    /// P-201 e P-136 sob falhas: em cada ciclo o banco fica quase fora do ar (cada chamada de carteira e escrow, inclusive as
    /// leituras da regravação, falha antes de gravar ou depois de gravar com a resposta perdida) enquanto as mãos terminam e
    /// jogadores saem, recompram e tentam entrar; depois volta por um tempo e outros entram nos assentos. No fim todos saem: nenhuma
    /// regravação se perdeu (ninguém preso na quarentena, nenhuma mesa aberta), nenhum cash-out correu contra um escrow
    /// atrasado (sem gatilho 2 nem 3, sem mesa suspensa) e Σ fichas = concedido.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Property_random_outages_never_create_lose_or_strand_chips(int seed)
    {
        var chaos = new Chaos(seed);
        await using var h = new MatchmakerHarness(seed: (ulong)seed,
            wrapWallet: w => new ChaosWallet(w, chaos), wrapEscrow: e => new ChaosEscrow(e, chaos));
        var rng = new Random(seed);
        var players = Enumerable.Range(0, 7).Select(i => h.User($"u{i}")).ToList();

        for (var cycle = 0; cycle < 6; cycle++)
        {
            chaos.Rate = 0;
            foreach (var p in players.Where(_ => rng.Next(4) > 0))
                await h.Matchmaker.JoinAsync(new JoinRequest(p, "rookie", 400 + 100 * rng.Next(7)));
            await h.AdvanceAsync(rng.Next(3_000, 25_000));

            chaos.Rate = 0.93;
            for (var step = 0; step < 4; step++)
            {
                await h.AdvanceAsync(rng.Next(1_000, 12_000));
                var p = players[rng.Next(players.Count)];
                try
                {
                    switch (rng.Next(5))
                    {
                        case 0: await h.Matchmaker.RebuyAsync(p.UserId, 100, Guid.NewGuid()); break;
                        case 1: await h.Matchmaker.JoinAsync(new JoinRequest(p, "rookie", 500)); break;
                        default: await h.Matchmaker.LeaveAsync(p.UserId); break;
                    }
                }
                catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { chaos.Refused++; } // carteira fora: o pedido falha
            }
        }

        chaos.Rate = 0;
        foreach (var p in players)
        {
            await h.Matchmaker.CancelAsync(p.UserId);
            await h.Matchmaker.LeaveAsync(p.UserId);
        }
        await h.AdvanceUntilAsync(() => !h.Registry.Tables.Any() && h.Matchmaker.QuarantinedSeats == 0 && h.Matchmaker.RetainedSeats == 0);
        await h.SettleAsync();

        var rewrites = h.Log.Entries.Count(e => e.Message.Contains("regravado na mão", StringComparison.Ordinal));
        var rounds = h.Log.Entries.Count(e => e.Message.Contains("sem resposta na rodada", StringComparison.Ordinal));
        output.WriteLine($"seed {seed}: {chaos.Failures} falhas ({chaos.Lost} com a resposta perdida), {rewrites} regravações, " +
                         $"{rounds} rodadas sem resposta, {chaos.Refused} pedidos recusados; ChipsInSystem {h.ChipsInSystem} / {h.Granted}");
        Assert.True(chaos.Lost > 10 && rewrites > 0 && rounds > 0, "o roteiro não exercitou a regravação em rodadas");
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.CashOutReplays);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
    }

    /// <summary>
    /// A mesa é suspensa pela conferência da <b>própria rodada</b> da regravação, com os dois humanos esperando por ela: um
    /// débito sem mesa (bug injetado) entrou no ledger e no escrow de "b" enquanto o escrow estava atrasado. Quem esperava
    /// passa a receber a devolução pelo escrow (todos na mesma mão, com o débito de volta), não o valor da mesa: sem gatilho 3,
    /// sem 4404, Σ fichas = concedido.
    /// </summary>
    [Fact]
    public async Task Property_a_round_that_suspends_the_table_refunds_every_waiting_seat_from_the_escrow()
    {
        StaleEscrowTests.OutageEscrow? escrow = null;
        await using var h = new MatchmakerHarness(wrapEscrow: e => escrow = new StaleEscrowTests.OutageEscrow(e)) { ExpectLedgerViolations = true };
        var a = await h.SeatAsync("a", buyIn: 1000);
        var b = await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        await StaleEscrowTests.FailOneHandAsync(h, escrow!, t, keepDown: true);
        var stale = (await h.Escrow.GetAsync(t, a.Seat))!.Stack + (await h.Escrow.GetAsync(t, b.Seat))!.Stack;
        await h.Matchmaker.LeaveAsync("a");
        await h.Matchmaker.LeaveAsync("b");
        await h.SettleAsync();
        Assert.True(h.Matchmaker.QuarantinedSeats >= 2);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);

        Assert.True((await h.Wallet.TopUpAsync(new TopUpRequest(t, b.Seat, 100, "inj:rodada"))).Ok);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _)); // o escrow nem precisa voltar: a leitura já acusa
        await h.SettleAsync();

        output.WriteLine($"escrow antigo a+b {stale}; ChipsInSystem {h.ChipsInSystem} / {h.Granted}");
        Assert.Equal(1, h.Matchmaker.SuspendedTables);
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(2 * MatchmakerHarness.Balance - 2000 + stale,
            await h.Wallet.GetBalanceAsync("a") + await h.Wallet.GetBalanceAsync("b"));
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ P-136: chave do buy-in e commandId

    /// <summary>
    /// O mesmo <c>commandId</c> pelo fio: repetir devolve o mesmo ack com um débito só; outro usuário com o <b>mesmo</b>
    /// <c>commandId</c> tem o próprio assento e o próprio débito (nunca a resposta do outro). Nenhuma chave de buy-in no
    /// ledger leva o <c>commandId</c>, e todas são distintas.
    /// </summary>
    [Fact]
    public async Task Property_same_command_id_debits_once_and_never_answers_for_another_seat()
    {
        await using var host = new AppHost();
        var a = await host.ConnectAsync("a");
        var b = await host.ConnectAsync("b");
        var wallet = host.Services.GetRequiredService<InMemoryWalletService>();
        var id = Guid.NewGuid();
        var join = new JoinMatchmakingCommand(id, "rookie", 600);

        var a1 = await a.Connection.InvokeAsync<CommandAck>("JoinMatchmaking", join);
        var a2 = await a.Connection.InvokeAsync<CommandAck>("JoinMatchmaking", join);
        var b1 = await b.Connection.InvokeAsync<CommandAck>("JoinMatchmaking", join);
        Assert.True(a1.Ok && a2.Ok && b1.Ok);
        Assert.Equal(a1.StateVersion, a2.StateVersion);

        Assert.True(host.Tables.TryGetSeat("a", out var sa));
        Assert.True(host.Tables.TryGetSeat("b", out var sb));
        Assert.NotEqual((sa.TableId, sa.Seat), (sb.TableId, sb.Seat));
        var buyIns = wallet.Ledger.Where(e => e.IdempotencyKey.StartsWith("buyin:", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, buyIns.Count);
        Assert.Equal(2, buyIns.Select(e => e.IdempotencyKey).Distinct().Count());
        Assert.All(buyIns, e => Assert.DoesNotContain(id.ToString("N"), e.IdempotencyKey.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ P-202: Σ 4404 com devolução recusada

    /// <summary>
    /// P-202 com os dois 4404 que a soma conta: o da mesa no gatilho 2 (−50) e o de uma devolução pelo escrow <b>recusada</b>
    /// (o escrow de "b" fica para o crash recovery). O encerramento não repete nenhum dos dois: a soma dos 4404 é exatamente o
    /// ledger final da mesa.
    /// </summary>
    [Fact]
    public async Task Property_closing_4404_does_not_repeat_a_refused_refund_already_reported()
    {
        RefuseRefund? wallet = null;
        await using var h = new MatchmakerHarness(wrapWallet: w => wallet = new RefuseRefund(w)) { ExpectLedgerViolations = true };
        var b = await h.SeatAsync("b", buyIn: 1000);
        var actor = h.Table(b.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == Limiar.Engine.Table.TablePhase.InHand);
        h.HumansPlay = false;
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        lock (h.Escrow.Gate)
        {
            var e = h.Escrow.Find(t, a.Seat)!;
            h.Escrow.Replace(e with { Stack = e.Stack + 50 });
        }
        wallet!.RefuseSeat = b.Seat;
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.SuspendedTables == 1);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();

        var net = await h.Wallet.GetTableNetAsync(t);
        var adjusts = h.Log.Entries.Where(x => x.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal)).Select(x => x.Message).ToList();
        foreach (var m in adjusts) output.WriteLine(m);
        var kept = h.Escrow.TotalStack;
        output.WriteLine($"ledger final {net}; escrow que ficou {kept}");
        Assert.True(kept > 0);
        Assert.Equal(kept - 50, net);
        Assert.Equal(2, adjusts.Count); // −50 da mesa e +kept do assento; nada de um 3º no encerramento
    }

    // ------------------------------------------------------------------ P-192: acumulado do gatilho 1

    /// <summary>
    /// O acumulado do gatilho 1 é <b>exatamente</b> o que a mesa contou, mesmo com vários lotes depois da violação e com a
    /// mesa encerrada. Contar de novo a cada lote faria o monitor (que compara com a rodada anterior) alertar todo minuto.
    /// </summary>
    [Fact]
    public async Task Property_trigger_1_total_is_exactly_what_the_table_counted()
    {
        await using var h = new MatchmakerHarness();
        var a = await h.SeatAsync("a", buyIn: 1000);
        var actor = h.Table(a.TableId).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == Limiar.Engine.Table.TablePhase.InHand);
        await actor.InvokeAsync(current =>
        {
            var hand = current.State.Hand!;
            var (seat, player) = hand.Players.First(p => !p.Value.Folded);
            var state = current.State with { Hand = hand with { Players = hand.Players.SetItem(seat, player with { Stack = player.Stack + 10 }) } };
            typeof(TableActor).GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(actor, current with { State = state });
            return 0;
        });
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();
        output.WriteLine($"mesa {actor.ConservationViolations}; acumulado {h.Matchmaker.ConservationViolations}");
        Assert.True(actor.ConservationViolations >= 1);
        Assert.Equal(actor.ConservationViolations, h.Matchmaker.ConservationViolations);
    }

    // ------------------------------------------------------------------ SEC-R137-02 e 03: monitor

    /// <summary>
    /// <b>SEC-R137-02 (Baixo), corrigido (P-257).</b> O estado avançava <b>antes</b> do envio: com o webhook falhando uma vez, a
    /// rodada seguinte não via novidade, não reenviava e mandava o heartbeat. Agora o alerta fica pendente, vai de novo até o
    /// canal aceitar, e não há heartbeat antes disso.
    /// </summary>
    [Fact]
    public void SEC_R137_02_an_alert_whose_webhook_fails_is_resent_until_the_channel_accepts_it()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        m.HookFails = true;
        m.ClearCurl();
        Assert.Equal(1, m.Round(log: "crit: Limiar.Tables[4402]", ledger: 1));
        Assert.Equal(1, m.Round(ledger: 1)); // sem novidade, mas pendente
        Assert.DoesNotContain("ping.invalid", m.Curl, StringComparison.Ordinal);
        Assert.DoesNotContain("invalid", File.ReadAllText(m.PathOf("state/pending")), StringComparison.Ordinal);

        m.HookFails = false;
        m.ClearCurl();
        var next = m.Round(ledger: 1);
        output.WriteLine(m.Sent);
        Assert.Equal(1, next); // SEC-R137-02 corrigido: reenvia o pendente
        Assert.Contains("hook.invalid", m.Curl, StringComparison.Ordinal);
        Assert.DoesNotContain("ping.invalid", m.Curl, StringComparison.Ordinal);
        Assert.Contains("4402×1", m.Sent, StringComparison.Ordinal);
        Assert.Contains("ledgerViolations=1 (+1)", m.Sent, StringComparison.Ordinal);

        m.ClearCurl();
        Assert.Equal(0, m.Round(ledger: 1)); // entregue: silêncio, e o heartbeat volta
        Assert.DoesNotContain("hook.invalid", m.Curl, StringComparison.Ordinal);
        Assert.Contains("ping.invalid", m.Curl, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>SEC-R137-03 (Baixo), corrigido (P-257).</b> Um 4401 já lido no log não saía se <c>/admin/integrity</c> não respondia.
    /// Agora sai, dizendo que os contadores não foram lidos; a mesma linha não volta nas rodadas seguintes (a janela do log
    /// avança) e a base dos contadores não avança sem leitura.
    /// </summary>
    [Fact]
    public void SEC_R137_03_a_violation_in_the_log_is_paged_once_while_the_api_is_down()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        File.WriteAllText(m.PathOf("state/last_run"), $"{DateTime.UtcNow.AddMinutes(-1):yyyy-MM-ddTHH:mm:ssZ}\n");
        m.ClearCurl();
        m.ApiDown = true;
        var line = $"{DateTime.UtcNow.AddSeconds(-10):yyyy-MM-ddTHH:mm:ssZ} crit: Limiar.Tables[4401]";
        var counters = File.ReadAllText(m.PathOf("state/counters"));

        Assert.Equal(1, m.Round(log: line)); // SEC-R137-03 corrigido
        Assert.Equal(2, m.Round(log: line)); // a linha ficou para trás; a rodada em si falhou
        Assert.Equal(2, m.Round(log: line));
        output.WriteLine(m.Sent);
        Assert.Single(m.Sent.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("4401×1", m.Sent, StringComparison.Ordinal);
        Assert.Contains("contadores não lidos", m.Sent, StringComparison.Ordinal);
        Assert.Equal(counters, File.ReadAllText(m.PathOf("state/counters")));

        m.ApiDown = false; // a api volta com o contador que subiu
        m.ClearCurl();
        Assert.Equal(1, m.Round(ledger: 1));
        Assert.Contains("ledgerViolations=1", m.Sent, StringComparison.Ordinal);
    }

    /// <summary>Contadores ilegíveis: a rodada sai 2 e a janela do log não avança (o que apareceu nela volta na próxima).</summary>
    [Fact]
    public void Property_a_round_without_counters_keeps_the_log_window()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        File.WriteAllText(m.PathOf("state/last_run"), "2026-01-01T00:00:00Z\n");
        m.ApiDown = true;
        Assert.Equal(2, m.Round());
        Assert.Equal("2026-01-01T00:00:00Z", File.ReadAllText(m.PathOf("state/last_run")).Trim());
    }

    /// <summary>Corpo malicioso ou estado corrompido não executa nada, não derruba a rodada e não esconde contador que subiu.</summary>
    [Fact]
    public void Property_monitor_survives_hostile_body_and_corrupted_state()
    {
        using var m = new Monitor();
        var pwned = m.PathOf("pwned");
        Assert.Equal(0, m.Round(extra: $",\"x\":\"$(touch {pwned})`touch {pwned}`\\u0000]]; touch {pwned}\""));
        Assert.False(File.Exists(pwned));

        File.WriteAllText(m.PathOf("state/counters"), $"ledgerViolations=\nx[$(touch {pwned})]=1\nsuspendedTables=abc\n");
        File.WriteAllText(m.PathOf("state/observe"), $"a[$(touch {pwned})]");
        File.WriteAllText(m.PathOf("state/boot"), $"$(touch {pwned})");
        Assert.Equal(1, m.Round(ledger: 1));
        Assert.False(File.Exists(pwned));
        Assert.Equal(0, m.Round(ledger: 1));
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Falhas sorteadas: antes de gravar, ou depois (a resposta se perde).</summary>
    private sealed class Chaos(int seed)
    {
        private readonly Random _rng = new(seed * 7919);
        private readonly Lock _gate = new();

        public double Rate { get; set; }
        public int Failures { get; private set; }
        public int Lost { get; private set; }
        public int Refused { get; set; }

        public async ValueTask<T> RunAsync<T>(Func<ValueTask<T>> op)
        {
            bool fail, after;
            lock (_gate)
            {
                fail = _rng.NextDouble() < Rate;
                after = _rng.Next(2) == 0;
                if (fail) { Failures++; if (after) Lost++; }
            }
            if (!fail) return await op();
            if (after) await op();
            throw new TimeoutException("banco sem resposta (teste)");
        }
    }

    private sealed class ChaosWallet(IWalletService inner, Chaos chaos) : IWalletService
    {
        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => chaos.RunAsync(() => inner.GetBalanceAsync(userId, ct));
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.BuyInAsync(request, ct));
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.TopUpAsync(request, ct));
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.FindTopUpAsync(request, ct));
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            chaos.RunAsync(() => inner.RevertTopUpAsync(original, refusalCode, ct));
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.CashOutAsync(request, ct));
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => chaos.RunAsync(() => inner.GetTableNetAsync(tableId, ct));
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => chaos.RunAsync(() => inner.AuditTableAsync(tableId, ct));
    }

    private sealed class ChaosEscrow(IEscrowStore inner, Chaos chaos) : IEscrowStore
    {
        public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => chaos.RunAsync(() => inner.GetAsync(tableId, seat, ct));
        public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inner.FindByUserAsync(userId, ct);
        public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => chaos.RunAsync(() => inner.IsTableIdUsedAsync(tableId, ct));
        public ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default) =>
            chaos.RunAsync(() => inner.PersistHandAsync(tableId, handNumber, stacks, ct));
    }

    /// <summary>Recusa todo cash-out de um assento (bug injetado): a devolução pelo escrow dele também é recusada.</summary>
    private sealed class RefuseRefund(IWalletService inner) : IWalletService
    {
        public int? RefuseSeat { get; set; }

        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            request.Seat == RefuseSeat ? ValueTask.FromResult(WalletResult.Fail(ErrorCodes.InvalidAmount, 0)) : inner.CashOutAsync(request, ct);

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
    }

    /// <summary>O <c>integrity-watch.sh</c> de verdade, com <c>docker compose</c> e <c>curl</c> falsos; cada rodada é uma execução do cron.</summary>
    private sealed class Monitor : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("limiar-monitor-").FullName;

        public Monitor()
        {
            Script("compose", """
                case "$1" in
                  logs) awk -v s="$4" 's !~ /^[0-9]{4}-/ || $0 !~ /^[0-9]{4}-/ || $1 >= s' "$FAKE/logs" ;;
                  exec) [[ -f $FAKE/apidown ]] && { echo 'service "api" is not running'; exit 1; }; cat "$FAKE/counters" ;;
                esac
                """);
            Script("curl", """
                url=$(cat); echo "$url" >> "$FAKE/curl.log"
                [[ -f $FAKE/hookfails && $url == *hook.invalid* ]] && exit 22
                [[ " $* " == *" --data-urlencode "* ]] && printf '{"ok":true}\n'
                while [[ $# -gt 0 ]]; do [[ $1 == --data-urlencode ]] && printf '%s\n' "${2#text=}" >> "$FAKE/sent"; shift; done
                printf 200
                exit 0
                """);
            ClearCurl();
        }

        public bool HookFails { set => Flag("hookfails", value); }
        public bool ApiDown { set => Flag("apidown", value); }
        public string Curl => File.ReadAllText(PathOf("curl.log"));
        /// <summary>Textos que o canal aceitou desde o último <see cref="ClearCurl"/>.</summary>
        public string Sent => File.ReadAllText(PathOf("sent"));
        public void ClearCurl()
        {
            File.WriteAllText(PathOf("curl.log"), "");
            File.WriteAllText(PathOf("env"), "TELEGRAM_BOT_TOKEN=123456789:token-de-teste\nTELEGRAM_CHAT_ID=-4242\n");
            File.WriteAllText(PathOf("sent"), "");
        }
        public string PathOf(string name) => Path.Combine(_dir, name);

        public int Round(string log = "", long ledger = 0, long boot = 1_000, string extra = "")
        {
            File.WriteAllText(PathOf("logs"), log);
            File.WriteAllText(PathOf("counters"),
                $"{{\"ledgerViolations\":{ledger},\"cashOutRefusals\":0,\"suspendedTables\":{ledger},\"cashOutReplays\":0," +
                $"\"quarantinedSeats\":0,\"retainedSeats\":0,\"conservationViolations\":0,\"bootedAtMs\":{boot}{extra}}}");
            var psi = new ProcessStartInfo("bash", [ScriptPath]) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var (k, v) in new Dictionary<string, string>
                     {
                         ["FAKE"] = _dir, ["COMPOSE_CMD"] = PathOf("compose"), ["CURL_CMD"] = PathOf("curl"),
                         ["ALERT_STATE_DIR"] = PathOf("state"), ["ALERT_LOG"] = PathOf("alerts"), ["ALERT_NAME"] = "teste",
                         ["INTEGRITY_ENV_FILE"] = PathOf("env"), ["TELEGRAM_API_URL"] = "https://hook.invalid", ["ALERT_HEARTBEAT_URL"] = "https://ping.invalid/ok",
                     })
                psi.Environment[k] = v;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(60_000), "o script não terminou em 60 s");
            _ = stdout.Result + stderr.Result;
            return p.ExitCode;
        }

        private static string ScriptPath
        {
            get
            {
                for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                {
                    var candidate = Path.Combine(dir.FullName, "infra", "monitor", "integrity-watch.sh");
                    if (File.Exists(candidate)) return candidate;
                }
                throw new InvalidOperationException("infra/monitor/integrity-watch.sh não encontrado acima de " + AppContext.BaseDirectory);
            }
        }

        private void Flag(string name, bool on)
        {
            if (on) File.WriteAllText(PathOf(name), "");
            else File.Delete(PathOf(name));
        }

        private void Script(string name, string body)
        {
            File.WriteAllText(PathOf(name), "#!/usr/bin/env bash\n" + body.Replace("\r", "", StringComparison.Ordinal) + "\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(PathOf(name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); }
            catch (IOException) { }
        }
    }
}

/// <summary>Crash recovery com conferência do ledger (P-186) no PostgreSQL real.</summary>
[Collection("pg")]
public sealed class Review137RecoverySecurityTests(PgContainerFixture pg)
{
    /// <summary>
    /// <b>SEC-R137-01 (Baixo), corrigido na P-256 (D-119).</b> O recovery é interrompido no meio: a mesa "ta" já foi devolvida
    /// e a "tb" não responde. A partida falha, mas "ta" foi conferida logo depois da última devolução dela: as 100 fichas que
    /// ninguém recebeu de volta saem no 4404 deste boot. O seguinte só vê "tb" e não alerta "ta" de novo.
    /// </summary>
    [Fact]
    public async Task SEC_R137_01_a_table_emptied_by_an_interrupted_recovery_is_audited_once()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        var c = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("ta", 0, "rookie", EscrowOwner.User(a), 400, "k-a"))).Ok);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("ta", 1, "rookie", EscrowOwner.User(b), 400, "k-b"))).Ok);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("ta", 0, 300, "cashout:ta:0:9"))).Ok); // 100 no pote anulado
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("tb", 0, "rookie", EscrowOwner.User(c), 500, "k-c"))).Ok);

        var log = new EventLog();
        var impatient = new LedgerService(db.DataSource, TimeSpan.FromMilliseconds(700));
        await using (var blocker = await db.DataSource.OpenConnectionAsync())
        await using (var tx = await blocker.BeginTransactionAsync())
        {
            await using (var cmd = blocker.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT 1 FROM table_escrow WHERE table_id = 'tb' FOR UPDATE";
                await cmd.ExecuteScalarAsync();
            }
            await Assert.ThrowsAnyAsync<Exception>(() =>
                new EscrowRecoveryService(impatient, db.DataSource, new PersistenceOptions(), log).StartingAsync(CancellationToken.None));
            await tx.RollbackAsync();
        }
        Assert.Null(await db.Escrow.GetAsync("ta", 1)); // "ta" já devolvida; "tb" ainda não

        var second = new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log);
        await second.StartingAsync(CancellationToken.None);
        Assert.Equal(1, second.Report!.Refunded);
        Assert.Equal(100, await db.Wallet.GetTableNetAsync("ta"));
        Assert.Equal(await db.GrantedAsync() - 100, await db.ChipsInSystemAsync()); // nada pago duas vezes
        // Um 4404 da mesa "ta" com 100, somando os dois boots ("log" é o mesmo nos dois).
        var adjust = Assert.Single(log.Entries, e => e.Id == IntegrityLog.ManualAdjustId.Id);
        Assert.StartsWith("ALERTA INV-02 mesa ta: 100 fichas para ajuste manual", adjust.Message, StringComparison.Ordinal);
    }

    /// <summary>A recuperação repetida (outro boot sem escrow) não credita nem alerta de novo.</summary>
    [Fact]
    public async Task Property_repeated_recovery_pays_and_reports_once()
    {
        await using var db = await pg.CreateAsync();
        var a = await db.NewUserAsync(1_000);
        var b = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("ta", 0, "rookie", EscrowOwner.User(a), 400, "k-a"))).Ok);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("ta", 1, "rookie", EscrowOwner.User(b), 400, "k-b"))).Ok);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("ta", 0, 300, "cashout:ta:0:9"))).Ok);
        var log = new EventLog();
        for (var boot = 0; boot < 3; boot++)
            await new EscrowRecoveryService(db.Ledger, db.DataSource, new PersistenceOptions(), log).StartingAsync(CancellationToken.None);
        Assert.Single(log.Entries, e => e.Id == IntegrityLog.ManualAdjustId.Id);
        Assert.Equal(await db.GrantedAsync() - 100, await db.ChipsInSystemAsync());
    }

    private sealed class EventLog : ILogger<EscrowRecoveryService>
    {
        private readonly ConcurrentQueue<(int Id, string Message)> _entries = new();
        public IReadOnlyList<(int Id, string Message)> Entries => [.. _entries];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue((eventId.Id, formatter(state, exception)));
    }
}
