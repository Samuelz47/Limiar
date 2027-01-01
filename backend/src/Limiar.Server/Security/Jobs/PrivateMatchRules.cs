using System.Globalization;
using Limiar.Server.Purchases;

namespace Limiar.Server.Security.Jobs;

/// <summary>
/// Limites dos sinais da partida privada (<c>SecurityJobs:Private:*</c>, 03 §3.12.8). Sem padrão: os valores vêm do Security, só no
/// ambiente, e são obrigatórios com a partida ligada.
/// </summary>
public sealed class PrivateSignalOptions
{
    public const string Section = SecurityJobsOptions.Section + ":Private";

    public long Pair24hChips { get; init; }
    public long Pair7dChips { get; init; }
    public long AllInCount24h { get; init; }
    public long AllInChips24h { get; init; }
    public long Split24hChips { get; init; }
    public long Chain24hChips { get; init; }
    public long BotBridge24hChips { get; init; }
    public long BotGain24hChips { get; init; }
    public long BotGain7dChips { get; init; }
    public long PurchaseLossChips { get; init; }
    public double PurchaseLossShare { get; init; }
    public long BankDailyLossAlert { get; init; }

    /// <summary>Lê os 12 limites. Faltando um, ou com valor fora da faixa, lança com o nome da chave e sem o valor.</summary>
    public static PrivateSignalOptions Read(IConfiguration config)
    {
        long Chips(string key) =>
            long.TryParse(config[$"{Section}:{key}"], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw Invalid(key);
        double Share(string key) =>
            double.TryParse(config[$"{Section}:{key}"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 1
                ? n : throw Invalid(key);
        return new()
        {
            Pair24hChips = Chips(nameof(Pair24hChips)), Pair7dChips = Chips(nameof(Pair7dChips)),
            AllInCount24h = Chips(nameof(AllInCount24h)), AllInChips24h = Chips(nameof(AllInChips24h)),
            Split24hChips = Chips(nameof(Split24hChips)), Chain24hChips = Chips(nameof(Chain24hChips)),
            BotBridge24hChips = Chips(nameof(BotBridge24hChips)), BotGain24hChips = Chips(nameof(BotGain24hChips)),
            BotGain7dChips = Chips(nameof(BotGain7dChips)), PurchaseLossChips = Chips(nameof(PurchaseLossChips)),
            PurchaseLossShare = Share(nameof(PurchaseLossShare)), BankDailyLossAlert = Chips(nameof(BankDailyLossAlert)),
        };
    }

    private static InvalidOperationException Invalid(string key) =>
        new($"Social:PrivateTables:Enabled exige {Section}:{key} (número maior que 0; a fração, até 1).");
}

/// <summary>Uma mão privada gravada, já reduzida ao resultado de cada conta.</summary>
public sealed record PrivateHand(HandNets Nets, string TableId, DateTimeOffset EndedAt);

/// <summary>Como uma conta entrou numa partida (<c>private_table_entries</c>).</summary>
public sealed record PrivateEntryInfo(string TableId, Guid User, Guid Host, string Via);

/// <summary>Quanto passou de uma conta para outra numa mão, e o resultado de cada uma contra a banca (positivo: ganhou dela).</summary>
public sealed record HandFlows(IReadOnlyDictionary<(Guid From, Guid To), long> Pairs, IReadOnlyDictionary<Guid, long> VsBots)
{
    /// <summary>
    /// 03 §3.12.8: a perda de cada um é dividida entre os ganhadores na proporção do ganho, com os bots somados como um só. Divisão
    /// inteira, com a sobra para o maior resto (empate: menor assento, banca por último): o total de quem perdeu fecha exato.
    /// </summary>
    public static HandFlows Of(HandNets hand)
    {
        var pairs = new Dictionary<(Guid, Guid), long>();
        var bots = new Dictionary<Guid, long>();
        // Conta nula: a banca.
        var all = hand.Humans.Select(h => (User: (Guid?)h.Key, Seat: hand.Seats.GetValueOrDefault(h.Key), Net: h.Value))
            .Append((User: null, Seat: int.MaxValue, Net: hand.BotNet)).OrderBy(p => p.Seat).ToArray();
        var winners = all.Where(p => p.Net > 0).ToArray();
        var gains = winners.Sum(w => w.Net);
        if (gains == 0) return new(pairs, bots);

        foreach (var (loser, _, net) in all.Where(p => p.Net < 0))
        {
            var shares = winners.Select(w => (Int128)(-net) * w.Net).Select(x => (Chips: (long)(x / gains), Rem: (long)(x % gains))).ToArray();
            var left = -net - shares.Sum(s => s.Chips);
            foreach (var i in Enumerable.Range(0, shares.Length).OrderByDescending(i => shares[i].Rem).Take((int)left).ToArray())
                shares[i].Chips++;
            for (var i = 0; i < winners.Length; i++)
            {
                var chips = shares[i].Chips;
                if (chips == 0) continue;
                if (loser is { } from && winners[i].User is { } to) pairs[(from, to)] = chips;
                else if (loser is { } lost) bots[lost] = -chips;
                else if (winners[i].User is { } won) bots[won] = chips;
            }
        }
        return new(pairs, bots);
    }
}

/// <summary>
/// Os sinais próprios da partida privada (03 §3.12.8), só sobre mãos privadas gravadas: puros, sem banco e sem relógio. Nenhum muda a
/// conta; só entram na fila de revisão manual.
/// </summary>
public static class PrivateMatchRules
{
    public const string Pair = "private_pair_transfer";
    public const string Chain = "private_chain_transfer";
    public const string Bot = "private_bot_abuse";
    public const string Purchase = "private_purchase_transfer";

    /// <summary>A banca perdeu num dia o valor do alerta. Não é de conta nenhuma: a linha guarda que o aviso do dia já saiu.</summary>
    public const string BankLoss = "private_bank_loss";

    public static readonly TimeSpan Day = TimeSpan.FromHours(24);
    public static readonly TimeSpan Week = TimeSpan.FromDays(7);
    private const int MaxSample = 20;

    private readonly record struct Hand(PrivateHand Source, HandFlows Flows);

    public static IEnumerable<FlagCandidate> Find(IReadOnlyList<PrivateHand> hands, DateTimeOffset now, PrivateSignalOptions o)
    {
        var week = hands.Where(h => h.EndedAt > now - Week && h.EndedAt <= now).Select(h => new Hand(h, HandFlows.Of(h.Nets))).ToList();
        var day = week.Where(h => h.Source.EndedAt > now - Day).ToList();
        var net = Nets(day);

        return Direct("24h", net, day, Day, o.Pair24hChips)
            .Concat(Direct("7d", Nets(week), week, Week, o.Pair7dChips))
            .Concat(AllIns(net, day, o))
            .Concat(Split(net, day, o.Split24hChips))
            .Concat(Chains(net, day, o.Chain24hChips))
            .Concat(Bridges(day, o.BotBridge24hChips))
            .Concat(BotGains("24h", day, Day, o.BotGain24hChips))
            .Concat(BotGains("7d", week, Week, o.BotGain7dChips));
    }

    /// <summary>
    /// Quem comprou (ou, com <paramref name="refund"/>, teve a compra devolvida) e perdeu em mesa privada desde então, somando todos os
    /// que receberam.
    /// </summary>
    public static FlagCandidate? Bought(Guid user, long bought, bool refund, IReadOnlyList<PrivateHand> hands,
        IReadOnlyList<PrivateEntryInfo> entries, PrivateSignalOptions o)
    {
        var mine = hands.Select(h => new Hand(h, HandFlows.Of(h.Nets))).ToList();
        var to = Nets(mine).Where(f => f.Key.From == user).OrderByDescending(f => f.Value).ToList();
        var lost = to.Sum(f => f.Value);
        if (lost == 0 || lost < o.PurchaseLossChips && lost < bought * o.PurchaseLossShare) return null;
        var hit = mine.Where(h => to.Exists(f => Touches(h, f.Key))).ToList();
        var tables = hit.Select(h => h.Source.TableId).ToHashSet(StringComparer.Ordinal);
        var who = to.Select(f => f.Key.To).Append(user).ToHashSet();
        return new(Purchase, user, $"{(refund ? "refund" : "bought")}:{user:N}", Week, Details("compra e perda em partida privada", hit, new()
        {
            ["trigger"] = refund ? "refund" : "purchase",
            ["from"] = user,
            ["bought"] = bought,
            ["net"] = lost,
            ["to"] = to.Select(f => new { user = f.Key.To, net = f.Value }).Take(MaxSample).ToArray(),
            ["entries"] = entries.Where(e => tables.Contains(e.TableId) && who.Contains(e.User))
                .Select(e => new { table = e.TableId, user = e.User, host = e.Host, via = e.Via }).Take(3 * MaxSample).ToArray(),
        }));
    }

    /// <summary>Líquido de cada conta para cada outra; só o sentido positivo.</summary>
    private static Dictionary<(Guid From, Guid To), long> Nets(IEnumerable<Hand> hands)
    {
        var sum = new Dictionary<(Guid, Guid), long>();
        foreach (var ((from, to), chips) in hands.SelectMany(h => h.Flows.Pairs))
        {
            sum[(from, to)] = sum.GetValueOrDefault((from, to)) + chips;
            sum[(to, from)] = sum.GetValueOrDefault((to, from)) - chips;
        }
        return sum.Where(f => f.Value > 0).ToDictionary();
    }

    private static IEnumerable<FlagCandidate> Direct(string basis, Dictionary<(Guid From, Guid To), long> net, List<Hand> hands, TimeSpan window, long limit) =>
        net.Where(f => f.Value >= limit).Select(f => new FlagCandidate(Pair, f.Key.From, $"{basis}:{f.Key.From:N}>{f.Key.To:N}", window,
            Details("líquido do par", hands.Where(h => Touches(h, f.Key)), new()
            {
                ["basis"] = basis, ["from"] = f.Key.From, ["to"] = f.Key.To, ["net"] = f.Value, ["windowHours"] = window.TotalHours,
            })));

    private static IEnumerable<FlagCandidate> AllIns(Dictionary<(Guid From, Guid To), long> net, List<Hand> day, PrivateSignalOptions o)
    {
        foreach (var (pair, chips) in net.Where(f => f.Value >= o.AllInChips24h))
        {
            var lost = day.Where(h => h.Source.Nets.AllIn.Contains(pair.From) && h.Flows.Pairs.ContainsKey(pair)).ToList();
            if (lost.Count < o.AllInCount24h) continue;
            yield return new(Pair, pair.From, $"allin:{pair.From:N}>{pair.To:N}", Day, Details("all-ins perdidos para a mesma conta", lost, new()
            {
                ["basis"] = "allin", ["from"] = pair.From, ["to"] = pair.To, ["allIns"] = lost.Count, ["net"] = chips, ["windowHours"] = Day.TotalHours,
            }));
        }
    }

    private static IEnumerable<FlagCandidate> Split(Dictionary<(Guid From, Guid To), long> net, List<Hand> day, long limit)
    {
        foreach (var (basis, groups) in new[] { ("in", net.GroupBy(f => f.Key.To)), ("out", net.GroupBy(f => f.Key.From)) })
            foreach (var g in groups.Where(g => g.Count() >= 2 && g.Sum(f => f.Value) >= limit))
                yield return new(Pair, g.Key, $"{basis}:{g.Key:N}", Day, Details("líquido dividido entre várias contas",
                    day.Where(h => g.Any(f => Touches(h, f.Key))), new()
                    {
                        ["basis"] = basis, ["account"] = g.Key, ["net"] = g.Sum(f => f.Value), ["windowHours"] = Day.TotalHours,
                        ["others"] = g.OrderByDescending(f => f.Value).Take(MaxSample)
                            .Select(f => new { user = basis == "in" ? f.Key.From : f.Key.To, net = f.Value }).ToArray(),
                    }));
    }

    private static IEnumerable<FlagCandidate> Chains(Dictionary<(Guid From, Guid To), long> net, List<Hand> day, long limit)
    {
        var big = net.Where(f => f.Value >= limit).ToList();
        var next = big.ToLookup(f => f.Key.From);
        return big.SelectMany(a => next[a.Key.To], (ab, bc) => (ab, bc)).Where(x => x.ab.Key.From != x.bc.Key.To).Select(x =>
            new FlagCandidate(Chain, x.ab.Key.To, $"{x.ab.Key.From:N}>{x.ab.Key.To:N}>{x.bc.Key.To:N}", Day, Details("repasse em cadeia",
                day.Where(h => Touches(h, x.ab.Key) || Touches(h, x.bc.Key)), new()
                {
                    ["from"] = x.ab.Key.From, ["via"] = x.ab.Key.To, ["to"] = x.bc.Key.To, ["first"] = x.ab.Value, ["second"] = x.bc.Value,
                    ["windowHours"] = Day.TotalHours,
                })));
    }

    /// <summary>O que uma conta perdeu para a banca e outra ganhou dela, mesa a mesa, somando as mesas do par.</summary>
    private static IEnumerable<FlagCandidate> Bridges(List<Hand> day, long limit)
    {
        var bridged = new Dictionary<(Guid From, Guid To), long>();
        foreach (var table in day.GroupBy(h => h.Source.TableId, StringComparer.Ordinal))
        {
            var result = BotNets(table);
            foreach (var (from, lost) in result.Where(r => r.Value < 0))
                foreach (var (to, won) in result.Where(r => r.Value > 0))
                    bridged[(from, to)] = bridged.GetValueOrDefault((from, to)) + Math.Min(-lost, won);
        }
        return bridged.Where(b => b.Value >= limit).Select(b => new FlagCandidate(Bot, b.Key.From, $"bridge:{b.Key.From:N}>{b.Key.To:N}", Day,
            Details("perda e ganho contra a banca na mesma mesa", day.Where(h => h.Flows.VsBots.ContainsKey(b.Key.From) || h.Flows.VsBots.ContainsKey(b.Key.To)), new()
            {
                ["basis"] = "bridge", ["from"] = b.Key.From, ["to"] = b.Key.To, ["chips"] = b.Value, ["windowHours"] = Day.TotalHours,
            })));
    }

    private static IEnumerable<FlagCandidate> BotGains(string basis, List<Hand> hands, TimeSpan window, long limit) =>
        BotNets(hands).Where(r => r.Value >= limit).Select(r => new FlagCandidate(Bot, r.Key, $"gain{basis}:{r.Key:N}", window,
            Details("ganho contra a banca", hands.Where(h => h.Flows.VsBots.ContainsKey(r.Key)), new()
            {
                ["basis"] = "gain" + basis, ["account"] = r.Key, ["net"] = r.Value, ["windowHours"] = window.TotalHours,
            })));

    private static Dictionary<Guid, long> BotNets(IEnumerable<Hand> hands) =>
        hands.SelectMany(h => h.Flows.VsBots).GroupBy(b => b.Key, b => b.Value).ToDictionary(g => g.Key, g => g.Sum());

    private static bool Touches(Hand h, (Guid From, Guid To) pair) =>
        h.Flows.Pairs.ContainsKey(pair) || h.Flows.Pairs.ContainsKey((pair.To, pair.From));

    private static Dictionary<string, object?> Details(string rule, IEnumerable<Hand> hands, Dictionary<string, object?> details)
    {
        var all = hands.ToList();
        details["rule"] = "03 §3.12.8 " + rule;
        details["handCount"] = all.Count;
        details["hands"] = all.Select(h => h.Source.Nets.HandId).Take(MaxSample).ToArray();
        details["tables"] = all.Select(h => h.Source.TableId).Distinct(StringComparer.Ordinal).Take(MaxSample).ToArray();
        return details;
    }
}
