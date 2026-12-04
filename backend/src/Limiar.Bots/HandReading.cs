using System.Collections.Immutable;
using Limiar.Engine.Cards;
using Limiar.Engine.Projection;

namespace Limiar.Bots;

/// <summary>Estimativa de um oponente não desistente (01 §9.2 <c>Est_i</c> e <c>Beat_i</c>).</summary>
public sealed record OpponentEstimate(int Seat, int OpenSum, int HiddenCount, double Est, double Beat);

/// <summary>
/// Variáveis de 01 §9.2, calculadas <b>só</b> com o que a <see cref="SeatView"/> do bot mostra:
/// as próprias cartas e as cartas abertas dos outros. Carta fechada de outro assento não tem valor
/// na projeção (<see cref="HiddenCard"/>), então não há como usá-la.
/// </summary>
/// <param name="Total"><c>T</c>: soma das próprias cartas (iniciais + compradas).</param>
/// <param name="Unseen"><c>U</c>: contagem por valor do multiconjunto não visto.</param>
/// <param name="UnseenCount"><c>|U|</c>.</param>
/// <param name="UnseenSum"><c>ΣU</c>.</param>
/// <param name="BustCount">Cartas de <c>U</c> que estouram (<c>T + c &gt; L</c>); 0 se já estourado.</param>
/// <param name="PBust"><c>P_bust</c> (só definido para <c>T ≤ L</c>; 1 se já estourado ou <c>U</c> vazio).</param>
/// <param name="PNeg"><c>P_neg</c>: fração de −1 em <c>U</c>.</param>
/// <param name="Strength"><c>H</c>: 0 se estourado.</param>
public sealed record HandReading(
    int Limit,
    int Total,
    ImmutableSortedDictionary<int, int> Unseen,
    int UnseenCount,
    int UnseenSum,
    int BustCount,
    double PBust,
    double PNeg,
    double MeanU,
    ImmutableArray<OpponentEstimate> Opponents,
    double Strength)
{
    public bool Busted => Total > Limit;

    /// <summary>Algum oponente parece válido (<c>Est_i ≤ L</c>) e acima de <c>T</c> (linha de bônus das Compras, 01 §9.3).</summary>
    public bool AnyValidEstimateAbove => Opponents.Any(o => o.Est <= Limit && o.Est > Total);

    public static HandReading Read(SeatView view, StrengthWeights weights)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(weights);
        var you = view.You ?? throw new ArgumentException("A SeatView precisa ser de um assento que está na mão.", nameof(view));

        var limit = view.Limit;
        var unseen = DeckFactory.Composition.ToDictionary(c => (int)c.Value, c => c.Copies);

        var total = 0;
        foreach (var card in you.Cards)
        {
            var value = OwnValue(card);
            total += value;
            unseen[value]--;
        }

        var opponents = view.Players.Where(p => !p.IsYou).ToList();
        foreach (var p in opponents)
            foreach (var card in p.Cards.OfType<OpenCard>())
                unseen[card.Card.Value]--;

        if (unseen.Values.Any(n => n < 0))
            throw new ArgumentException("A SeatView mostra mais cartas de um valor do que o baralho tem (01 §2).", nameof(view));

        var count = unseen.Values.Sum();
        var sum = unseen.Sum(kv => kv.Key * kv.Value);
        var meanU = count == 0 ? 0.0 : (double)sum / count;
        var busted = total > limit;
        var bustCount = busted ? 0 : unseen.Where(kv => total + kv.Key > limit).Sum(kv => kv.Value);
        var pBust = busted || count == 0 ? 1.0 : (double)bustCount / count;
        var pNeg = count == 0 ? 0.0 : (double)unseen[-1] / count;

        var estimates = opponents
            .Where(p => !p.Folded)
            .Select(p =>
            {
                var openSum = p.Cards.OfType<OpenCard>().Sum(c => (int)c.Card.Value);
                var hidden = p.Cards.Count(c => c is not OpenCard);
                var est = openSum + hidden * meanU;
                return new OpponentEstimate(p.Seat, openSum, hidden, est, Beat(total, est, limit));
            })
            .ToImmutableArray();

        var strength = busted
            ? 0.0
            : weights.WeightTotalRatio * Math.Clamp((double)total / limit, 0.0, 1.0)
              + weights.WeightBeat * (estimates.IsEmpty ? 1.0 : estimates.Average(o => o.Beat));

        return new HandReading(limit, total, unseen.ToImmutableSortedDictionary(), count, sum, bustCount,
            pBust, pNeg, meanU, estimates, strength);
    }

    /// <summary><c>Beat_i</c>: 1 se <c>Est_i &gt; L</c>; senão 1 se <c>T &gt; Est_i</c>; 0,5 se <c>T == round(Est_i)</c>; senão 0.</summary>
    private static double Beat(int total, double est, int limit)
    {
        if (est > limit || total > est)
            return 1.0;
        return total == (int)Math.Round(est, MidpointRounding.AwayFromZero) ? 0.5 : 0.0;
    }

    private static int OwnValue(SeatCard card) => card switch
    {
        OwnClosedCard c => c.Card.Value,
        OpenCard c => c.Card.Value,
        _ => throw new ArgumentException("Carta própria sem valor na SeatView.", nameof(card)),
    };
}
