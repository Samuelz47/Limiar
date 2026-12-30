using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Showdown;

namespace Limiar.Engine.Table;

/// <summary>
/// Showdown e Pagamento (01 §5 passos 9–10, §6, §10; 03 §2.2): ranking dos não desistentes, potes a
/// partir de <c>handContrib</c> e distribuição com ficha ímpar na ordem de ação. Função pura sobre uma
/// mão em <see cref="HandPhase.Showdown"/> ou <see cref="HandPhase.Payout"/> (W.O.).
/// </summary>
internal static class HandSettlement
{
    public sealed record Result(HandState Hand, ImmutableArray<DomainEvent> Events, ImmutableArray<SeatAmount> Stacks, bool ByForfeit);

    public static Result Settle(HandState hand)
    {
        if (hand.Phase is not (HandPhase.Showdown or HandPhase.Payout))
            throw new InvalidOperationException($"Liquidação exige Showdown ou Payout, não {hand.Phase}.");

        var order = hand.ActionOrder;
        var pots = PotBuilder.Build(order
            .Select(s => hand.Players[s])
            .Select(p => new PotContributor(p.Seat, p.HandContrib, p.Folded, p.AllIn))
            .ToList());

        var live = hand.PlayersInOrder.Where(p => !p.Folded).ToList();
        var byForfeit = live.Count == 1;
        var events = ImmutableArray.CreateBuilder<DomainEvent>();

        Dictionary<int, int> rankBySeat;
        if (byForfeit)
        {
            // W.O.: o vencedor não mostra cartas (D-010, PROJ-03).
            rankBySeat = new Dictionary<int, int> { [live[0].Seat] = 1 };
        }
        else
        {
            var scores = live.ToDictionary(p => p.Seat, p => HandScore.From(p.Initial.Concat(p.Hits).Select(c => (int)c.Value)));
            var distinct = scores.Values.Distinct().ToList();
            rankBySeat = scores.ToDictionary(
                kv => kv.Key,
                kv => 1 + distinct.Count(other => HandRanker.Compare(other, kv.Value, hand.Limit) > 0));

            events.Add(new ShowdownRevealed(hand.Limit, [.. live.Select(p =>
            {
                var score = scores[p.Seat];
                return new ShowdownHand(p.Seat, p.Initial, p.RevealedSlot!.Value, p.Hits,
                    score.Total, score.IsBust(hand.Limit), score.CardCount, rankBySeat[p.Seat]);
            })]));
        }

        var distribution = PotDistributor.Distribute(pots, rankBySeat, order);
        var paid = distribution.Payouts.ToDictionary(p => p.Seat, p => p.Amount);
        var stacks = order
            .Select(s => new SeatAmount(s, hand.Players[s].Stack + paid.GetValueOrDefault(s)))
            .ToImmutableArray();

        // Conservação (regra de ouro 6, INV-03): tudo o que entrou na mão sai para os stacks.
        if (stacks.Sum(s => s.Amount) != hand.TotalChips)
            throw new InvalidOperationException("Liquidação violou a conservação de fichas.");

        // Resumo por assento (D-305): vai no evento e fica na mão até a limpeza, para o snapshot.
        var results = hand.PlayersInOrder.Select(p => SeatResult.Of(p, distribution.Awards)).ToImmutableArray();
        events.Add(new PotsAwarded(byForfeit, distribution.Awards, stacks) { Results = results });

        var completed = hand with
        {
            Phase = HandPhase.Complete,
            Pots = pots,
            Results = results,
            BettingRound = null,
            Betting = null,
            ToActSeat = null,
            TurnDeadlineMs = 0,
        };
        return new Result(completed, events.ToImmutable(), stacks, byForfeit);
    }
}
