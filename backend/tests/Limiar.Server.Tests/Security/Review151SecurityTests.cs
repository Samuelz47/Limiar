using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #151 (alerta da INV-02 pendente e com a api fora),
/// <c>docs/reviews/m4-150-151-security-review.md</c> (D-117). Roda o <c>integrity-watch.sh</c> de verdade, com
/// <c>docker compose</c> falso. Os <c>SEC_R151_*</c> <b>documentam o comportamento atual</b> e devem ser <b>invertidos</b> pela
/// correção; os <c>Property_*</c> são o que o #151 tem de manter.
/// </summary>
public sealed class Review151SecurityTests(ITestOutputHelper output)
{
    private const string Violation = "crit: Limiar.Tables[4402]";

    /// <summary>
    /// <b>SEC-R151-01 (Baixo).</b> Com a api <b>pendurada</b> (aceita a conexão e não responde), a leitura dos contadores não
    /// tem prazo: a violação que a rodada <b>já leu no log</b> não sai enquanto o <c>wget</c> espera (o padrão do BusyBox é
    /// 15 min), e as rodadas seguintes saem 0 ("outra rodada em andamento"). Na correção (prazo de até 10 s), a 1ª
    /// rodada termina sozinha com 1 e o canal recebe o <c>4402</c>.
    /// </summary>
    [Fact]
    public void SEC_R151_01_a_hung_api_holds_an_alert_already_read_from_the_log()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        m.Flag("hang", true);
        m.Log = Violation;

        using var stuck = m.Start();
        Assert.True(SpinWait.SpinUntil(() => File.Exists(m.PathOf("hanging")), 20_000), "a rodada não chegou aos contadores");
        Assert.Equal(0, m.Round()); // SEC-R151-01: a rodada do cron seguinte diz que está tudo bem
        Assert.Contains("outra rodada em andamento", m.Output, StringComparison.Ordinal);
        Assert.False(stuck.WaitForExit(13_000)); // SEC-R151-01: sem prazo próprio
        Assert.Equal("", m.Sent); // SEC-R151-01: o 4402 já lido não saiu

        m.Flag("hang", false); // a api responde: só então o alerta sai
        Assert.True(stuck.WaitForExit(30_000));
        Assert.Equal(1, stuck.ExitCode);
        Assert.Contains("4402×1", m.Sent, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>SEC-R151-02 (Baixo).</b> Com o <c>curl</c> de verdade, um <c>3xx</c> do webhook (URL <c>http</c> que redireciona para
    /// <c>https</c>, endereço que mudou) conta como entregue: <c>-f</c> só recusa a partir de 400 e ninguém segue o
    /// redirecionamento. O alerta sai da fila e o silêncio volta. Na correção só <c>2xx</c> é entrega: o <c>302</c> fica
    /// pendente, como o <c>500</c>.
    /// </summary>
    [Fact]
    public void SEC_R151_02_a_redirect_from_the_webhook_counts_as_delivered()
    {
        using var hook = new Hook();
        using var m = new Monitor { Webhook = hook.Url, RealCurl = true };
        Assert.Equal(0, m.Round());

        hook.Status = 500; // controle: recusa de verdade fica pendente
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        Assert.True(File.Exists(m.PathOf("state/pending")));

        hook.Status = 302;
        m.Log = "";
        Assert.Equal(1, m.Round());
        Assert.Equal(2, hook.Requests);
        Assert.False(File.Exists(m.PathOf("state/pending"))); // SEC-R151-02: saiu da fila sem chegar a ninguém
        Assert.Equal(0, m.Round()); // SEC-R151-02: e o silêncio volta
        Assert.Equal(2, hook.Requests);
    }

    /// <summary>
    /// <b>SEC-R151-03 (Info).</b> Com o disco cheio, o pendente é "gravado" vazio: o erro de escrita não é conferido (o bloco
    /// termina em <c>true</c>) e o estado avança, ao contrário do que diz o <c>03</c> §7. O aviso ainda sai depois, sem o
    /// <c>EventId</c>. Na correção o estado não avança e a rodada seguinte acha a violação de novo.
    /// </summary>
    [Fact]
    public void SEC_R151_03_a_failed_write_of_the_pending_alert_still_advances_the_state()
    {
        if (!File.Exists("/dev/full")) return; // só Linux (o CI e a VPS)
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        File.WriteAllText(m.PathOf("state/last_run"), "2026-01-01T00:00:00Z\n");
        File.CreateSymbolicLink(m.PathOf("state/pending.tmp"), "/dev/full"); // toda escrita dá ENOSPC
        m.Flag("hookfails", true);
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        Assert.DoesNotContain("não gravou", m.Output, StringComparison.Ordinal); // SEC-R151-03: a falha passa calada
        Assert.NotEqual("2026-01-01T00:00:00Z", File.ReadAllText(m.PathOf("state/last_run")).Trim()); // SEC-R151-03

        m.Flag("hookfails", false);
        m.Log = "";
        Assert.Equal(1, m.Round());
        output.WriteLine(m.Sent);
        Assert.Contains("pendente ilegível", m.Sent, StringComparison.Ordinal); // o aviso não se perde…
        Assert.DoesNotContain("4402", m.Sent, StringComparison.Ordinal); // SEC-R151-03: …mas o que era, sim
    }

    /// <summary>
    /// <b>SEC-R151-04 (Info).</b> Uma única rodada sem <c>ALERT_WEBHOOK_URL</c> (o operador tira a URL ruim antes de pôr a
    /// certa) descarta o pendente: quando o canal volta, nada é enviado. Na correção o pendente espera o canal.
    /// </summary>
    [Fact]
    public void SEC_R151_04_one_round_without_the_webhook_drops_the_pending_alert()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        m.Flag("hookfails", true);
        m.Log = Violation;
        Assert.Equal(1, m.Round());

        m.Log = "";
        var url = m.Webhook;
        m.Webhook = "";
        Assert.Equal(1, m.Round());
        m.Webhook = url;
        m.Flag("hookfails", false);
        Assert.Equal(0, m.Round()); // SEC-R151-04: canal de volta, silêncio
        Assert.Equal("", m.Sent);
    }

    /// <summary>
    /// A nota "contadores não lidos" vai junto do alerta que ficou pendente, mesmo entregue depois de a api voltar: sem ela, o
    /// operador leria a falta de contadores como "nenhum subiu".
    /// </summary>
    [Fact]
    public void Property_the_unread_counters_note_survives_in_the_pending_alert()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        m.Flag("apidown", true);
        m.Flag("hookfails", true);
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        Assert.Equal("", m.Sent);

        m.Flag("apidown", false);
        m.Flag("hookfails", false);
        m.Log = "";
        Assert.Equal(1, m.Round());
        Assert.Contains("4402×1", m.Sent, StringComparison.Ordinal);
        Assert.Contains("contadores não lidos", m.Sent, StringComparison.Ordinal);
    }

    /// <summary>
    /// A URL do webhook e a do heartbeat são segredo: nem elas nem o host aparecem na saída do cron, no log de alertas ou no
    /// estado, mesmo com o <c>curl</c> de verdade falhando e citando o host no erro.
    /// </summary>
    [Fact]
    public void Property_a_failing_channel_never_writes_its_url_or_host_anywhere()
    {
        using var m = new Monitor { Webhook = "http://segredo-canal.invalid/token-abc", RealCurl = true };
        m.Heartbeat = "http://segredo-ping.invalid/token-abc";
        Assert.Equal(0, m.Round());
        var seen = m.Output;
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        seen += m.Output + File.ReadAllText(m.PathOf("alerts"));
        foreach (var f in Directory.GetFiles(m.PathOf("state"))) seen += File.ReadAllText(f);
        Assert.Contains("o webhook recusou o alerta", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("segredo", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("token-abc", seen, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Webhook HTTP local mínimo: responde sempre <see cref="Status"/>, com <c>Location</c>.</summary>
    private sealed class Hook : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _requests;

        public Hook()
        {
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        public volatile int Status = 200;
        public int Requests => Volatile.Read(ref _requests);
        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/x";

        private async Task LoopAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var length = 0;
                    while (await reader.ReadLineAsync() is { Length: > 0 } line)
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line[15..].Trim());
                    // O corpo é UTF-8 e o tamanho vem em bytes: lê até ter todos.
                    var body = new char[1];
                    for (var bytes = 0; bytes < length && await reader.ReadAsync(body) > 0;)
                        bytes += System.Text.Encoding.UTF8.GetByteCount(body);
                    Interlocked.Increment(ref _requests);
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {Status} X\r\nLocation: http://127.0.0.1:1/novo\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException or OperationCanceledException) { }
        }

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>O <c>integrity-watch.sh</c> com <c>docker compose</c> falso e, salvo <see cref="RealCurl"/>, <c>curl</c> falso.</summary>
    private sealed class Monitor : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("limiar-monitor151-").FullName;

        public Monitor()
        {
            Script("compose", """
                case "$1" in
                  logs) cat "$FAKE/logs" ;;
                  exec) [[ -f $FAKE/apidown ]] && exit 1
                        while [[ -f $FAKE/hang ]]; do : > "$FAKE/hanging"; sleep 0.2; done
                        cat "$FAKE/counters" ;;
                esac
                """);
            Script("curl", """
                url=$(cat)
                [[ $url == *hook.invalid* && -f $FAKE/hookfails ]] && exit 22
                while [[ $# -gt 0 ]]; do [[ $1 == --data-binary ]] && printf '%s\n' "$2" >> "$FAKE/sent"; shift; done
                exit 0
                """);
            File.WriteAllText(PathOf("counters"),
                "{\"ledgerViolations\":0,\"cashOutRefusals\":0,\"suspendedTables\":0,\"cashOutReplays\":0,\"conservationViolations\":0,\"bootedAtMs\":1000}");
            File.WriteAllText(PathOf("sent"), "");
            Log = "";
        }

        public string Webhook { get; set; } = "https://hook.invalid/x";
        public string Heartbeat { get; set; } = "";
        public bool RealCurl { get; init; }
        public string Log { set => File.WriteAllText(PathOf("logs"), value); }
        public string Sent => File.ReadAllText(PathOf("sent"));
        /// <summary>stdout e stderr da última <see cref="Round"/>, o que o cron gravaria no log dele.</summary>
        public string Output { get; private set; } = "";

        public string PathOf(string name) => Path.Combine(_dir, name);

        public void Flag(string name, bool on)
        {
            if (on) File.WriteAllText(PathOf(name), "");
            else File.Delete(PathOf(name));
        }

        public Process Start(bool capture = false)
        {
            var psi = new ProcessStartInfo("bash", [ScriptPath]) { RedirectStandardOutput = capture, RedirectStandardError = capture };
            foreach (var (k, v) in new Dictionary<string, string>
                     {
                         ["FAKE"] = _dir, ["COMPOSE_CMD"] = PathOf("compose"), ["CURL_CMD"] = RealCurl ? "curl" : PathOf("curl"),
                         ["ALERT_STATE_DIR"] = PathOf("state"), ["ALERT_LOG"] = PathOf("alerts"), ["ALERT_NAME"] = "teste",
                         ["ALERT_WEBHOOK_URL"] = Webhook, ["ALERT_HEARTBEAT_URL"] = Heartbeat, ["no_proxy"] = "*", ["NO_PROXY"] = "*",
                     })
                psi.Environment[k] = v;
            return Process.Start(psi)!;
        }

        public int Round()
        {
            using var p = Start(capture: true);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(60_000), "o script não terminou em 60 s");
            Output = stdout.Result + stderr.Result;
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

        private void Script(string name, string body)
        {
            File.WriteAllText(PathOf(name), "#!/usr/bin/env bash\n" + body.Replace("\r", "", StringComparison.Ordinal) + "\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(PathOf(name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            Flag("hang", false);
            try { Directory.Delete(_dir, recursive: true); }
            catch (IOException) { }
        }
    }
}
