using System.Diagnostics;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #127 (P-200): <c>infra/monitor/integrity-watch.sh</c>, o alerta da reação à INV-02 que roda no
/// cron do host (<c>docs/reviews/m4-t27-t128-security-review.md</c>). O script roda de verdade (<c>bash</c>), com um
/// <c>docker compose</c> e um <c>curl</c> falsos, como no <c>infra/monitor/test-integrity-watch.sh</c>: o log e o JSON de
/// <c>/admin/integrity</c> de cada rodada vêm de arquivos, e o que iria para o Telegram fica gravado.
/// <para>
/// Os <c>SEC_R127_*</c> provaram os achados como estavam na <c>main</c> (<c>b5a6977</c>); a correção da M4-T29 (P-204, D-100:
/// estado por contador, <c>bootedAtMs</c> da rota, <c>curl -K -</c>) <b>inverteu</b> a asserção marcada. Rodar aqui também põe
/// o teste do próprio script no CI do backend; o job <c>monitor</c> do <c>ci-backend.yml</c> o roda em bash puro (P-194).
/// </para>
/// </summary>
public sealed class Review127MonitorScriptTests(ITestOutputHelper output)
{
    /// <summary>O teste do próprio script (T1..T7: 4403 não alerta, nada de mesa ou chave sai da VPS, falha da rodada sai 2…).</summary>
    [Fact]
    public void Property_monitor_own_test_suite_passes()
    {
        // Teto maior só aqui: o script inteiro espera vários prazos de produção e o runner do CI roda os outros testes junto.
        var (code, text) = Run("bash", Path.Combine(MonitorDir, "test-integrity-watch.sh"), new Dictionary<string, string>(),
            timeoutSeconds: 180);
        output.WriteLine(text);
        Assert.Equal(0, code);
    }

    /// <summary>
    /// <b>SEC-R127-01 (Baixo), caso 1: alerta falso, corrigido (P-204).</b> Antes o script comparava a <b>soma</b> dos
    /// contadores e lia "soma caiu" como reinício; o <c>conservationViolationsActiveTables</c> cai sozinho quando a mesa
    /// suspensa pelo gatilho 1 é encerrada, e a 3ª rodada alertava de novo sem nada novo. Agora o script compara contador a
    /// contador, com o acumulado do gatilho 1 (<c>conservationViolations</c>, P-192) no lugar do total por mesa ativa: a 3ª
    /// rodada fica em silêncio.
    /// </summary>
    [Fact]
    public void SEC_R127_01_closing_a_trigger_1_table_does_not_page_again()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(cvat: 1, cv: 1, suspended: 1)));
        Assert.Equal(0, m.Round(Counters(cvat: 1, cv: 1, suspended: 1)));
        var third = m.Round(Counters(cvat: 0, cv: 1, suspended: 1));
        output.WriteLine(m.Sent);
        Assert.Equal(0, third); // SEC-R127-01 corrigido: sem incidente novo, sem alerta
    }

    /// <summary>
    /// <b>SEC-R127-01, caso 2: alerta perdido, corrigido (P-204).</b> Na mesma rodada, a mesa do gatilho 1 é encerrada (−1) e
    /// outro contador "sempre 0" sobe (+1, aqui <c>cashOutReplays</c>). Com a soma, ficava igual e, com o log perdido, ninguém
    /// era avisado. Contador a contador, o que subiu alerta.
    /// </summary>
    [Fact]
    public void SEC_R127_01_a_new_counter_next_to_a_closing_table_is_paged()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(cvat: 1, cv: 1, suspended: 1)));
        Assert.Equal(0, m.Round(Counters(cvat: 1, cv: 1, suspended: 1)));
        var third = m.Round(Counters(cvat: 0, cv: 1, suspended: 1, replays: 1));
        Assert.Equal(1, third); // SEC-R127-01 corrigido: cashOutReplays 0 → 1 alerta
        Assert.Contains("cashOutReplays=1", m.Sent, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>SEC-R127-01, caso 3: reinício, corrigido (P-204).</b> Uma mesa suspensa pelo gatilho 2 (<c>ledgerViolations=1</c>,
    /// <c>suspendedTables=1</c>), já alertada. A api reinicia (deploy: contadores voltam a 0) e, antes da rodada seguinte,
    /// outra mesa é suspensa pelo gatilho 3 (<c>cashOutRefusals=1</c>, <c>suspendedTables=1</c>). Com a soma, ficava igual à
    /// base e nada saía. Agora a rota diz quando o processo subiu (<c>bootedAtMs</c>): boot novo zera a base e o incidente
    /// novo alerta; e mesmo sem a hora do boot (api anterior), o <c>cashOutRefusals</c> 0 → 1 alerta contador a contador.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SEC_R127_01_a_restart_followed_by_a_new_suspension_is_paged_from_the_counters(bool withBoot)
    {
        using var m = new Monitor();
        long? boot1 = withBoot ? 1_000 : null, boot2 = withBoot ? 2_000 : null;
        Assert.Equal(1, m.Round(Counters(ledger: 1, suspended: 1, boot: boot1)));
        Assert.Equal(0, m.Round(Counters(ledger: 1, suspended: 1, boot: boot1)));
        var after = m.Round(Counters(refusals: 1, suspended: 1, boot: boot2)); // reinício + gatilho 3 entre duas rodadas
        output.WriteLine(m.Sent);
        Assert.Equal(1, after); // SEC-R127-01 corrigido: o incidente novo depois do reinício alerta pelos contadores
        Assert.Contains("cashOutRefusals=1", m.Sent, StringComparison.Ordinal);
    }

    /// <summary>
    /// P-204: um reinício com os <b>mesmos</b> números (outra mesa suspensa pelo mesmo gatilho depois do deploy) também
    /// alerta: a hora do boot mudou, então a base volta a 0. Sem a rota dizer quando o processo subiu, isso era invisível.
    /// </summary>
    [Fact]
    public void Property_restart_with_the_same_numbers_pages_thanks_to_the_boot_time()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(ledger: 1, suspended: 1, boot: 1_000)));
        Assert.Equal(0, m.Round(Counters(ledger: 1, suspended: 1, boot: 1_000)));
        Assert.Equal(1, m.Round(Counters(ledger: 1, suspended: 1, boot: 2_000)));
        Assert.Equal(0, m.Round(Counters(ledger: 1, suspended: 1, boot: 2_000)));
    }

    /// <summary>
    /// <b>SEC-R127-02 (Info), corrigido (P-204).</b> A URL do canal (segredo: desde a M4-T36 é a do Telegram, que contém o
    /// token do bot) ia na <b>linha de comando</b> do <c>curl</c>,
    /// visível em <c>ps</c>/<c>/proc/*/cmdline</c> no host compartilhado (D-033). Agora vai num arquivo de config do curl lido
    /// do stdin (<c>curl -K -</c>): fora do argv, e o curl ainda recebe a URL.
    /// </summary>
    [Fact]
    public void SEC_R127_02_the_channel_url_is_not_on_the_curl_command_line()
    {
        using var m = new Monitor(token: "123456789:topico-secreto-abc123");
        Assert.Equal(1, m.Round(Counters(), log: "crit: Limiar.Server.Tables.IntegrityLog[4402]"));
        Assert.DoesNotContain("topico-secreto-abc123", m.CurlArgs, StringComparison.Ordinal); // SEC-R127-02 corrigido
        Assert.DoesNotContain("tg.invalid", m.CurlArgs, StringComparison.Ordinal);
        Assert.DoesNotContain(ChatId, m.CurlArgs, StringComparison.Ordinal);
        Assert.Contains("-K -", m.CurlArgs, StringComparison.Ordinal);
        Assert.Contains("url = \"https://tg.invalid/bot123456789:topico-secreto-abc123/sendMessage\"", m.CurlStdin,
            StringComparison.Ordinal);
    }

    /// <summary>S1-T7b (SEC-S1-178, PRV-24): o EventId 4815 (<c>PrivateBankDailyLoss</c>) dispara alerta no monitor.</summary>
    [Fact]
    public void S1_T7b_event_4815_private_bank_daily_loss_is_paged()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(), log: "crit: Limiar.Server.Security.Jobs.SecurityJobsService[4815]\n      ALERTA BANCA PRIVADA: perda de 5000"));
        Assert.Contains("4815×1", m.Sent, StringComparison.Ordinal);
        Assert.Contains("resultado da banca privada", m.Sent, StringComparison.Ordinal);
        Assert.DoesNotContain("compra de fichas", m.Sent, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", m.Sent, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ apoio

    private const string ChatId = "-4242424242";

    /// <summary>JSON de <c>/admin/integrity</c>. <paramref name="cv"/>: acumulado do gatilho 1 (P-192); <paramref name="boot"/>: <c>bootedAtMs</c> (P-204), ausente se nulo.</summary>
    private static string Counters(long cvat = 0, long suspended = 0, long replays = 0, long refusals = 0, long ledger = 0,
        long cv = 0, long? boot = null) =>
        $"{{\"conservationViolationsActiveTables\":{cvat},\"ledgerViolations\":{ledger},\"cashOutRefusals\":{refusals}," +
        $"\"suspendedTables\":{suspended},\"cashOutReplays\":{replays},\"uncertainRebuys\":0,\"uncertainBuyIns\":0," +
        $"\"quarantinedSeats\":0,\"retainedSeats\":0,\"draining\":false,\"conservationViolations\":{cv}" +
        (boot is { } b ? $",\"bootedAtMs\":{b}}}" : "}");

    private static string MonitorDir
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "infra", "monitor");
                if (File.Exists(Path.Combine(candidate, "integrity-watch.sh")))
                    return candidate;
            }
            throw new InvalidOperationException("infra/monitor/integrity-watch.sh não encontrado acima de " + AppContext.BaseDirectory);
        }
    }

    private static (int Code, string Output) Run(string file, string arg, IReadOnlyDictionary<string, string> env,
        int timeoutSeconds = 60)
    {
        var psi = new ProcessStartInfo(file, [arg]) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(timeoutSeconds * 1000), $"o script não terminou em {timeoutSeconds} s");
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>Um host falso: diretório de estado do monitor, <c>compose</c> e <c>curl</c> falsos; cada rodada é uma execução do cron.</summary>
    private sealed class Monitor : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("limiar-monitor-").FullName;
        private readonly Dictionary<string, string> _env;

        public Monitor(string token = "123456789:token-de-teste")
        {
            File.WriteAllText(P("env"), $"TELEGRAM_BOT_TOKEN={token}\nTELEGRAM_CHAT_ID={ChatId}\n");
            File.WriteAllText(P("compose"), """
                #!/usr/bin/env bash
                case "$1" in
                  logs) cat "$FAKE_LOGS" ;;
                  exec) cat "$FAKE_COUNTERS" ;;
                esac
                """.Replace("\r", "", StringComparison.Ordinal));
            File.WriteAllText(P("curl"), """
                #!/usr/bin/env bash
                printf '%s\n' "$*" >> "$FAKE_ARGS"
                [[ " $* " == *" -K - "* ]] && cat >> "$FAKE_STDIN"
                [[ " $* " == *" --data-urlencode "* ]] && printf '{"ok":true}\n'
                while [[ $# -gt 0 ]]; do [[ $1 == --data-urlencode ]] && printf '%s\n' "${2#text=}" >> "$FAKE_SENT"; shift; done
                printf 200
                exit 0
                """.Replace("\r", "", StringComparison.Ordinal));
            Assert.False(OperatingSystem.IsWindows(), "o monitor roda no host Linux da VPS (bash, flock)");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(P("compose"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(P("curl"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            File.WriteAllText(P("sent"), "");
            File.WriteAllText(P("args"), "");
            File.WriteAllText(P("stdin"), "");
            _env = new Dictionary<string, string>
            {
                ["COMPOSE_CMD"] = P("compose"), ["CURL_CMD"] = P("curl"),
                ["FAKE_LOGS"] = P("logs"), ["FAKE_COUNTERS"] = P("counters"), ["FAKE_SENT"] = P("sent"), ["FAKE_ARGS"] = P("args"),
                ["FAKE_STDIN"] = P("stdin"),
                ["ALERT_STATE_DIR"] = P("state"), ["ALERT_LOG"] = P("alerts"), ["INTEGRITY_ENV_FILE"] = P("env"), ["TELEGRAM_API_URL"] = "https://tg.invalid",
                ["ALERT_NAME"] = "teste", ["ALERT_HEARTBEAT_URL"] = "",
            };
        }

        public string Sent => File.ReadAllText(P("sent"));
        public string CurlArgs => File.ReadAllText(P("args"));
        public string CurlStdin => File.ReadAllText(P("stdin"));

        /// <summary>Uma rodada do cron com este JSON de contadores e este log desde a rodada anterior; devolve o código de saída.</summary>
        public int Round(string counters, string log = "")
        {
            File.WriteAllText(P("counters"), counters);
            File.WriteAllText(P("logs"), log);
            return Run("bash", Path.Combine(MonitorDir, "integrity-watch.sh"), _env).Code;
        }

        private string P(string name) => Path.Combine(_dir, name);

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); }
            catch (IOException) { }
        }
    }
}
