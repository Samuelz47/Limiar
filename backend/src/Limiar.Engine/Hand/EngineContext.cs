using Limiar.Engine.Cards;
using Limiar.Engine.Rng;

namespace Limiar.Engine.Hand;

/// <summary>
/// Dependências injetadas no motor (regra de ouro 2): RNG, baralho e relógio. Com a mesma fonte
/// semeada e o mesmo <c>NowMs</c>, o mesmo estado e o mesmo comando produzem exatamente o mesmo resultado.
/// <c>NowMs</c> é o relógio do servidor (epoch ms UTC) no momento do comando; os prazos dos turnos
/// abertos por <c>Apply</c> são <c>NowMs + TurnTimeoutMs</c>. O motor nunca lê o relógio sozinho.
/// </summary>
public sealed record EngineContext(IRandomSource Rng, IDeckProvider Deck, long NowMs = 0)
{
    /// <summary>Contexto padrão: baralho embaralhado (Fisher-Yates) com a própria fonte <paramref name="rng"/>.</summary>
    public static EngineContext Create(IRandomSource rng, long nowMs = 0) => new(rng, new ShuffledDeckProvider(rng), nowMs);
}
