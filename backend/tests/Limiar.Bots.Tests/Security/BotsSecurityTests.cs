using Limiar.Engine.Testing;

namespace Limiar.Bots.Tests.Security;

/// <summary>
/// Revisão de segurança (M1-T15, 04 A3): a aleatoriedade dos bots vem só do <c>IRandomSource</c> do
/// <see cref="BotContext"/> e da semente com chave (<see cref="BotSeed"/>). Nada de <c>System.Random</c>,
/// relógio ambiente ou <c>Guid</c> aleatório, que tornariam a decisão não reprodutível (BOT-02) ou previsível.
/// </summary>
public class BotsSecurityTests
{
    private static readonly string[] ForbiddenAmbient =
    [
        "System.Random",
        "System.DateTime::get_Now",
        "System.DateTime::get_UtcNow",
        "System.DateTime::get_Today",
        "System.DateTimeOffset::get_Now",
        "System.DateTimeOffset::get_UtcNow",
        "System.Environment::get_TickCount",
        "System.Environment::get_TickCount64",
        "System.Diagnostics.Stopwatch",
        "System.TimeProvider",
        "System.Guid::NewGuid",
        "System.Threading.Timer",
        "System.Console",
    ];

    [Fact]
    public void Bots_never_touch_ambient_randomness_or_time()
    {
        // Sem o código injetado pela cobertura: com --collect o coverlet reescreve a DLL (ver MetadataScanner).
        var refs = MetadataScanner.References(typeof(BotPolicy).Assembly);

        // Controle positivo: a varredura enxerga a semente com chave.
        Assert.Contains("System.Security.Cryptography.HMACSHA256::HashData", refs);

        Assert.DoesNotContain(refs, r => ForbiddenAmbient.Any(f => r == f || r.StartsWith(f + "::", StringComparison.Ordinal)));
    }
}
