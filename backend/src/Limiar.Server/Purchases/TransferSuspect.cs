using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Security.Jobs;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Server.Purchases;

/// <summary>Quanto cada conta ganhou (+) ou perdeu (−) numa mão, mais o que os bots ganharam (04 A5, 02 §8.7).</summary>
public sealed record HandNets(Guid HandId, IReadOnlyDictionary<Guid, long> Humans, long BotGains)
{
    /// <summary>Assento de cada conta.</summary>
    public IReadOnlyDictionary<Guid, int> Seats { get; init; } = new Dictionary<Guid, int>();
    /// <summary>Resultado dos bots somados (negativo: a banca perdeu).</summary>
    public long BotNet { get; init; }
    /// <summary>Contas que foram all-in e tiveram a aposta paga inteira.</summary>
    public IReadOnlySet<Guid> AllIn { get; init; } = new HashSet<Guid>();

    /// <summary>Lê o <c>summary</c> do <c>hand_history</c>: ante e apostas saem, aposta não paga e pote voltam. Ilegível: <c>null</c>.</summary>
    public static HandNets? Read(Guid handId, string summaryJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(summaryJson);
            var root = doc.RootElement;
            var net = new Dictionary<int, long>();
            var allIn = new HashSet<int>();
            void Add(JsonElement seat, JsonElement amount, int sign) =>
                net[seat.GetInt32()] = net.GetValueOrDefault(seat.GetInt32()) + sign * amount.GetInt64();
            foreach (var ev in root.GetProperty("events").EnumerateArray())
            {
                var data = ev.GetProperty("data");
                switch (ev.GetProperty("type").GetString())
                {
                    case "AntesPosted":
                        foreach (var a in data.GetProperty("posted").EnumerateArray()) Add(a.GetProperty("seat"), a.GetProperty("amount"), -1);
                        allIn.UnionWith(data.GetProperty("posted").EnumerateArray().Where(a => a.TryGetProperty("allIn", out var all) && all.ValueKind == JsonValueKind.True).Select(a => a.GetProperty("seat").GetInt32()));
                        break;
                    case "BetPlaced":
                        Add(data.GetProperty("seat"), data.GetProperty("chipsAdded"), -1);
                        if (data.TryGetProperty("stack", out var stack) && stack.GetInt64() == 0 && data.GetProperty("chipsAdded").GetInt64() > 0) allIn.Add(data.GetProperty("seat").GetInt32());
                        break;
                    case "BettingRoundEnded":
                        foreach (var u in data.GetProperty("uncalledReturned").EnumerateArray()) Add(u.GetProperty("seat"), u.GetProperty("amount"), 1);
                        allIn.ExceptWith(data.GetProperty("uncalledReturned").EnumerateArray().Select(u => u.GetProperty("seat").GetInt32()));
                        break;
                    case "PotsAwarded":
                        foreach (var pot in data.GetProperty("pots").EnumerateArray())
                            foreach (var w in pot.GetProperty("winners").EnumerateArray()) Add(w.GetProperty("seat"), w.GetProperty("amount"), 1);
                        break;
                }
            }
            var humans = new Dictionary<Guid, long>();
            var seats = new Dictionary<int, Guid>();
            foreach (var s in root.GetProperty("seats").EnumerateArray())
                if (s.TryGetProperty("userId", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var user))
                {
                    seats[s.GetProperty("seat").GetInt32()] = user;
                    humans[user] = net.GetValueOrDefault(s.GetProperty("seat").GetInt32());
                }
            var bots = net.Where(n => !seats.ContainsKey(n.Key)).Select(n => n.Value).ToList();
            return new HandNets(handId, humans, bots.Where(n => n > 0).Sum())
            {
                Seats = seats.ToDictionary(s => s.Value, s => s.Key),
                BotNet = bots.Sum(),
                AllIn = allIn.Where(seats.ContainsKey).Select(s => seats[s]).ToHashSet(),
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }
}

/// <summary>
/// <c>purchase_transfer_suspect</c> (02 §8.7, 04 A5): A comprou e, desde então, perdeu para um mesmo humano B um líquido ≥ 5.000 fichas e
/// ≥ 50% do que comprou. Só gera flag; ninguém é punido por aqui.
/// </summary>
public sealed class TransferSuspect(NpgsqlDataSource dataSource, PgPurchaseStore purchases, PrivateSignalOptions? privateSignals = null)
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
        {
            found.AddRange(Evaluate(user, bought, await ReadHandsAsync(user, since, ct)));
            if (privateSignals is not null)
            {
                var priv = await ReadPrivateHandsAsync(user, since, ct);
                if (priv.Count > 0)
                {
                    var entries = await ReadEntriesAsync([.. priv.Select(h => h.TableId).Distinct(StringComparer.Ordinal)], ct);
                    if (PrivateMatchRules.Bought(user, bought, purchaseId is not null, priv, entries, privateSignals) is { } flag)
                        found.Add(flag);
                }
            }
        }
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

    private async Task<List<PrivateHand>> ReadPrivateHandsAsync(Guid user, DateTimeOffset since, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT hand_id, table_id, ended_at, summary::text
              FROM hand_history
             WHERE is_private AND ended_at > $1 AND summary->'seats' @> $2
             ORDER BY ended_at
            """);
        cmd.Parameters.AddWithValue(since);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(new[] { new { userId = user.ToString("D") } }) });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var hands = new List<PrivateHand>();
        while (await r.ReadAsync(ct))
            if (HandNets.Read(r.GetGuid(0), r.GetString(3)) is { } h) hands.Add(new(h, r.GetString(1), r.GetFieldValue<DateTimeOffset>(2)));
        return hands;
    }

    private async Task<List<PrivateEntryInfo>> ReadEntriesAsync(string[] tables, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT table_id, user_id, host_user_id, entry_via FROM private_table_entries WHERE table_id = ANY($1)");
        cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = tables });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var entries = new List<PrivateEntryInfo>();
        while (await r.ReadAsync(ct))
            entries.Add(new(r.GetString(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3)));
        return entries;
    }
}
