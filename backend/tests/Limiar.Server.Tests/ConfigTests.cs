using Microsoft.AspNetCore.Hosting;
using System.Text.Json.Nodes;
using Limiar.Server.Config;

namespace Limiar.Server.Tests;

public sealed class ConfigTests
{
    private static string ConfigDir => Path.Combine(AppContext.BaseDirectory, "config");

    [Fact]
    public void Real_config_files_load_with_doc02_values()
    {
        var cfg = LimiarConfig.Load(ConfigDir);
        Assert.Equal(0, cfg.Economy.RakePercent);
        Assert.Equal(3, cfg.Economy.Rooms.Count);
        var rookie = cfg.Economy.Rooms.Single(r => r.Tier == "rookie");
        Assert.Equal((10, 200, 1000), (rookie.Ante, rookie.MinBuyIn, rookie.MaxBuyIn));
        Assert.Equal(2000, cfg.Economy.SignupBonus);
        Assert.Equal(3300, cfg.Economy.DailyLogin.Amounts.Sum());
        Assert.Equal(new AdsConfig(3, 300, 30), cfg.Economy.Ads);
        Assert.Equal(18, cfg.Economy.Shop.Items.Count);
        Assert.Equal(1, cfg.Bots.Version);
    }

    private static string Mutate(Action<JsonNode> edit)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(ConfigDir, "economy.json")))!;
        edit(node);
        return node.ToJsonString();
    }

    public static TheoryData<string, Action<JsonNode>> Invalid => new()
    {
        { "version", n => n["version"] = 2 },
        { "ante zero", n => n["rooms"]![0]!["ante"] = 0 },
        { "buyin max<min", n => n["rooms"]![0]!["maxBuyIn"] = 1 },
        { "tier duplicado", n => n["rooms"]![1]!["tier"] = "rookie" },
        { "campo ausente", n => n.AsObject().Remove("signupBonus") },
        { "campo desconhecido", n => n["extra"] = 1 },
        { "rake negativo", n => n["rakePercent"] = -1 },
        { "login vazio", n => n["dailyLogin"]!["amounts"] = new JsonArray() },
        { "raridade desconhecida", n => n["shop"]!["items"]![0]!["rarity"] = "mitica" },
        { "tipo errado", n => n["signupBonus"] = "muito" },
        { "4 anúncios por dia (CHECK slot 1..3)", n => n["ads"]!["maxPerDay"] = 4 },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_economy_is_rejected(string _, Action<JsonNode> edit)
        => Assert.Throws<FormatException>(() => EconomyConfig.FromJson(Mutate(edit)));

    [Fact]
    public void Malformed_json_is_rejected()
        => Assert.Throws<FormatException>(() => EconomyConfig.FromJson("{ nope"));

    [Fact]
    public void Invalid_bots_json_is_rejected_by_loader()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.Copy(Path.Combine(ConfigDir, "economy.json"), Path.Combine(dir, "economy.json"));
            File.WriteAllText(Path.Combine(dir, "bots.json"), "{ \"version\": 99 }");
            Assert.Throws<FormatException>(() => LimiarConfig.Load(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Missing_config_file_is_rejected()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try { Assert.Throws<FileNotFoundException>(() => LimiarConfig.Load(dir)); }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Server_startup_fails_fast_on_invalid_config()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.Copy(Path.Combine(ConfigDir, "bots.json"), Path.Combine(dir, "bots.json"));
            File.WriteAllText(Path.Combine(dir, "economy.json"), "{}");
            await using var f = new ConfigDirFactory(dir);
            Assert.ThrowsAny<Exception>(() => f.CreateClient());
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ConfigDirFactory(string dir) : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Limiar:ConfigDir", dir);
        }
    }
}
