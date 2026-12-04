using Limiar.Engine.Cards;
using Limiar.Engine.Rng;

namespace Limiar.Engine.Hand;

/// <summary>
/// Dependências injetadas no motor (regra de ouro 2): RNG e baralho. Com a mesma fonte semeada,
/// o mesmo estado e o mesmo comando produzem exatamente o mesmo resultado.
/// </summary>
public sealed record EngineContext(IRandomSource Rng, IDeckProvider Deck)
{
    /// <summary>Contexto padrão: baralho embaralhado (Fisher-Yates) com a própria fonte <paramref name="rng"/>.</summary>
    public static EngineContext Create(IRandomSource rng) => new(rng, new ShuffledDeckProvider(rng));
}
