using System.Collections.Immutable;
using Limiar.Bots;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;

namespace Limiar.Simulator;

/// <summary>Acumuladores por perfil (04 B3.3 <c>byProfile</c>).</summary>
public sealed class ProfileStats
{
    public long HandsPlayed;
    public long Wins;
    public long Net;
    public long Folds;
    public long Hits;
    public long Stays;
    public long Showdowns;
    public long BustsAtShowdown;
}

/// <summary>Acumuladores do relatório (04 B3.3). Só inteiros: os números em ponto flutuante saem no fim.</summary>
public sealed class Stats
{
    public SortedDictionary<BotProfile, ProfileStats> ByProfile { get; } = new()
    {
        [BotProfile.Conservative] = new(),
        [BotProfile.Aggressive] = new(),
        [BotProfile.Bluffer] = new(),
    };

    public long Hands;
    public long Showdowns;
    public long Forfeits;
    public long PotTotal;
    public long SidePotHands;
    public long AllBusted;
    public long DeckExhausted;
    public long Turns;
    public long BotFallbacks;
    public long BotCommands;
    public long AfkTimeouts;
    public long AfkRemovals;
    public long Leaves;
    public long BrokeRemovals;
    public long Rebuys;
    public long Seated;
    public long ForfeitsMidHand;
    public SortedDictionary<int, long> Limits { get; } = new();

    /// <summary>Uma mão terminou: soma o que os eventos e o estado final dizem.</summary>
    public void RecordHand(HandState hand, IReadOnlyList<DomainEvent> events, HandLedger ledger,
        IReadOnlyDictionary<int, BotProfile> profiles)
    {
        Hands++;
        Limits[hand.Limit] = Limits.GetValueOrDefault(hand.Limit) + 1;
        PotTotal += hand.Players.Values.Sum(p => p.HandContrib);
        Turns += events.OfType<TurnStarted>().Count();
        if (events.OfType<HitPhaseEnded>().Any(e => e.Reason == HitPhaseEndReason.DeckEmpty))
            DeckExhausted++;

        var showdown = events.OfType<ShowdownRevealed>().SingleOrDefault();
        var paid = events.OfType<PotsAwarded>().Single();
        if (showdown is not null)
        {
            Showdowns++;
            if (showdown.Hands.All(x => x.Busted))
                AllBusted++;
        }
        if (paid.ByForfeit)
            Forfeits++;
        if (paid.Pots.Length > 1)
            SidePotHands++;

        var final = paid.Stacks.ToDictionary(s => s.Seat, s => s.Amount);
        var winners = paid.Pots.SelectMany(p => p.Winners).Where(w => w.Amount > 0).Select(w => w.Seat).ToHashSet();
        foreach (var (seat, start) in ledger.StartStacks)
        {
            var s = ByProfile[profiles[seat]];
            s.HandsPlayed++;
            s.Net += final[seat] + ledger.Removed.GetValueOrDefault(seat) - start;
            if (winners.Contains(seat)) s.Wins++;
            if (hand.Players[seat].Folded) s.Folds++;
        }

        foreach (var e in events)
        {
            switch (e)
            {
                case PlayerHit h: ByProfile[profiles[h.Seat]].Hits++; break;
                case PlayerStayed st: ByProfile[profiles[st.Seat]].Stays++; break;
            }
        }

        if (showdown is not null)
        {
            foreach (var h in showdown.Hands)
            {
                var s = ByProfile[profiles[h.Seat]];
                s.Showdowns++;
                if (h.Busted) s.BustsAtShowdown++;
            }
        }
    }

    public void RecordTableEvents(ImmutableArray<DomainEvent> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case PlayerSeated: Seated++; break;
                case PlayerRebought: Rebuys++; break;
                case PlayerForfeited: ForfeitsMidHand++; break;
                case PlayerRemoved { Reason: RemovalReason.Afk }: AfkRemovals++; break;
                case PlayerRemoved { Reason: RemovalReason.Left }: Leaves++; break;
                case PlayerRemoved { Reason: RemovalReason.Broke }: BrokeRemovals++; break;
            }
        }
    }
}
