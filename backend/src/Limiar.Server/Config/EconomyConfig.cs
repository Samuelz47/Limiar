using System.Text.Json;
using System.Text.Json.Serialization;

namespace Limiar.Server.Config;

/// <summary>Sala (docs/02 §2).</summary>
public sealed record RoomConfig(string Tier, int Ante, int MinBuyIn, int MaxBuyIn, int MinBalance, int MinSeats, int MaxSeats);

public sealed record DailyLoginConfig(IReadOnlyList<int> Amounts);

public sealed record AdsConfig(int MaxPerDay, int RewardAmount, int MinIntervalSeconds);

public sealed record HouseConfig(double BotRebuyBelowFraction);

public sealed record ShopItemConfig(string Sku, string Type, string Rarity, int Price);

public sealed record ShopConfig(IReadOnlyDictionary<string, int> RarityBasePrices, IReadOnlyList<ShopItemConfig> Items);

public sealed record ChipPackConfig(string Sku, int Chips, int PriceCentsBrl);
public sealed record RefundAbuseConfig(int Count, int WindowDays);
public sealed record NewBuyerGuardConfig(int AccountDays, int MaxPurchases, int PerHours, int OpenIntentMinutes);

/// <summary>Compra de fichas com dinheiro real (docs/02 §8.9). O preço é só referência: quem cobra e mostra é a loja.</summary>
public sealed record ChipStoreConfig(IReadOnlyList<ChipPackConfig> Packs, RefundAbuseConfig RefundAbuse, NewBuyerGuardConfig NewBuyerGuard,
    int RefundNoQuestionsDays, int LargeDebtAlertChips, int SandboxReviewDailyChips);

/// <summary>
/// 1:1 com <c>config/economy.json</c> (valores do Game Designer, docs/02). Aqui só se lê e valida.
/// </summary>
public sealed record EconomyConfig(
    int Version,
    double RakePercent,
    IReadOnlyList<RoomConfig> Rooms,
    int LobbySuggestionBalanceMultiple,
    int SignupBonus,
    DailyLoginConfig DailyLogin,
    AdsConfig Ads,
    HouseConfig House,
    ShopConfig Shop,
    ChipStoreConfig ChipStore)
{
    public const int SupportedVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Disallow,
    };

    /// <summary>Lê e valida <c>economy.json</c>. Lança <see cref="FormatException"/> se algo estiver fora do esquema.</summary>
    public static EconomyConfig FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        EconomyConfig? parsed;
        try
        {
            // "$schema" e "source" são metadados; removidos antes do bind estrito.
            parsed = JsonSerializer.Deserialize<EconomyConfig>(StripMetadata(json), Options);
        }
        catch (JsonException e)
        {
            throw new FormatException($"economy.json inválido: {e.Message}", e);
        }
        if (parsed is null)
            throw new FormatException("economy.json vazio.");
        parsed.Validate();
        return parsed;
    }

    public static EconomyConfig Load(string path) => FromJson(File.ReadAllText(path));

    private static string StripMetadata(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new FormatException("economy.json inválido: a raiz deve ser um objeto.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Name is "$schema" or "source") continue;
                p.WriteTo(w);
            }
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private void Validate()
    {
        static void Req(bool ok, string msg) { if (!ok) throw new FormatException($"economy.json inválido: {msg}"); }

        Req(Version == SupportedVersion, $"version deve ser {SupportedVersion}.");
        Req(RakePercent is >= 0 and <= 100, "rakePercent fora de 0..100.");
        Req(Rooms.Count > 0, "rooms vazio.");
        Req(Rooms.Select(r => r.Tier).Distinct().Count() == Rooms.Count, "tiers duplicados.");
        foreach (var r in Rooms)
        {
            Req(!string.IsNullOrWhiteSpace(r.Tier), "tier vazio.");
            Req(r.Ante >= 1, $"{r.Tier}: ante deve ser >= 1.");
            Req(r.MinBuyIn >= 1 && r.MaxBuyIn >= r.MinBuyIn, $"{r.Tier}: buy-in mín/máx inválido.");
            Req(r.MinBalance >= 0, $"{r.Tier}: minBalance negativo.");
            Req(r.MinSeats >= 2 && r.MaxSeats >= r.MinSeats, $"{r.Tier}: assentos inválidos.");
        }
        Req(LobbySuggestionBalanceMultiple >= 1, "lobbySuggestionBalanceMultiple deve ser >= 1.");
        Req(SignupBonus >= 0, "signupBonus negativo.");
        Req(DailyLogin.Amounts.Count > 0 && DailyLogin.Amounts.All(a => a >= 0), "dailyLogin.amounts inválido.");
        Req(Ads.MaxPerDay >= 0 && Ads.RewardAmount >= 0 && Ads.MinIntervalSeconds >= 0, "ads com valor negativo.");
        Req(Ads.MaxPerDay <= 3, "ads.maxPerDay acima de 3 (o CHECK slot BETWEEN 1 AND 3 de daily_rewards_log, 03 §5).");
        Req(House.BotRebuyBelowFraction is >= 0 and <= 1, "house.botRebuyBelowFraction fora de 0..1.");
        Req(Shop.RarityBasePrices.Values.All(p => p >= 0), "preço base negativo.");
        Req(Shop.Items.Select(i => i.Sku).Distinct().Count() == Shop.Items.Count, "sku duplicado.");
        Req(Shop.Items.All(i => i.Price >= 0 && Shop.RarityBasePrices.ContainsKey(i.Rarity)), "item de loja inválido (preço ou raridade).");
        Req(ChipStore.Packs.Count > 0 && ChipStore.Packs.All(p => p.Chips > 0 && p.PriceCentsBrl > 0
            && p.Sku.Length is > 0 and <= 40 && p.Sku.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')), "chipStore.packs inválido.");
        Req(ChipStore.Packs.Select(p => p.Sku).Distinct().Count() == ChipStore.Packs.Count, "chipStore: sku duplicado.");
        Req(ChipStore.RefundAbuse is { Count: >= 2, WindowDays: >= 1 }, "chipStore.refundAbuse inválido.");
        Req(ChipStore.NewBuyerGuard is { AccountDays: >= 0, MaxPurchases: >= 1, PerHours: >= 1, OpenIntentMinutes: >= 2 }, "chipStore.newBuyerGuard inválido.");
        Req(ChipStore is { RefundNoQuestionsDays: >= 7, LargeDebtAlertChips: >= 1, SandboxReviewDailyChips: >= 0 }, "chipStore: prazo menor que 7 dias (CDC, art. 49) ou valor negativo.");
    }
}
