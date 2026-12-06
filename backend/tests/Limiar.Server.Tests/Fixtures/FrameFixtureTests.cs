using System.Text;
using Limiar.Server.Tests.Integration;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Fixtures;

/// <summary>
/// M2-T11: gravação das 20 fixtures de frames em <c>backend/tests/fixtures/frames/</c> e conferência de que o que está
/// versionado é exatamente o que o servidor atual produz.
/// <list type="bullet">
/// <item><see cref="Regenerated_fixtures_match_the_committed_files"/>: regrava os 20 cenários em memória e compara byte a
/// byte com os arquivos; com <c>LIMIAR_FIXTURES_UPDATE=1</c> sobrescreve os arquivos em vez de comparar.</item>
/// <item><see cref="FrameFixtureSearch"/>: com <c>LIMIAR_FIXTURES_SEARCH=1</c>, procura a seed de cada cenário.</item>
/// </list>
/// </summary>
public sealed class FrameFixtureTests(ITestOutputHelper output)
{
    public const string UpdateVariable = "LIMIAR_FIXTURES_UPDATE";
    public const string SearchVariable = "LIMIAR_FIXTURES_SEARCH";

    internal static string FixturesDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Limiar.sln"))) dir = dir.Parent;
            return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Limiar.sln não encontrado"), "tests", "fixtures", "frames");
        }
    }

    [Fact]
    public async Task Regenerated_fixtures_match_the_committed_files()
    {
        var update = Environment.GetEnvironmentVariable(UpdateVariable) == "1";
        if (update) Directory.CreateDirectory(FixturesDir);
        foreach (var scenario in FrameFixtureScenarios.All)
        {
            var rec = await FrameFixtureRecorder.RecordAsync(scenario);
            Assert.True(rec.Holds, $"{scenario.Slug}: a mão gravada não cumpre o cenário ({scenario.Covers}); procure outra seed (FrameFixtureSearch)");
            var path = Path.Combine(FixturesDir, scenario.Slug + ".jsonl");
            if (update)
            {
                await File.WriteAllTextAsync(path, rec.Jsonl, new UTF8Encoding(false));
                continue;
            }
            Assert.True(File.Exists(path), $"{scenario.Slug}.jsonl não existe");
            Assert.True((await File.ReadAllTextAsync(path)) == rec.Jsonl, $"{scenario.Slug}.jsonl difere do que o servidor produz agora; regrave com {UpdateVariable}=1");
        }
    }

    /// <summary>Procura, para cada cenário, a primeira seed cuja mão cumpre o predicado, e imprime o mapa para colar em <c>Found</c>.</summary>
    [Fact]
    public async Task FrameFixtureSearch()
    {
        if (Environment.GetEnvironmentVariable(SearchVariable) != "1") return;
        var only = Environment.GetEnvironmentVariable("LIMIAR_FIXTURES_ONLY");
        var lines = new List<string>();
        foreach (var s in FrameFixtureScenarios.All.Where(x => only is null || x.Slug.StartsWith(only, StringComparison.Ordinal)))
        {
            ulong? found = null;
            for (var seed = 1UL; seed <= 400 && found is null; seed++)
            {
                try
                {
                    var rec = await FrameFixtureRecorder.RecordAsync(s with { Seed = seed });
                    if (rec.Holds) found = seed;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    output.WriteLine($"{s.Slug} seed {seed}: {e.GetType().Name}: {e.Message.Split('\n')[0]}");
                }
            }
            var line = found is { } f ? $"        [\"{s.Slug}\"] = {f}," : $"        // {s.Slug}: nenhuma seed em 1..400";
            output.WriteLine(line);
            lines.Add(line);
            await File.AppendAllTextAsync(Path.Combine(Path.GetTempPath(), "limiar-fixture-seeds.txt"), line + "\n");
        }
    }
}
