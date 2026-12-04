using System.Collections.Immutable;

namespace Limiar.Engine.Pots;

/// <summary><c>Distribute</c> de <c>01</c> §10: paga cada pote aos melhores elegíveis, com ficha ímpar na ordem de ação.</summary>
public static class PotDistributor
{
    /// <summary>
    /// Distribui os potes. Garante <c>Σ pagamentos == Σ pots.amount</c> (INV-03).
    /// </summary>
    /// <param name="pots">Saída do <see cref="PotBuilder.Build"/>.</param>
    /// <param name="rankBySeat">
    /// Posição de cada jogador no ranking do showdown (<c>01</c> §6): <b>menor = melhor</b>, empate = mesmo valor.
    /// Precisa conter todo assento elegível a algum pote. O ranking é aplicado por pote, só entre os elegíveis dele.
    /// </param>
    /// <param name="actionOrder">Assentos na ordem de ação (o primeiro após o botão primeiro). Decide a ficha ímpar.</param>
    /// <exception cref="ArgumentException">Pote inválido, assento elegível sem ranking ou fora da ordem de ação.</exception>
    public static PotDistribution Distribute(
        IReadOnlyList<Pot> pots,
        IReadOnlyDictionary<int, int> rankBySeat,
        IReadOnlyList<int> actionOrder)
    {
        ArgumentNullException.ThrowIfNull(pots);
        ArgumentNullException.ThrowIfNull(rankBySeat);
        ArgumentNullException.ThrowIfNull(actionOrder);

        var orderIndex = new Dictionary<int, int>();
        for (var i = 0; i < actionOrder.Count; i++)
        {
            if (!orderIndex.TryAdd(actionOrder[i], i))
                throw new ArgumentException($"Assento {actionOrder[i]} repetido na ordem de ação.", nameof(actionOrder));
        }

        var awards = ImmutableArray.CreateBuilder<PotAward>(pots.Count);
        var totals = new SortedDictionary<int, long>();

        for (var index = 0; index < pots.Count; index++)
        {
            var pot = pots[index];
            if (pot.Amount <= 0 || pot.EligibleSeats.IsDefaultOrEmpty)
                throw new ArgumentException($"Pote {index} sem valor ou sem elegíveis.", nameof(pots));

            foreach (var seat in pot.EligibleSeats)
            {
                if (!rankBySeat.ContainsKey(seat))
                    throw new ArgumentException($"Assento elegível {seat} sem posição no ranking.", nameof(rankBySeat));
                if (!orderIndex.ContainsKey(seat))
                    throw new ArgumentException($"Assento elegível {seat} fora da ordem de ação.", nameof(actionOrder));
            }

            var bestRank = pot.EligibleSeats.Min(s => rankBySeat[s]);
            var best = pot.EligibleSeats
                .Where(s => rankBySeat[s] == bestRank)
                .OrderBy(s => orderIndex[s])
                .ToList();

            var share = pot.Amount / best.Count;
            var rest = pot.Amount % best.Count;

            var winners = ImmutableArray.CreateBuilder<SeatAmount>(best.Count);
            for (var i = 0; i < best.Count; i++)
            {
                var amount = share + (i < rest ? 1 : 0);
                winners.Add(new SeatAmount(best[i], amount));
                totals[best[i]] = totals.GetValueOrDefault(best[i]) + amount;
            }

            awards.Add(new PotAward(index, pot.Amount, pot.EligibleSeats, winners.MoveToImmutable()));
        }

        var payouts = totals.Select(kv => new SeatAmount(kv.Key, kv.Value)).ToImmutableArray();
        return new PotDistribution(awards.MoveToImmutable(), payouts);
    }
}
