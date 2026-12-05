using Limiar.Bots;

namespace Limiar.Server.Config;

/// <summary>Configuração de jogo carregada no startup (falha rápida se inválida).</summary>
public sealed record LimiarConfig(EconomyConfig Economy, BotParameters Bots)
{
    public static LimiarConfig Load(string configDir)
    {
        var economyPath = Path.Combine(configDir, "economy.json");
        var botsPath = Path.Combine(configDir, "bots.json");
        foreach (var p in new[] { economyPath, botsPath })
            if (!File.Exists(p)) throw new FileNotFoundException($"Arquivo de configuração ausente: {p}", p);
        return new LimiarConfig(EconomyConfig.Load(economyPath), BotParameters.Load(botsPath));
    }
}
