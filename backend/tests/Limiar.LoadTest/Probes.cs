using System.Diagnostics;
using System.Globalization;
using Limiar.HeadlessClient;

namespace Limiar.LoadTest;

/// <summary>
/// Lê o RSS (<c>VmRSS</c> de <c>/proc/&lt;pid&gt;/status</c>) da api: de um processo local (<c>--rss-pid</c>) ou do
/// processo 1 de um container (<c>--rss-docker</c>, via <c>docker exec … cat /proc/1/status</c>, que funciona no
/// container <c>read_only</c> da api). Leitura que falha (container caído no caos) vira lacuna, não erro.
/// </summary>
public sealed class RssProbe(string? dockerContainer, int? pid)
{
    public bool Enabled => dockerContainer is not null || pid is not null;

    public async Task<long?> ReadAsync(CancellationToken ct)
    {
        try
        {
            string status;
            if (pid is { } p) status = await File.ReadAllTextAsync($"/proc/{p}/status", ct);
            else if (dockerContainer is { } c) status = await RunAsync("docker", ["exec", c, "cat", "/proc/1/status"], ct);
            else return null;
            return ParseVmRss(status);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary><c>VmRSS:   123456 kB</c> → bytes.</summary>
    public static long? ParseVmRss(string status)
    {
        foreach (var line in status.Split('\n'))
        {
            if (!line.StartsWith("VmRSS:", StringComparison.Ordinal)) continue;
            var parts = line["VmRSS:".Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 1 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
                return kb * 1024;
        }
        return null;
    }

    private static async Task<string> RunAsync(string file, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"não iniciou {file}");
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException($"{file} saiu com {process.ExitCode}");
        return output;
    }
}

/// <summary>
/// Sonda HTTP de 5xx (04 B4: "0 erros 5xx"): durante a carga, faz GETs de leitura com o JWT de um usuário sorteado
/// (<c>/health</c>, <c>/api/rooms</c>, <c>/api/wallet</c>, <c>/api/me</c>) num ritmo fixo e conta as respostas por
/// classe. Só rotas sem escrita e sem rate limit por usuário (a loja e as recompensas ficam de fora: P-116/P-117).
/// Falha de conexão (api fora do ar no caos) é contada à parte, não como 5xx.
/// </summary>
public sealed class HttpProbe(Uri baseAddress, TokenSource tokens, IReadOnlyList<string> users, double requestsPerSecond, bool authenticated)
{
    private static readonly string[] AuthedPaths = ["/api/rooms", "/api/wallet", "/api/me"];

    private readonly HttpClient _http = new() { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(10) };
    private long _requests, _2xx, _4xx, _5xx, _failures;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _byStatus = new(StringComparer.Ordinal);

    public long Requests => Interlocked.Read(ref _requests);
    public long Ok => Interlocked.Read(ref _2xx);
    public long ClientErrors => Interlocked.Read(ref _4xx);
    public long ServerErrors => Interlocked.Read(ref _5xx);
    public long ConnectionFailures => Interlocked.Read(ref _failures);
    public IReadOnlyDictionary<string, long> ByStatus => _byStatus;

    public async Task RunAsync(CancellationToken ct)
    {
        if (requestsPerSecond <= 0) return;
        var rng = new Random(7);
        var period = TimeSpan.FromSeconds(1 / requestsPerSecond);
        var inflight = new List<Task>();
        while (!ct.IsCancellationRequested)
        {
            var path = !authenticated || users.Count == 0 || rng.Next(4) == 0 ? "/health" : AuthedPaths[rng.Next(AuthedPaths.Length)];
            var user = users.Count == 0 ? null : users[rng.Next(users.Count)];
            inflight.Add(OneAsync(path, user, ct));
            inflight.RemoveAll(t => t.IsCompleted);
            try { await Task.Delay(period, ct); }
            catch (OperationCanceledException) { break; }
        }
        await Task.WhenAll(inflight);
    }

    private async Task OneAsync(string path, string? user, CancellationToken ct)
    {
        Interlocked.Increment(ref _requests);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (path != "/health" && user is not null)
                request.Headers.Authorization = new("Bearer", await tokens.GetAsync(user));
            using var response = await _http.SendAsync(request, ct);
            var code = (int)response.StatusCode;
            _byStatus.AddOrUpdate($"{path} {code}", 1, (_, n) => n + 1);
            if (code >= 500) Interlocked.Increment(ref _5xx);
            else if (code >= 400) Interlocked.Increment(ref _4xx);
            else Interlocked.Increment(ref _2xx);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Interlocked.Decrement(ref _requests);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            Interlocked.Increment(ref _failures);
        }
    }
}
