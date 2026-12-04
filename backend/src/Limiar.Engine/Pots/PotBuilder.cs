using System.Collections.Immutable;

namespace Limiar.Engine.Pots;

/// <summary><c>BuildPots</c> de <c>01</c> §10: pote principal + paralelos por nível de all-in.</summary>
public static class PotBuilder
{
    /// <summary>
    /// Monta os potes a partir de <c>handContrib</c> de todos os jogadores da mão (inclusive desistentes),
    /// depois da devolução da aposta não paga. <c>pots[0]</c> é o principal.
    /// Garante <c>Σ pots.amount == Σ handContrib</c> (INV-03).
    /// </summary>
    /// <exception cref="ArgumentException">Assento repetido ou contribuição negativa.</exception>
    /// <exception cref="InvalidOperationException">Há fichas e nenhum jogador elegível (todos desistiram).</exception>
    public static ImmutableArray<Pot> Build(IReadOnlyList<PotContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        Validate(contributors);

        if (contributors.Count == 0)
            return ImmutableArray<Pot>.Empty;

        var maxLevel = contributors.Max(p => p.HandContrib);
        var levels = contributors
            .Where(p => p.AllIn && !p.Folded)
            .Select(p => p.HandContrib)
            .Append(maxLevel)
            .Distinct()
            .Order()
            .ToList();

        var pots = new List<Pot>();
        long prev = 0;
        foreach (var level in levels)
        {
            long amount = 0;
            foreach (var p in contributors)
                amount += Math.Min(p.HandContrib, level) - Math.Min(p.HandContrib, prev);

            var eligible = contributors
                .Where(p => !p.Folded && p.HandContrib >= level)
                .Select(p => p.Seat)
                .Order()
                .ToImmutableArray();

            if (amount > 0)
            {
                if (eligible.IsEmpty)
                {
                    // Defensivo (01 §10): não deve ocorrer depois da devolução da aposta não paga.
                    if (pots.Count == 0)
                        throw new InvalidOperationException("Há fichas na mão e nenhum jogador elegível.");
                    pots[^1] = pots[^1] with { Amount = pots[^1].Amount + amount };
                }
                else
                {
                    pots.Add(new Pot(amount, eligible));
                }
            }

            prev = level;
        }

        return MergeConsecutive(pots);
    }

    /// <summary>Mescla potes consecutivos com o mesmo conjunto de elegíveis, somando os valores.</summary>
    public static ImmutableArray<Pot> MergeConsecutive(IReadOnlyList<Pot> pots)
    {
        ArgumentNullException.ThrowIfNull(pots);

        var merged = ImmutableArray.CreateBuilder<Pot>(pots.Count);
        foreach (var pot in pots)
        {
            if (merged.Count > 0 && merged[^1].EligibleSeats.AsSpan().SequenceEqual(pot.EligibleSeats.AsSpan()))
                merged[^1] = merged[^1] with { Amount = merged[^1].Amount + pot.Amount };
            else
                merged.Add(pot);
        }

        return merged.ToImmutable();
    }

    private static void Validate(IReadOnlyList<PotContributor> contributors)
    {
        var seen = new HashSet<int>();
        foreach (var p in contributors)
        {
            if (p.HandContrib < 0)
                throw new ArgumentException($"Contribuição negativa no assento {p.Seat}.", nameof(contributors));
            if (!seen.Add(p.Seat))
                throw new ArgumentException($"Assento {p.Seat} repetido.", nameof(contributors));
        }
    }
}
