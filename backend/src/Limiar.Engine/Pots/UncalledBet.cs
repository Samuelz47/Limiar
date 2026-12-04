namespace Limiar.Engine.Pots;

/// <summary>Aposta não paga (<c>01</c> §5.2): calculada no fim de cada rodada de apostas.</summary>
public static class UncalledBet
{
    /// <summary>
    /// Recebe a contribuição de cada jogador <b>nesta rodada</b> (<c>roundContrib</c>, inclusive de quem desistiu).
    /// Se o maior contribuinte colocou mais do que o segundo maior, devolve o assento dele e a diferença,
    /// que volta ao stack antes do <see cref="PotBuilder.Build"/>. Caso contrário, devolve <c>null</c>.
    /// </summary>
    public static SeatAmount? Compute(IReadOnlyList<SeatAmount> roundContribs)
    {
        ArgumentNullException.ThrowIfNull(roundContribs);

        SeatAmount? top = null;
        long second = 0;
        foreach (var c in roundContribs)
        {
            if (c.Amount < 0)
                throw new ArgumentException($"Contribuição negativa no assento {c.Seat}.", nameof(roundContribs));

            if (top is null || c.Amount > top.Value.Amount)
            {
                if (top is not null)
                    second = top.Value.Amount;
                top = c;
            }
            else if (c.Amount > second)
            {
                second = c.Amount;
            }
        }

        if (top is null || top.Value.Amount <= second)
            return null;

        return new SeatAmount(top.Value.Seat, top.Value.Amount - second);
    }
}
