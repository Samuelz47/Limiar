using Limiar.Engine.Betting;
using Limiar.Engine.Projection;
using Limiar.Engine.Rng;

namespace Limiar.Bots;

/// <summary>
/// Entrada de <see cref="BotPolicy.Decide"/> (01 §9.1): exatamente o que um humano no assento recebe
/// (a <see cref="SeatView"/> filtrada e, no turno de aposta, o objeto <c>Legal</c> de 03 §3.5) + o perfil +
/// a fonte de aleatoriedade da decisão. Não há caminho daqui até a <c>HandState</c> (BOT-04).
/// </summary>
/// <param name="View">Projeção do assento do bot (<c>ViewerSeat</c> obrigatório).</param>
/// <param name="Legal">Ações legais do turno de aposta (o mesmo <c>legal</c> do <c>TurnStarted</c>); <c>null</c> fora dele.</param>
/// <param name="Random">Semeada com <see cref="BotSeed.Compute"/>(<c>handId</c>, <c>seat</c>, <c>turnId</c>, segredo) para ser reprodutível.</param>
public sealed record BotContext(SeatView View, LegalActions? Legal, BotProfile Profile, IRandomSource Random);
