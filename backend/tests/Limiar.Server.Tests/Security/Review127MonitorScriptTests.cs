using System.Diagnostics;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #127 (P-200): <c>infra/monitor/integrity-watch.sh</c>, o alerta da reação à INV-02 que roda no
/// cron do host (<c>docs/reviews/m4-t27-t128-security-review.md</c>). O script roda de verdade (<c>bash</c>), com um
/// <c>docker compose</c> e um <c>curl</c> falsos, como no <c>infra/monitor/test-integrity-watch.sh</c>: o log e o JSON de
/// <c>/admin/integrity</c> de cada rodada vêm de arquivos, e o que iria para o webhook fica gravado.
/// <para>
/// Os <c>SEC_R127_*</c> provam os achados como estão na <c>main</c> (<c>b5a6977</c>); quem corrigir <b>inverte</b> a asserção
/// marcada. Rodar aqui também põe o teste do próprio script no CI do backend (hoje ele não roda em CI nenhum, P-194).
/// </para>
/// </summary>
public sealed class Review127MonitorScriptTests(ITestOutputHelper output)
{
    /// <summary>O teste do próprio script (T1..T7: 4403 não alerta, nada de mesa ou chave sai da VPS, falha da rodada sai 2…).</summary>
    [Fact]
    public void Property_monitor_own_test_suite_passes()
    {
        var (code, text) = Run("bash", Path.Combine(MonitorDir, "test-integrity-watch.sh"), new Dictionary<string, string>());
        output.WriteLine(text);
        Assert.Equal(0, code);
    }

    /// <summary>
    /// <b>SEC-R127-01 (Baixo), caso 1: alerta falso.</b> O script compara a <b>soma</b> dos contadores "sempre 0" com a da
    /// rodada anterior e lê "soma caiu" como reinício do processo (zera a base). Mas um deles,
    /// <c>conservationViolationsActiveTables</c>, cai sozinho quando a mesa suspensa pelo gatilho 1 é encerrada (P-192).
    /// Rodada 1: gatilho 1 (alerta certo). Rodada 2: igual (silêncio certo). Rodada 3: a mesa foi encerrada, nada novo
    /// aconteceu, e o script alerta de novo (<c>suspendedTables=1</c>), como se fosse um incidente novo.
    /// </summary>
    [Fact]
    public void SEC_R127_01_closing_a_trigger_1_table_reads_as_a_restart_and_pages_again()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(cvat: 1, suspended: 1)));
        Assert.Equal(0, m.Round(Counters(cvat: 1, suspended: 1)));
        var third = m.Round(Counters(cvat: 0, suspended: 1));
        output.WriteLine(m.Sent);
        Assert.Equal(1, third); // SEC-R127-01: alerta sem incidente novo (inverter: 0)
    }

    /// <summary>
    /// <b>SEC-R127-01, caso 2: alerta perdido.</b> Na mesma rodada, a mesa do gatilho 1 é encerrada (−1) e outro contador
    /// "sempre 0" sobe (+1, aqui <c>cashOutReplays</c>, que não suspende mesa). A soma fica igual e, com o log perdido (o caso
    /// para o qual os contadores existem: rotação do <c>json-file</c>, log desligado), ninguém é avisado.
    /// </summary>
    [Fact]
    public void SEC_R127_01_a_new_counter_hidden_by_a_closing_table_is_not_paged()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(cvat: 1, suspended: 1)));
        Assert.Equal(0, m.Round(Counters(cvat: 1, suspended: 1)));
        var third = m.Round(Counters(cvat: 0, suspended: 1, replays: 1));
        Assert.Equal(0, third); // SEC-R127-01: cashOutReplays 0 → 1 sem alerta (inverter: 1)
    }

    /// <summary>
    /// <b>SEC-R127-01, caso 3: reinício.</b> Uma mesa suspensa pelo gatilho 2 (<c>ledgerViolations=1</c>,
    /// <c>suspendedTables=1</c>), já alertada. A api reinicia (deploy: contadores voltam a 0) e, antes da rodada seguinte,
    /// outra mesa é suspensa pelo gatilho 3 (<c>cashOutRefusals=1</c>, <c>suspendedTables=1</c>): a soma volta a 2, igual à
    /// base, e o script não vê o incidente novo. Sem o log, nada sai. Comparar contador a contador já pegaria
    /// (<c>cashOutRefusals</c> 0 → 1); a rota também não diz quando o processo subiu.
    /// </summary>
    [Fact]
    public void SEC_R127_01_a_restart_followed_by_a_new_suspension_is_not_paged_from_the_counters()
    {
        using var m = new Monitor();
        Assert.Equal(1, m.Round(Counters(ledger: 1, suspended: 1)));
        Assert.Equal(0, m.Round(Counters(ledger: 1, suspended: 1)));
        var after = m.Round(Counters(refusals: 1, suspended: 1)); // reinício + gatilho 3 entre duas rodadas
        Assert.Equal(0, after); // SEC-R127-01: incidente novo depois do reinício sem alerta pelos contadores (inverter: 1)
    }

    /// <summary>
    /// <b>SEC-R127-02 (Info).</b> O <c>ALERT_WEBHOOK_URL</c> (segredo: quem tem a URL de um tópico ntfy/Telegram/Slack
    /// posta alertas falsos ou, no ntfy, lê os verdadeiros) vai na <b>linha de comando</b> do <c>curl</c>, visível em
    /// <c>ps</c>/<c>/proc/*/cmdline</c> para qualquer usuário do host durante a chamada; a VPS é compartilhada com outros
    /// projetos (D-033). Correção: passar a URL por arquivo de config do curl lido do stdin (<c>curl -K -</c>).
    /// </summary>
    [Fact]
    public void SEC_R127_02_webhook_url_is_on_the_curl_command_line()
    {
        using var m = new Monitor(webhook: "https://ntfy.invalid/topico-secreto-abc123");
        Assert.Equal(1, m.Round(Counters(), log: "crit: Limiar.Server.Tables.IntegrityLog[4402]"));
        Assert.Contains("topico-secreto-abc123", m.CurlArgs, StringComparison.Ordinal); // SEC-R127-02 (inverter: DoesNotContain)
    }

    // ------------------------------------------------------------------ apoio

    private static string Counters(long cvat = 0, long suspended = 0, long replays = 0, long refusals = 0, long ledger = 0) =>
        $"{{\"conservationViolationsActiveTables\":{cvat},\"ledgerViolations\":{ledger},\"cashOutRefusals\":{refusals}," +
        $"\"suspendedTables\":{suspended},\"cashOutReplays\":{replays},\"uncertainRebuys\":0,\"uncertainBuyIns\":0," +
        "\"quarantinedSeats\":0,\"retainedSeats\":0,\"draining\":false}";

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

    private static (int Code, string Output) Run(string file, string arg, IReadOnlyDictionary<string, string> env)
    {
        var psi = new ProcessStartInfo(file, [arg]) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60_000), "o script não terminou em 60 s");
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>Um host falso: diretório de estado do monitor, <c>compose</c> e <c>curl</c> falsos; cada rodada é uma execução do cron.</summary>
    private sealed class Monitor : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("limiar-monitor-").FullName;
        private readonly Dictionary<string, string> _env;

        public Monitor(string webhook = "http://hook.invalid/x")
        {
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
                while [[ $# -gt 0 ]]; do [[ $1 == --data-binary ]] && printf '%s\n' "$2" >> "$FAKE_SENT"; shift; done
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
            _env = new Dictionary<string, string>
            {
                ["COMPOSE_CMD"] = P("compose"), ["CURL_CMD"] = P("curl"),
                ["FAKE_LOGS"] = P("logs"), ["FAKE_COUNTERS"] = P("counters"), ["FAKE_SENT"] = P("sent"), ["FAKE_ARGS"] = P("args"),
                ["ALERT_STATE_DIR"] = P("state"), ["ALERT_LOG"] = P("alerts"), ["ALERT_WEBHOOK_URL"] = webhook,
                ["ALERT_NAME"] = "teste", ["ALERT_HEARTBEAT_URL"] = "",
            };
        }

        public string Sent => File.ReadAllText(P("sent"));
        public string CurlArgs => File.ReadAllText(P("args"));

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
