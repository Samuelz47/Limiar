using System.Text.Json;
using Limiar.Bots;
using Limiar.Engine.Cards;

namespace Limiar.Server.Security.Jobs;

/// <summary>A fichou diante da aposta de B (B era o último a aumentar a rodada), com a força que A tinha naquele instante.</summary>
public readonly record struct FoldToAggressor(Guid Folder, Guid Aggressor, double Strength, bool Auto);

/// <summary>
/// O que os jobs de 04 A5 precisam de uma mão do <c>hand_history</c>, reduzido a ids de conta (M4-T13). Bots ficam de fora
/// de tudo: fichas de bot são da banca, e colusão/farming só tem sentido entre contas. Pequeno de propósito: o job lê 7 dias
/// de mãos e guarda só isto (03 §7, orçamento de memória).
/// </summary>
/// <param name="Humans">Contas participantes da mão.</param>
/// <param name="Folds">Folds de humano diante da aposta de outro humano (base do chip dumping).</param>
/// <param name="Aggressions">Pares (sem ordem, menor id primeiro) em que um aumentou com o outro ainda na mão (base do soft play).</param>
/// <param name="AfkRemoved">Contas removidas por AFK nesta mão (2º estouro de tempo, 01 §7).</param>
/// <param name="AfkPotWinners">Contas que levaram pote numa mão encerrada por W.O. em que alguém saiu por tempo (fold automático ou remoção AFK).</param>
public sealed record HandFacts(
    Guid HandId,
    DateTimeOffset EndedAt,
    IReadOnlyList<Guid> Humans,
    IReadOnlyList<FoldToAggressor> Folds,
    IReadOnlySet<(Guid, Guid)> Aggressions,
    IReadOnlySet<Guid> AfkRemoved,
    IReadOnlySet<Guid> AfkPotWinners)
{
    public static (Guid, Guid) Pair(Guid a, Guid b) => a.CompareTo(b) <= 0 ? (a, b) : (b, a);
}

/// <summary>
/// Lê o <c>summary</c> de uma mão (o JSON do <c>HandHistorySink</c>: <c>seats</c> + eventos de domínio em ordem) e devolve os
/// <see cref="HandFacts"/>. Puro e determinístico. Mão sem <c>seats</c> (gravada antes da M4-T13) ou sem nenhuma conta
/// devolve <c>null</c>: não dá para atribuir a ninguém.
/// </summary>
public static class HandSummaryAnalyzer
{
    private const int MaxAfkStrikes = 2; // 01 §7 (TableRules.MaxAfkStrikes)

    public static HandFacts? Analyze(Guid handId, DateTimeOffset endedAt, int limit, string summaryJson, StrengthWeights weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        using var doc = JsonDocument.Parse(summaryJson);
        var root = doc.RootElement;
        if (!root.TryGetProperty("seats", out var seatsEl) || seatsEl.ValueKind != JsonValueKind.Array) return null;

        var users = new Dictionary<int, Guid>();
        foreach (var s in seatsEl.EnumerateArray())
            if (!Bool(s, "bot") && Str(s, "userId") is { } id && Guid.TryParse(id, out var g))
                users[Int(s, "seat")] = g;
        if (users.Count == 0) return null;

        var dealt = new Dictionary<int, List<int>>();
        var open = new Dictionary<int, List<int>>(); // cartas abertas por assento (revelada + compradas)
        var participants = new List<int>();
        var folded = new HashSet<int>();
        var folds = new List<FoldToAggressor>();
        var aggressions = new HashSet<(Guid, Guid)>();
        var afkRemoved = new HashSet<Guid>();
        var afkPotWinners = new HashSet<Guid>();
        var anyTimeoutExit = false;
        long currentBet = 0;
        int? aggressor = null;

        if (!root.TryGetProperty("events", out var events)) return null;
        foreach (var ev in events.EnumerateArray())
        {
            var data = ev.GetProperty("data");
            switch (Str(ev, "type"))
            {
                case "HandStarted":
                    participants.AddRange(data.GetProperty("participants").EnumerateArray().Select(p => p.GetInt32()));
                    break;
                case "LimitRolled":
                    limit = Int(data, "limit");
                    break;
                case "CardsDealt":
                    foreach (var h in data.GetProperty("hands").EnumerateArray())
                        dealt[Int(h, "seat")] = [.. h.GetProperty("cards").EnumerateArray().Select(CardValue)];
                    break;
                case "CardsRevealed":
                    foreach (var r in data.GetProperty("reveals").EnumerateArray())
                        Add(open, Int(r, "seat"), CardValue(r.GetProperty("card")));
                    break;
                case "PlayerHit":
                    Add(open, Int(data, "seat"), CardValue(data.GetProperty("card")));
                    break;
                case "BettingRoundEnded":
                    currentBet = 0;
                    aggressor = null;
                    break;
                case "BetPlaced":
                {
                    var seat = Int(data, "seat");
                    var action = Str(data, "action");
                    var bet = data.GetProperty("currentBet").GetInt64();
                    if (action == "Fold")
                    {
                        var auto = Bool(data, "auto");
                        anyTimeoutExit |= auto;
                        if (aggressor is { } b && b != seat && users.TryGetValue(seat, out var ua) && users.TryGetValue(b, out var ub))
                            folds.Add(new FoldToAggressor(ua, ub, Strength(seat, limit, dealt, open, participants, folded, weights), auto));
                        folded.Add(seat);
                    }
                    else if (action is "Bet" or "Raise" or "AllIn" && bet > currentBet)
                    {
                        aggressor = seat;
                        if (users.TryGetValue(seat, out var ua))
                            foreach (var other in participants)
                                if (other != seat && !folded.Contains(other) && users.TryGetValue(other, out var uo))
                                    aggressions.Add(HandFacts.Pair(ua, uo));
                    }
                    currentBet = Math.Max(currentBet, bet);
                    break;
                }
                case "PlayerForfeited":
                    folded.Add(Int(data, "seat"));
                    break;
                case "AfkStrikeChanged":
                    if (Int(data, "strikes") >= MaxAfkStrikes) MarkAfk(Int(data, "seat"));
                    break;
                case "PlayerRemoved":
                    if (Str(data, "reason") == "Afk") MarkAfk(Int(data, "seat"));
                    break;
                case "PotsAwarded":
                    if (Bool(data, "byForfeit") && anyTimeoutExit)
                        foreach (var pot in data.GetProperty("pots").EnumerateArray())
                            foreach (var w in pot.GetProperty("winners").EnumerateArray())
                                if (users.TryGetValue(Int(w, "seat"), out var uw) && !afkRemoved.Contains(uw))
                                    afkPotWinners.Add(uw);
                    break;
            }
        }

        void MarkAfk(int seat)
        {
            anyTimeoutExit = true;
            if (users.TryGetValue(seat, out var u)) afkRemoved.Add(u);
        }

        var humans = participants.Where(users.ContainsKey).Select(s => users[s]).Distinct().ToList();
        if (humans.Count == 0) return null;
        return new HandFacts(handId, endedAt, humans, folds, aggressions, afkRemoved, afkPotWinners);
    }

    /// <summary>
    /// <c>H_estimado</c> do assento no instante do fold: a fórmula <c>H</c> de 01 §9.2 com o que <b>o próprio jogador</b> via
    /// (as 3 fechadas dele, as compradas, e as abertas dos outros). É o "showdown hipotético" de 04 A5: o quanto a mão que ele
    /// largou parecia forte para ele. Mesma conta do <c>HandReading</c> dos bots, sem precisar de uma <c>SeatView</c>.
    /// </summary>
    internal static double Strength(int seat, int limit, IReadOnlyDictionary<int, List<int>> dealt,
        IReadOnlyDictionary<int, List<int>> open, IReadOnlyList<int> participants, IReadOnlySet<int> folded, StrengthWeights weights)
    {
        if (limit <= 0 || !dealt.TryGetValue(seat, out var own)) return 0;
        var mine = new List<int>(own);
        var myOpen = open.TryGetValue(seat, out var o) ? o : [];
        // A revelada já está entre as 3 fechadas; as compradas vêm depois dela na lista de abertas.
        mine.AddRange(myOpen.Skip(1));
        var total = mine.Sum();
        if (total > limit) return 0;

        var unseen = DeckFactory.Composition.ToDictionary(c => (int)c.Value, c => c.Copies);
        foreach (var v in mine) unseen[v]--;
        foreach (var (s, cards) in open)
            if (s != seat)
                foreach (var v in cards) unseen[v]--;
        var count = unseen.Values.Sum(n => Math.Max(0, n));
        var meanU = count == 0 ? 0.0 : (double)unseen.Sum(kv => kv.Key * Math.Max(0, kv.Value)) / count;

        var beats = participants
            .Where(p => p != seat && !folded.Contains(p))
            .Select(p =>
            {
                var cards = open.TryGetValue(p, out var c) ? c : [];
                var hidden = Math.Max(0, 3 - Math.Min(1, cards.Count)); // 3 iniciais, 1 revelada
                var est = cards.Sum() + hidden * meanU;
                if (est > limit || total > est) return 1.0;
                return total == (int)Math.Round(est, MidpointRounding.AwayFromZero) ? 0.5 : 0.0;
            })
            .ToList();

        return weights.WeightTotalRatio * Math.Clamp((double)total / limit, 0.0, 1.0)
               + weights.WeightBeat * (beats.Count == 0 ? 1.0 : beats.Average());
    }

    private static void Add(Dictionary<int, List<int>> map, int seat, int value)
    {
        if (!map.TryGetValue(seat, out var list)) map[seat] = list = [];
        list.Add(value);
    }

    private static int CardValue(JsonElement card) => card.GetProperty("value").GetInt32();
    private static int Int(JsonElement e, string name) => e.GetProperty(name).GetInt32();
    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
