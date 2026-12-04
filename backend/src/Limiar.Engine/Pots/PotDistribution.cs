using System.Collections.Immutable;

namespace Limiar.Engine.Pots;

/// <summary>Resultado de um pote: quem ganhou e quanto (base do evento <c>PotsAwarded</c> de <c>03</c> §3.6).</summary>
/// <param name="Index">Posição do pote (0 = principal).</param>
/// <param name="Winners">Vencedores na ordem de ação.</param>
public sealed record PotAward(int Index, long Amount, ImmutableArray<int> EligibleSeats, ImmutableArray<SeatAmount> Winners);

/// <summary>Resultado do <see cref="PotDistributor.Distribute"/>.</summary>
/// <param name="Awards">Um item por pote, na mesma ordem dos potes.</param>
/// <param name="Payouts">Total recebido por assento (só quem recebeu algo), em ordem crescente de assento.</param>
public sealed record PotDistribution(ImmutableArray<PotAward> Awards, ImmutableArray<SeatAmount> Payouts);
