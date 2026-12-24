using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #151 (alerta da INV-02 pendente e com a api fora),
/// <c>docs/reviews/m4-150-151-security-review.md</c> (D-117). Roda o <c>integrity-watch.sh</c> de verdade, com
/// <c>docker compose</c> falso. Os <c>SEC_R151_*</c> provaram os achados como estavam; a correção (P-288, P-289) <b>inverteu</b>
/// as asserções. Os <c>Property_*</c> são o que o #151 tem de manter.
/// </summary>
public sealed class Review151SecurityTests(ITestOutputHelper output)
{
    private const string Violation = "crit: Limiar.Tables[4402]";

    /// <summary>
    /// <b>SEC-R151-01 (Baixo), corrigido (P-288).</b> Com a api <b>pendurada</b> (aceita a conexão e não responde), a leitura
    /// dos contadores tem prazo de até 10 s: a rodada termina sozinha com 1 e o canal recebe o <c>4402</c> já lido no log.
    /// </summary>
    [Fact]
    public void SEC_R151_01_a_hung_api_does_not_hold_an_alert_already_read_from_the_log()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        m.Flag("hang", true);
        m.Log = Violation;

        var clock = Stopwatch.StartNew();
        Assert.Equal(1, m.Round()); // a api continua pendurada
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"a rodada levou {clock.Elapsed}");
        Assert.True(File.Exists(m.PathOf("hanging")), "a rodada não chegou aos contadores");
        Assert.Contains("4402×1", m.Sent, StringComparison.Ordinal);
        Assert.Contains("contadores não lidos", m.Sent, StringComparison.Ordinal);
        Assert.Contains("sem resposta no prazo", m.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>SEC-R151-02 (Baixo), corrigido (P-288).</b> Com o <c>curl</c> de verdade, só <c>2xx</c> é entrega: o <c>302</c> do
    /// webhook fica pendente, como o <c>500</c>, até o canal aceitar.
    /// </summary>
    [Fact]
    public void SEC_R151_02_a_redirect_from_the_channel_does_not_count_as_delivered()
    {
        using var hook = new Hook();
        using var m = new Monitor { ApiUrl = hook.Url, RealCurl = true };
        Assert.Equal(0, m.Round());

        hook.Status = 500; // controle: recusa de verdade fica pendente
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        Assert.True(File.Exists(m.PathOf("state/pending")));

        hook.Status = 302;
        m.Log = "";
        Assert.Equal(1, m.Round());
        Assert.Equal(2, hook.Requests);
        Assert.True(File.Exists(m.PathOf("state/pending"))); // continua na fila
        Assert.Contains("HTTP 302", m.Output, StringComparison.Ordinal);

        hook.Status = 200;
        hook.Body = "{\"ok\":false}"; // o Telegram recusa: 200 sem "ok":true não é entrega (M4-T36)
        Assert.Equal(1, m.Round());
        Assert.Equal(3, hook.Requests);
        Assert.True(File.Exists(m.PathOf("state/pending")));

        hook.Body = Hook.Accepted;
        Assert.Equal(1, m.Round());
        Assert.Equal(4, hook.Requests);
        Assert.False(File.Exists(m.PathOf("state/pending")));
        Assert.Equal(0, m.Round());
        Assert.Equal(4, hook.Requests);
    }

    /// <summary>
    /// <b>SEC-R151-03 (Info), corrigido (P-289).</b> Com o disco cheio, a escrita do pendente é conferida: a falha aparece, o
    /// estado não avança e a rodada seguinte acha a violação de novo, com o <c>EventId</c>.
    /// </summary>
    [Fact]
    public void SEC_R151_03_a_failed_write_of_the_pending_alert_does_not_advance_the_state()
    {
        if (!File.Exists("/dev/full")) return; // só Linux (o CI e a VPS)
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        File.WriteAllText(m.PathOf("state/last_run"), "2026-01-01T00:00:00Z\n");
        File.CreateSymbolicLink(m.PathOf("state/pending.tmp"), "/dev/full"); // toda escrita dá ENOSPC
        m.Flag("hookfails", true);
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        Assert.Contains("não gravou", m.Output, StringComparison.Ordinal);
        Assert.Equal("2026-01-01T00:00:00Z", File.ReadAllText(m.PathOf("state/last_run")).Trim());
        Assert.False(File.Exists(m.PathOf("state/pending")));

        File.Delete(m.PathOf("state/pending.tmp")); // o disco volta; o log da api ainda tem a linha
        m.Flag("hookfails", false);
        Assert.Equal(1, m.Round());
        output.WriteLine(m.Sent);
        Assert.Contains("4402×1", m.Sent, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>SEC-R151-04 (Info), corrigido (P-289).</b> Uma rodada sem o Telegram configurado registra o pendente uma vez e o
    /// <b>mantém</b>: quando o canal volta, o alerta é enviado.
    /// </summary>
    [Fact]
    public void SEC_R151_04_rounds_without_the_channel_keep_the_pending_alert()
    {
        using var m = new Monitor();
        Assert.Equal(0, m.Round());
        m.Flag("hookfails", true);
        m.Log = Violation;
        Assert.Equal(1, m.Round());

        m.Log = "";
        m.Configured = false;
        var before = File.ReadAllLines(m.PathOf("alerts")).Length;
        Assert.Equal(1, m.Round());
        Assert.Equal(1, m.Round());
        Assert.Equal(before + 1, File.ReadAllLines(m.PathOf("alerts")).Length); // registrado uma vez
        Assert.True(File.Exists(m.PathOf("state/pending")));

        m.Configured = true;
        m.Flag("hookfails", false);
        Assert.Equal(1, m.Round());
        Assert.Contains("4402×1", m.Sent, StringComparison.Ordinal);
        Assert.Equal(0, m.Round());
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
    /// A URL do Telegram (com o token), o chat id e a URL do heartbeat são segredo: nem eles nem o host aparecem na saída do cron, no log de alertas ou no
    /// estado, mesmo com o <c>curl</c> de verdade falhando e citando o host no erro.
    /// </summary>
    [Fact]
    public void Property_a_failing_channel_never_writes_its_url_or_host_anywhere()
    {
        using var m = new Monitor
        {
            ApiUrl = "http://segredo-canal.invalid", Token = "123456789:segredo_token-abc", RealCurl = true,
        };
        m.Heartbeat = "http://segredo-ping.invalid/token-abc";
        Assert.Equal(0, m.Round());
        var seen = m.Output;
        m.Log = Violation;
        Assert.Equal(1, m.Round());
        seen += m.Output + File.ReadAllText(m.PathOf("alerts"));
        foreach (var f in Directory.GetFiles(m.PathOf("state"))) seen += File.ReadAllText(f);
        Assert.Contains("o Telegram não aceitou o alerta", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("segredo", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("token-abc", seen, StringComparison.Ordinal);
        Assert.DoesNotContain(Monitor.ChatId, seen, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Telegram falso local mínimo: responde <see cref="Status"/> e <see cref="Body"/>, com <c>Location</c>.</summary>
    private sealed class Hook : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _requests;

        public Hook()
        {
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        public const string Accepted = "{\"ok\":true}";
        public volatile int Status = 200;
        public volatile string Body = Accepted;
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
                        $"HTTP/1.1 {Status} X\r\nLocation: http://127.0.0.1:1/novo\r\nContent-Length: {Body.Length}\r\nConnection: close\r\n\r\n{Body}"));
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
                [[ " $* " == *" --data-urlencode "* ]] && printf '{"ok":true}\n'
                while [[ $# -gt 0 ]]; do [[ $1 == --data-urlencode ]] && printf '%s\n' "${2#text=}" >> "$FAKE/sent"; shift; done
                printf 200
                exit 0
                """);
            File.WriteAllText(PathOf("counters"),
                "{\"ledgerViolations\":0,\"cashOutRefusals\":0,\"suspendedTables\":0,\"cashOutReplays\":0,\"conservationViolations\":0,\"bootedAtMs\":1000}");
            File.WriteAllText(PathOf("sent"), "");
            Log = "";
        }

        public const string ChatId = "-4242424242";
        public string ApiUrl { get; set; } = "https://hook.invalid";
        public string Token { get; set; } = "123456789:token-de-teste";
        public bool Configured { get; set; } = true;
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
            File.WriteAllText(PathOf("env"), Configured ? $"TELEGRAM_BOT_TOKEN={Token}\nTELEGRAM_CHAT_ID={ChatId}\n" : "");
            var psi = new ProcessStartInfo("bash", [ScriptPath]) { RedirectStandardOutput = capture, RedirectStandardError = capture };
            foreach (var (k, v) in new Dictionary<string, string>
                     {
                         ["FAKE"] = _dir, ["COMPOSE_CMD"] = PathOf("compose"), ["CURL_CMD"] = RealCurl ? "curl" : PathOf("curl"),
                         ["ALERT_STATE_DIR"] = PathOf("state"), ["ALERT_LOG"] = PathOf("alerts"), ["ALERT_NAME"] = "teste",
                         ["INTEGRITY_ENV_FILE"] = PathOf("env"), ["TELEGRAM_API_URL"] = ApiUrl, ["ALERT_HEARTBEAT_URL"] = Heartbeat, ["no_proxy"] = "*", ["NO_PROXY"] = "*",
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
