using System.Collections.Immutable;

namespace Limiar.Engine.Pots;

/// <summary>
/// Um pote (principal ou paralelo). <see cref="EligibleSeats"/> fica em ordem crescente de assento.
/// A igualdade compara o conteúdo de <see cref="EligibleSeats"/>, não a referência do array.
/// </summary>
public sealed record Pot(long Amount, ImmutableArray<int> EligibleSeats)
{
    public bool Equals(Pot? other) =>
        other is not null
        && Amount == other.Amount
        && EligibleSeats.AsSpan().SequenceEqual(other.EligibleSeats.AsSpan());

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Amount);
        foreach (var seat in EligibleSeats)
            hash.Add(seat);
        return hash.ToHashCode();
    }
}
