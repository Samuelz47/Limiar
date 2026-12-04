namespace Limiar.Engine.Table;

/// <summary>
/// Parâmetros da sala que a mesa precisa (02 §2): ante e faixa de buy-in. Valores vêm do
/// <c>economy.json</c> pelo servidor; o engine só os recebe como dado.
/// </summary>
public sealed record TableConfig(long Ante, long MinBuyIn, long MaxBuyIn)
{
    internal void Validate()
    {
        if (Ante <= 0)
            throw new ArgumentOutOfRangeException(nameof(Ante), Ante, "Ante deve ser > 0.");
        if (MinBuyIn <= 0 || MinBuyIn > MaxBuyIn)
            throw new ArgumentException("Buy-in exige 0 < mínimo ≤ máximo.");
    }
}

/// <summary>Constantes de mesa (01 §7, §8; 03 §2.2).</summary>
public static class TableRules
{
    /// <summary>Estouros de tempo seguidos que removem o jogador (01 §7, D-008).</summary>
    public const int MaxAfkStrikes = 2;

    /// <summary>Janela da <c>RebuyOffer</c> para quem zerou (01 §8).</summary>
    public const long RebuyWindowMs = 10_000;

    /// <summary>Animação do showdown antes do pagamento (03 §2.2).</summary>
    public const long ShowdownMs = 3_000;

    /// <summary>Pagamento antes do <c>HandCleanup</c> (03 §2.2).</summary>
    public const long PayoutMs = 2_000;
}
