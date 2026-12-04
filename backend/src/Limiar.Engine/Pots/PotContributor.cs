namespace Limiar.Engine.Pots;

/// <summary>
/// Entrada do <see cref="PotBuilder"/>: o que um jogador colocou na mão (ante + apostas),
/// já descontada a aposta não paga (<c>01</c> §10).
/// </summary>
/// <param name="Seat">Assento (0..5).</param>
/// <param name="HandContrib">Total colocado na mão. Nunca negativo.</param>
/// <param name="Folded">Desistiu da mão: as fichas ficam no pote, mas ele não é elegível.</param>
/// <param name="AllIn">Está all-in: a contribuição dele define um nível de pote.</param>
public readonly record struct PotContributor(int Seat, long HandContrib, bool Folded, bool AllIn);
