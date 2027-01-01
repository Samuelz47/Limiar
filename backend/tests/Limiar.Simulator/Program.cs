using System.Diagnostics;
using Limiar.Bots;
using Limiar.Simulator;

// Limiar.Simulator (04 B3, M1-T12): bot-vs-bot sobre o mesmo motor da produção, invariantes INV-01..INV-12
// após cada comando, sim-report.json reprodutível. Códigos de saída: 0 ok, 1 violação/tempo, 2 uso.

// Experimento da partida privada (PRV-28), à parte: sem a palavra "private", nada muda.
if (args.Length > 0 && args[0] == "private")
    return Limiar.Simulator.Private.PrivateCli.Run(args[1..]);

SimOptions options;
try
{
    if (args.Contains("--help") || args.Contains("-h"))
    {
        Console.WriteLine(SimOptions.Usage);
        return 0;
    }
    options = SimOptions.Parse(args);
}
catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(SimOptions.Usage);
    return 2;
}

var botsPath = options.BotsPath ?? Path.Combine(AppContext.BaseDirectory, "config", "bots.json");
var parameters = BotParameters.Load(botsPath);
var outPath = Path.GetFullPath(options.Out);
var failureDir = options.FailureDir ?? Path.GetDirectoryName(outPath)!;

Console.WriteLine($"[sim] seed={options.Seed}{(options.RandomSeed ? " (random)" : "")} hands={options.Hands} tables={options.Tables} " +
                  $"players={options.MinPlayers}-{options.MaxPlayers} tier={options.Tier} churn={options.Churn} afk={options.AfkRate} bots={botsPath}");

var sim = new Simulation(options, parameters);
var clock = Stopwatch.StartNew();
IReadOnlyList<Simulation.TableRunner> tables = [];
ViolationException? failure = null;
try
{
    tables = sim.Run();
}
catch (ViolationException e)
{
    failure = e;
}
clock.Stop();

if (failure is not null)
{
    var path = FailureDump.Write(failureDir, options, failure);
    Console.Error.WriteLine($"[sim] VIOLAÇÃO na mão {failure.Context.GlobalHand} (mesa {failure.Context.Table}): {failure.Message}");
    Console.Error.WriteLine($"[sim] dump: {path}");
    return 1;
}

var report = Report.Build(options, sim, tables, violations: 0);
Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
File.WriteAllBytes(outPath, report);

var house = Simulation.Total(tables);
var delta = house.BuyIns + house.Rebuys - house.CashOuts - tables.Sum(t => t.State.ChipsOnTable);
Console.WriteLine($"[sim] ok: {sim.Stats.Hands} mãos, 0 violações, {sim.Stats.BotFallbacks} fallbacks, delta={delta}, " +
                  $"durationMs={clock.ElapsedMilliseconds} → {outPath}");

if (delta != 0)
{
    Console.Error.WriteLine("[sim] chips.delta ≠ 0");
    return 1;
}
if (options.MaxDurationMs is { } max && clock.ElapsedMilliseconds > max)
{
    Console.Error.WriteLine($"[sim] tempo {clock.ElapsedMilliseconds} ms > --max-duration-ms {max}");
    return 1;
}
return 0;
