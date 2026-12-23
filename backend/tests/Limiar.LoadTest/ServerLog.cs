using System.Diagnostics;
using System.Globalization;

namespace Limiar.LoadTest;

/// <summary>
/// O que o log da api registrou durante a execução (<c>docker logs --since</c>): conexões fechadas por excesso (4102),
/// linhas de 429 (4109: no máximo 1 por minuto e por chave) e linhas de erro. O log é a única fonte do motivo de um
/// fechamento feito pelo servidor.
/// </summary>
public sealed record ServerLog(int RateLimitDisconnects, int ConnectRefusedLines, int ErrorLines, int CriticalLines)
{
    public static ServerLog Parse(IEnumerable<string> lines)
    {
        int disconnects = 0, refused = 0, errors = 0, critical = 0;
        foreach (var line in lines)
        {
            if (line.Contains("TableHub[4102]", StringComparison.Ordinal)) disconnects++;
            else if (line.Contains("TableHub[4109]", StringComparison.Ordinal)) refused++;
            else if (line.StartsWith("fail:", StringComparison.Ordinal)) errors++;
            else if (line.StartsWith("crit:", StringComparison.Ordinal)) critical++;
        }
        return new ServerLog(disconnects, refused, errors, critical);
    }

    public static async Task<ServerLog?> ReadAsync(string container, DateTime sinceUtc)
    {
        var psi = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "logs", "--since", sinceUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), container })
            psi.ArgumentList.Add(a);
        using var process = Process.Start(psi);
        if (process is null) return null;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode != 0 ? null : Parse((await output + "\n" + await error).Split('\n'));
    }
}
