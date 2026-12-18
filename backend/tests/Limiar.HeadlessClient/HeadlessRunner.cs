using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Limiar.Bots;
using Limiar.Contracts;
using Limiar.Engine.Testing;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.HeadlessClient;

/// <summary>Como obter o JWT de um usuário (03 §3.1: <c>?access_token=…</c>).</summary>
public abstract class TokenSource
{
    public abstract Task<string> GetAsync(string userId);

    /// <summary>
    /// Assina o JWT HS256 localmente com a chave do servidor (<c>Jwt__Key</c>), nas mesmas claims do
    /// <c>DevTokenIssuer</c>. É o caminho em Staging, onde <c>/dev/token</c> não existe.
    /// </summary>
    public static TokenSource Signed(string key, string issuer = "limiar", string audience = "limiar-app", int minutes = 90) =>
        new SignedTokenSource(key, issuer, audience, minutes);

    /// <summary><c>POST /dev/token</c> (só em Development).</summary>
    public static TokenSource DevEndpoint(Uri baseAddress) => new DevTokenSource(baseAddress);

    private sealed class SignedTokenSource(string key, string issuer, string audience, int minutes) : TokenSource
    {
        public override Task<string> GetAsync(string userId)
        {
            var now = DateTimeOffset.UtcNow;
            string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string Json(object o) => B64(JsonSerializer.SerializeToUtf8Bytes(o));
            var header = Json(new Dictionary<string, object> { ["alg"] = "HS256", ["typ"] = "JWT" });
            var payload = Json(new Dictionary<string, object>
            {
                ["sub"] = userId,
                ["name"] = $"hc-{userId[^Math.Min(6, userId.Length)..]}",
                ["jti"] = Guid.NewGuid().ToString("N"),
                ["iss"] = issuer,
                ["aud"] = audience,
                ["nbf"] = now.ToUnixTimeSeconds() - 5,
                ["exp"] = now.AddMinutes(minutes).ToUnixTimeSeconds(),
            });
            var signature = B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes($"{header}.{payload}")));
            return Task.FromResult($"{header}.{payload}.{signature}");
        }
    }

    private sealed class DevTokenSource(Uri baseAddress) : TokenSource
    {
        private readonly HttpClient _http = new() { BaseAddress = baseAddress };

        public override async Task<string> GetAsync(string userId)
        {
            var response = await _http.PostAsJsonAsync("/dev/token", new { userId });
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("accessToken").GetString()!;
        }
    }
}

/// <summary>Opções de uma execução do <see cref="HeadlessRunner"/>.</summary>
public sealed record RunOptions
{
    public Uri Url { get; init; } = new("http://localhost:5000");
    public int Clients { get; init; } = 50;

    /// <summary>Mãos distintas terminadas (somando as mesas) para encerrar com sucesso.</summary>
    public int Hands { get; init; } = 500;
    public ulong Seed { get; init; } = 42;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan StartStagger { get; init; } = TimeSpan.FromMilliseconds(20);
    public HeadlessOptions Player { get; init; } = new();

    /// <summary>Derruba a conexão de um cliente sorteado a cada N segundos (0 = nunca): exercita reconexão e <c>Resync</c>.</summary>
    public int ChaosEverySeconds { get; init; }
    public string? BotsPath { get; init; }
    public string? Out { get; init; }
    public bool Quiet { get; init; }

    /// <summary>
    /// Modo de duração (M4-T14): joga até este tempo passar, em vez de parar na meta de <see cref="Hands"/>, e não conta
    /// a meta como problema. Nulo = modo de meta de mãos (M2-T10).
    /// </summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Id do usuário do cliente <c>i</c> (o <c>sub</c> do JWT). Nulo = <c>hc-{run}-{i}</c>. Com PostgreSQL, o id é o uuid de um usuário com carteira.</summary>
    public Func<int, string>? UserIdFor { get; init; }

    /// <summary>Chamado a cada ~250 ms durante o jogo, com o tempo decorrido (amostragem externa, M4-T14).</summary>
    public Func<TimeSpan, Task>? OnTick { get; init; }
}

/// <summary>Resultado de uma execução.</summary>
public sealed record RunResult(bool Ok, string Json, IReadOnlyList<string> Problems);

/// <summary>
/// Orquestra N <see cref="HeadlessPlayer"/> contra um servidor: conecta, entra no matchmaking, joga até somar
/// <see cref="RunOptions.Hands"/> mãos terminadas (ou estourar o tempo) e devolve um relatório. Sucesso = meta de
/// mãos atingida, 0 erros de comando, 0 <c>BOT_FALLBACK</c>, 0 dessincronizações e nenhuma queda de conexão fora das
/// que o próprio caos provocou.
/// </summary>
public static class HeadlessRunner
{
    public static async Task<RunResult> RunAsync(
        RunOptions o, Func<string, Task<HubConnection>> connect, BotParameters parameters, CancellationToken ct = default)
    {
        var policy = new BotPolicy(parameters);
        var stats = new HeadlessStats();
        var runId = Guid.NewGuid().ToString("N")[..8];
        var players = new List<HeadlessPlayer>();
        for (var i = 0; i < o.Clients; i++)
        {
            var userId = o.UserIdFor?.Invoke(i) ?? $"hc-{runId}-{i:D3}";
            var seed = (int)(o.Seed + (ulong)i);
            var profile = BotProfilePicker.Pick(new SeededRandomSource(o.Seed * 31 + (ulong)i), parameters.ProfileWeights);
            var secret = SHA256.HashData(Encoding.UTF8.GetBytes($"headless:{o.Seed}:{i}"));
            players.Add(new HeadlessPlayer(userId, () => connect(userId), policy, profile, secret, o.Player, stats, seed));
        }

        var clock = Stopwatch.StartNew();
        var problems = new List<string>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(o.Timeout);
        var chaos = 0;
        try
        {
            foreach (var p in players)
            {
                await p.StartAsync();
                await p.JoinAsync();
                if (o.StartStagger > TimeSpan.Zero) await Task.Delay(o.StartStagger, cts.Token);
            }
            Log(o, $"{players.Count} clientes conectados e na fila ({clock.Elapsed.TotalSeconds:F1}s)");

            var chaosRng = new Random((int)o.Seed);
            var nextChaos = o.ChaosEverySeconds > 0 ? TimeSpan.FromSeconds(o.ChaosEverySeconds) : TimeSpan.MaxValue;
            var lastLog = TimeSpan.Zero;
            while ((o.Duration is { } d ? clock.Elapsed < d : stats.HandsCompleted < o.Hands) && !cts.IsCancellationRequested)
            {
                await Task.Delay(250, cts.Token).ContinueWith(_ => { });
                if (o.OnTick is { } tick) await tick(clock.Elapsed);
                if (players.All(p => p.Broke || p.SessionReplaced))
                {
                    problems.Add("todos os clientes ficaram sem saldo ou sem sessão antes da meta");
                    break;
                }
                if (clock.Elapsed >= nextChaos)
                {
                    var victim = players[chaosRng.Next(players.Count)];
                    if (victim.Seated)
                    {
                        chaos++;
                        await victim.DropConnectionAsync();
                    }
                    nextChaos = clock.Elapsed + TimeSpan.FromSeconds(o.ChaosEverySeconds);
                }
                if (clock.Elapsed - lastLog >= TimeSpan.FromSeconds(10))
                {
                    lastLog = clock.Elapsed;
                    Log(o, $"[{clock.Elapsed.TotalSeconds:F0}s] mãos={stats.HandsCompleted}/{o.Hands} sentados={players.Count(p => p.Seated)} " +
                           $"mesas={stats.HandsByTable.Count} erros={players.Sum(p => p.Errors.Count)} resyncs={players.Sum(p => p.Resyncs)} reconexões={players.Sum(p => p.Reconnects)}");
                }
            }
        }
        catch (Exception e)
        {
            problems.Add($"execução interrompida: {e.GetType().Name}: {e.Message}");
        }

        var elapsed = clock.Elapsed;
        var reached = o.Duration is { } dur ? elapsed >= dur : stats.HandsCompleted >= o.Hands;
        if (!reached)
            problems.Add(o.Duration is { } want
                ? $"duração não atingida: {elapsed.TotalSeconds:F0}s de {want.TotalSeconds:F0}s ({stats.HandsCompleted} mãos)"
                : $"meta não atingida: {stats.HandsCompleted}/{o.Hands} mãos em {elapsed.TotalSeconds:F0}s");

        foreach (var p in players) p.BeginStop();
        await Task.WhenAll(players.Select(async p =>
        {
            try { await p.StopAsync(); }
            catch (Exception) { /* já caiu */ }
        }));

        foreach (var p in players)
        {
            foreach (var e in p.Errors) problems.Add($"{p.UserId}: erro: {e}");
            foreach (var f in p.Fallbacks) problems.Add($"{p.UserId}: BOT_FALLBACK: {f}");
            foreach (var d in p.Desyncs) problems.Add($"{p.UserId}: dessincronizou: {d}");
        }
        var unexpected = players.Sum(p => p.UnexpectedDisconnects);
        if (unexpected > 0) problems.Add($"{unexpected} queda(s) de conexão não provocada(s)");

        var json = BuildReport(o, players, stats, elapsed, chaos, problems);
        if (o.Out is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(path, json);
        }
        await Task.WhenAll(players.Select(p => p.DisposeAsync().AsTask()));
        return new RunResult(problems.Count == 0, json, problems);
    }

    /// <summary>Conexão real com <c>?access_token=…&amp;pv=1</c> (03 §3.1), só WebSocket, JSON do contrato.</summary>
    public static Func<string, Task<HubConnection>> UrlConnector(Uri baseAddress, TokenSource tokens) => async userId =>
    {
        var token = await tokens.GetAsync(userId);
        var url = new Uri(baseAddress, $"{HubNames.Path}?access_token={Uri.EscapeDataString(token)}&pv={ProtocolInfo.ProtocolVersion}");
        return new HubConnectionBuilder()
            .WithUrl(url, c =>
            {
                c.Transports = HttpTransportType.WebSockets;
                c.SkipNegotiation = true;
            })
            .AddJsonProtocol(c => c.PayloadSerializerOptions = ContractJson.Options)
            .Build();
    };

    private static void Log(RunOptions o, string message)
    {
        if (!o.Quiet) Console.WriteLine($"[headless] {message}");
    }

    private static string BuildReport(
        RunOptions o, List<HeadlessPlayer> players, HeadlessStats stats, TimeSpan elapsed, int chaos, List<string> problems)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", problems.Count == 0);
            w.WriteString("url", o.Url.ToString());
            w.WriteNumber("clients", players.Count);
            w.WriteNumber("targetHands", o.Hands);
            w.WriteNumber("handsCompleted", stats.HandsCompleted);
            w.WriteNumber("tables", stats.HandsByTable.Count);
            w.WriteNumber("durationSeconds", Math.Round(elapsed.TotalSeconds, 1));
            w.WriteNumber("seed", o.Seed);
            w.WriteNumber("verifyEvery", o.Player.VerifyEvery);
            w.WriteNumber("chaosDrops", chaos);

            w.WriteStartObject("totals");
            w.WriteNumber("decisions", players.Sum(p => p.Decisions));
            w.WriteNumber("eventsReceived", players.Sum(p => p.Received));
            w.WriteNumber("resyncs", players.Sum(p => p.Resyncs));
            w.WriteNumber("reconnects", players.Sum(p => p.Reconnects));
            w.WriteNumber("unexpectedDisconnects", players.Sum(p => p.UnexpectedDisconnects));
            w.WriteNumber("rebuys", players.Sum(p => p.Rebuys));
            w.WriteNumber("rejoins", players.Sum(p => p.Rejoins));
            w.WriteNumber("lateSkips", players.Sum(p => p.LateSkips));
            w.WriteNumber("botFallbacks", players.Sum(p => p.Fallbacks.Count));
            w.WriteNumber("snapshotChecks", players.Sum(p => p.VerifyChecks));
            w.WriteNumber("snapshotChecksSkipped", players.Sum(p => p.VerifySkips));
            w.WriteNumber("desyncs", players.Sum(p => p.Desyncs.Count));
            w.WriteNumber("errors", players.Sum(p => p.Errors.Count));
            w.WriteEndObject();

            w.WriteStartObject("rejectedByCode");
            foreach (var (code, n) in players.SelectMany(p => p.RejectedByCode).GroupBy(kv => kv.Key).Select(g => (g.Key, g.Sum(kv => kv.Value))).OrderBy(x => x.Key, StringComparer.Ordinal))
                w.WriteNumber(code, n);
            w.WriteEndObject();

            w.WriteStartObject("handsByTable");
            foreach (var (table, n) in stats.HandsByTable.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                w.WriteNumber(table, n);
            w.WriteEndObject();

            w.WriteStartObject("byProfile");
            foreach (var g in players.GroupBy(p => p.Profile).OrderBy(g => g.Key))
            {
                w.WriteStartObject(g.Key.ToString());
                w.WriteNumber("clients", g.Count());
                w.WriteNumber("decisions", g.Sum(p => p.Decisions));
                w.WriteNumber("handsSeen", g.Sum(p => p.HandsSeen));
                w.WriteEndObject();
            }
            w.WriteEndObject();

            w.WriteStartArray("problems");
            foreach (var p in problems.Take(50)) w.WriteStringValue(p);
            w.WriteEndArray();
            w.WriteNumber("problemCount", problems.Count);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
