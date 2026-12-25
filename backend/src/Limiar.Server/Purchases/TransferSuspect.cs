using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Security.Jobs;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Server.Purchases;

/// <summary>Quanto cada conta ganhou (+) ou perdeu (−) numa mão, mais o que os bots ganharam (04 A5, 02 §8.7).</summary>
public sealed record HandNets(Guid HandId, IReadOnlyDictionary<Guid, long> Humans, long BotGains)
{
    /// <summary>Lê o <c>summary</c> do <c>hand_history</c>: ante e apostas saem, aposta não paga e pote voltam. Ilegível: <c>null</c>.</summary>
    public static HandNets? Read(Guid handId, string summaryJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(summaryJson);
            var root = doc.RootElement;
            var net = new Dictionary<int, long>();
            void Add(JsonElement seat, JsonElement amount, int sign) =>
                net[seat.GetInt32()] = net.GetValueOrDefault(seat.GetInt32()) + sign * amount.GetInt64();
            foreach (var ev in root.GetProperty("events").EnumerateArray())
            {
                var data = ev.GetProperty("data");
                switch (ev.GetProperty("type").GetString())
                {
                    case "AntesPosted":
                        foreach (var a in data.GetProperty("posted").EnumerateArray()) Add(a.GetProperty("seat"), a.GetProperty("amount"), -1);
                        break;
                    case "BetPlaced":
                        Add(data.GetProperty("seat"), data.GetProperty("chipsAdded"), -1);
                        break;
                    case "BettingRoundEnded":
                        foreach (var u in data.GetProperty("uncalledReturned").EnumerateArray()) Add(u.GetProperty("seat"), u.GetProperty("amount"), 1);
                        break;
                    case "PotsAwarded":
                        foreach (var pot in data.GetProperty("pots").EnumerateArray())
                            foreach (var w in pot.GetProperty("winners").EnumerateArray()) Add(w.GetProperty("seat"), w.GetProperty("amount"), 1);
                        break;
                }
            }
            var humans = new Dictionary<Guid, long>();
            var seats = new HashSet<int>();
            foreach (var s in root.GetProperty("seats").EnumerateArray())
                if (s.TryGetProperty("userId", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var user))
                {
                    seats.Add(s.GetProperty("seat").GetInt32());
                    humans[user] = net.GetValueOrDefault(s.GetProperty("seat").GetInt32());
                }
            return new HandNets(handId, humans, net.Where(n => !seats.Contains(n.Key) && n.Value > 0).Sum(n => n.Value));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }
}

/// <summary>
/// <c>purchase_transfer_suspect</c> (02 §8.7, 04 A5): A comprou e, desde então, perdeu para um mesmo humano B um líquido ≥ 5.000 fichas e
/// ≥ 50% do que comprou. Só gera flag; ninguém é punido por aqui.
/// </summary>
public sealed class TransferSuspect(NpgsqlDataSource dataSource, PgPurchaseStore purchases)
{
    public const string Kind = "purchase_transfer_suspect";
    public const long MinChips = 5_000;
    public const double MinShare = 0.5;
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);
    private const int MaxHandIds = 20;

    /// <summary>
    /// Líquido de A para cada humano: em cada mão, a perda de um é dividida entre os ganhadores na proporção do ganho (bot entra na
    /// divisão), menos o caminho inverso.
    /// </summary>
    public static Dictionary<Guid, double> NetTo(Guid a, IEnumerable<HandNets> hands)
    {
        var flows = new Dictionary<Guid, double>();
        foreach (var h in hands)
        {
            if (!h.Humans.TryGetValue(a, out var mine) || mine == 0) continue;
            double gains = h.BotGains + h.Humans.Values.Where(v => v > 0).Sum();
            if (gains <= 0) continue;
            foreach (var (b, theirs) in h.Humans)
                if (b != a && Math.Sign(theirs) == -Math.Sign(mine))
                    flows[b] = flows.GetValueOrDefault(b) + (mine < 0 ? -mine * (theirs / gains) : theirs * (mine / gains)); // o 2º é negativo: B perdeu para A
        }
        return flows;
    }

    public static IEnumerable<FlagCandidate> Evaluate(Guid a, long bought, IReadOnlyList<HandNets> hands) =>
        NetTo(a, hands).Where(f => f.Value >= MinChips && f.Value >= bought * MinShare).OrderByDescending(f => f.Value).Select(f =>
            new FlagCandidate(Kind, a, $"{a:N}>{f.Key:N}", Window, new Dictionary<string, object?>
            {
                ["rule"] = "04 A5 repasse de ficha comprada",
                ["from"] = a,
                ["to"] = f.Key,
                ["net"] = (long)Math.Round(f.Value),
                ["bought"] = bought,
                ["share"] = Math.Round(f.Value / bought, 3),
                ["hands"] = hands.Where(h => h.Humans.ContainsKey(a) && h.Humans.ContainsKey(f.Key)).Select(h => h.HandId).Take(MaxHandIds).ToArray(),
            }));

    /// <summary>Suspeitas de quem comprou na janela ou, com <paramref name="purchaseId"/>, da conta dessa compra desde ela.</summary>
    public async Task<List<FlagCandidate>> FindAsync(DateTimeOffset now, long? purchaseId, CancellationToken ct)
    {
        var found = new List<FlagCandidate>();
        foreach (var (user, since, bought) in await purchases.ListBuyersAsync(now - Window, purchaseId, ct))
            found.AddRange(Evaluate(user, bought, await ReadHandsAsync(user, since, ct)));
        return found;
    }

    private async Task<List<HandNets>> ReadHandsAsync(Guid user, DateTimeOffset since, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT hand_id, summary::text FROM hand_history WHERE ended_at > $1 AND summary->'seats' @> $2 ORDER BY ended_at");
        cmd.Parameters.AddWithValue(since);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(new[] { new { userId = user.ToString("D") } }) });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var hands = new List<HandNets>();
        while (await r.ReadAsync(ct))
            if (HandNets.Read(r.GetGuid(0), r.GetString(1)) is { } h) hands.Add(h);
        return hands;
    }
}
