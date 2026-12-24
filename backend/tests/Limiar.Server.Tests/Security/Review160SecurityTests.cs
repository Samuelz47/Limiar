using System.Diagnostics;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #160 (P-288 e P-289, monitor da INV-02), <c>docs/reviews/m4-159-160-security-review.md</c> (D-124).
/// Roda o <c>integrity-watch.sh</c> de verdade, com <c>docker compose</c> e <c>curl</c> falsos.
/// </summary>
public sealed class Review160SecurityTests
{
    /// <summary>
    /// <b>SEC-R160-01 (Baixo), corrigido na P-317.</b> Leitura do log que falha (ou passa do prazo) não esconde mais a
    /// violação que os contadores mostram: o canal recebe <c>suspendedTables=1 (+1)</c>, a rodada sai 2 e, quando o log
    /// volta a ser lido, o que estava nele também é avisado (a janela não andou).
    /// </summary>
    [Fact]
    public void SEC_R160_01_a_failed_log_read_does_not_hide_a_violation_the_counters_show()
    {
        Assert.False(OperatingSystem.IsWindows(), "o monitor roda no host Linux da VPS (bash, flock)");
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("limiar-monitor160-").FullName;
        try
        {
            string P(string name) => Path.Combine(dir, name);
            void Script(string name, string body)
            {
                File.WriteAllText(P(name), "#!/usr/bin/env bash\n" + body.Replace("\r", "", StringComparison.Ordinal));
                File.SetUnixFileMode(P(name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Script("compose", """
                case "$1" in
                  logs) cat "$FAKE/logs"; [[ ! -f $FAKE/logsfail ]] ;;
                  exec) cat "$FAKE/counters" ;;
                esac
                """);
            Script("curl", """
                cat > /dev/null
                [[ " $* " == *" --data-urlencode "* ]] && printf '{"ok":true}\n'
                while [[ $# -gt 0 ]]; do [[ $1 == --data-urlencode ]] && printf '%s\n' "${2#text=}" >> "$FAKE/sent"; shift; done
                printf 200
                """);

            const string counters = "{\"ledgerViolations\":0,\"cashOutRefusals\":0,\"suspendedTables\":%,\"cashOutReplays\":0,\"conservationViolations\":0,\"bootedAtMs\":1000}";
            File.WriteAllText(P("env"), "TELEGRAM_BOT_TOKEN=123456789:token-de-teste\nTELEGRAM_CHAT_ID=-4242\n");
            File.WriteAllText(P("sent"), "");
            File.WriteAllText(P("logs"), "");
            File.WriteAllText(P("counters"), counters.Replace('%', '0'));
            Assert.Equal(0, Round(dir));

            File.WriteAllText(P("logs"), "crit: Limiar.Tables[4402]\n");
            File.WriteAllText(P("counters"), counters.Replace('%', '1'));
            File.WriteAllText(P("logsfail"), "");
            Assert.Equal(2, Round(dir)); // a rodada falhou…
            var first = File.ReadAllText(P("sent"));
            Assert.Contains("suspendedTables=1 (+1)", first, StringComparison.Ordinal); // …mas avisou pelo contador
            Assert.DoesNotContain("4402", first, StringComparison.Ordinal);

            // A janela do log não andou: a linha que ficou sem ler sai quando o log volta, sem repetir o contador.
            File.Delete(P("logsfail"));
            File.WriteAllText(P("sent"), "");
            Assert.Equal(1, Round(dir));
            var second = File.ReadAllText(P("sent"));
            Assert.Contains("4402×1", second, StringComparison.Ordinal);
            Assert.DoesNotContain("suspendedTables", second, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static int Round(string dir)
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "infra", "monitor", "integrity-watch.sh")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("raiz do repositório não encontrada");
        var psi = new ProcessStartInfo("bash", [Path.Combine(root, "infra", "monitor", "integrity-watch.sh")]);
        foreach (var (k, v) in new Dictionary<string, string>
                 {
                     ["FAKE"] = dir, ["COMPOSE_CMD"] = Path.Combine(dir, "compose"), ["CURL_CMD"] = Path.Combine(dir, "curl"),
                     ["ALERT_STATE_DIR"] = Path.Combine(dir, "state"), ["ALERT_LOG"] = Path.Combine(dir, "alerts"),
                     ["ALERT_NAME"] = "teste", ["INTEGRITY_ENV_FILE"] = Path.Combine(dir, "env"), ["TELEGRAM_API_URL"] = "https://hook.invalid", ["ALERT_HEARTBEAT_URL"] = "",
                 })
            psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        Assert.True(p.WaitForExit(60_000), "o script não terminou em 60 s");
        return p.ExitCode;
    }
}
