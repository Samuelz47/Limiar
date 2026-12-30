using System.Collections.Immutable;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Table;

/// <summary>Desfecho de um participante, só para apresentação (01 §10, D-305). Ganhar um pote não implica lucro.</summary>
public enum SeatOutcome
{
    /// <summary>Venceu ao menos um pote sozinho.</summary>
    Win,

    /// <summary>Só ganhou em divisão.</summary>
    Split,

    /// <summary>Foi até o fim e não ganhou nada.</summary>
    Loss,

    /// <summary>Desistiu ou saiu durante a mão.</summary>
    Fold,
}

/// <summary>
/// Resumo público de um participante, congelado na liquidação (01 §10, D-305, CASH-06). Só fichas, nunca cartas.
/// </summary>
/// <param name="Contributed">Contribuição efetiva, depois das devoluções.</param>
/// <param name="Received">Recebido em todos os potes, com as fichas ímpares.</param>
/// <param name="StackBeforePayout">Stack logo antes dos prêmios; somado a <paramref name="Received"/>, dá o stack final.</param>
public sealed record SeatResult(int Seat, long Contributed, long Received, long StackBeforePayout, SeatOutcome Outcome)
{
    /// <summary>Variação da mão, com sinal. A soma dos participantes é zero.</summary>
    public long Net => Received - Contributed;

    internal static SeatResult Of(PlayerHand player, ImmutableArray<PotAward> awards)
    {
        long received = 0;
        var alone = false;
        foreach (var award in awards)
            foreach (var winner in award.Winners)
                if (winner.Seat == player.Seat)
                {
                    received += winner.Amount;
                    alone |= award.Winners.Length == 1;
                }

        var outcome = player.Folded ? SeatOutcome.Fold
            : alone ? SeatOutcome.Win
            : received > 0 ? SeatOutcome.Split
            : SeatOutcome.Loss;
        return new SeatResult(player.Seat, player.HandContrib, received, player.Stack, outcome);
    }
}
