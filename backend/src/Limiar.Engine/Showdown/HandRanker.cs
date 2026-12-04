namespace Limiar.Engine.Showdown;

/// <summary>Ordenação de mãos conforme 01 §6. Função pura.</summary>
public static class HandRanker
{
    /// <summary>Positivo se <paramref name="a"/> é melhor que <paramref name="b"/>; 0 se empate total.</summary>
    public static int Compare(HandScore a, HandScore b, int limit)
    {
        bool aValid = !a.IsBust(limit), bValid = !b.IsBust(limit);
        if (aValid != bValid) return aValid ? 1 : -1;       // válida > estourada
        if (a.Total != b.Total) return a.Total > b.Total ? 1 : -1; // maior T (também entre estouradas, D-004)
        if (a.CardCount != b.CardCount) return a.CardCount > b.CardCount ? 1 : -1; // mais cartas
        return 0;
    }

    /// <summary>
    /// Vencedores entre os elegíveis de um pote, preservando a ordem de entrada
    /// (passe em ordem de ação, para a regra da ficha ímpar). Vazio se não houver elegíveis.
    /// </summary>
    public static IReadOnlyList<int> Winners(IReadOnlyList<(int Seat, HandScore Score)> eligible, int limit)
    {
        if (eligible.Count == 0) return Array.Empty<int>();
        var best = eligible[0].Score;
        foreach (var e in eligible)
            if (Compare(e.Score, best, limit) > 0) best = e.Score;
        return eligible.Where(e => Compare(e.Score, best, limit) == 0).Select(e => e.Seat).ToList();
    }
}
