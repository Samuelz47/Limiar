namespace Limiar.Engine.Showdown;

/// <summary>Resultado de uma mão no showdown: soma <c>T</c> e número de cartas (01 §6).</summary>
public readonly record struct HandScore(int Total, int CardCount)
{
    public static HandScore From(IEnumerable<int> cardValues)
    {
        int total = 0, count = 0;
        foreach (var v in cardValues) { total += v; count++; }
        return new HandScore(total, count);
    }

    /// <summary>Estourada quando <c>T &gt; L</c>. Total negativo é válido.</summary>
    public bool IsBust(int limit) => Total > limit;
}
