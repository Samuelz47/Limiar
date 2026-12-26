using System.Collections.Immutable;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Pots;
using Limiar.Engine.Table;
using Limiar.Server.Persistence;
using Limiar.Server.Security.Jobs;

namespace Limiar.Server.Tests.Security.Jobs;

/// <summary>
/// Fixtures sintéticos dos jobs de 04 A5 (M4-T13): mãos de 2 jogadores montadas com eventos de domínio reais e serializadas
/// pelo mesmo <see cref="HandHistorySink.SerializeSummary"/> que grava o <c>hand_history</c> em produção. Assento 0 = A,
/// assento 1 = B; limite 10.
/// </summary>
internal static class SyntheticHands
{
    public const int Limit = 10;
    public static readonly StrengthWeights Weights = new(0.4, 0.6); // 01 §9.2

    /// <summary>Mão forte de A: 7+2+1 = 10 = L (H_estimado = 1,0 contra a abertura 1 de B).</summary>
    public static readonly sbyte[] Strong = [7, 2, 1];
    /// <summary>Mão fraca de A: 1+1−1 = 1 (H_estimado ≈ 0,04).</summary>
    public static readonly sbyte[] Weak = [1, 1, -1];
    private static readonly sbyte[] BCards = [1, -1, 1];

    /// <summary>B aposta, A fica com <paramref name="aCards"/> e fold (voluntário ou por tempo). B leva o pote por W.O.</summary>
    public static string BBetsAFolds(Guid hand, string? a, string? b, sbyte[] aCards, bool aIsBot = false, bool bIsBot = false,
        bool autoFold = false, bool afkRemoved = false)
    {
        var events = new List<DomainEvent>(Prelude(hand, aCards))
        {
            new BetPlaced(1, BetAction.Bet, 50, 50, 940, 50, 70, false),
            new BetPlaced(0, BetAction.Fold, 0, 0, 990, 50, 70, autoFold),
        };
        if (autoFold) events.Add(new AutoActionTaken(0, "timeout"));
        if (afkRemoved) events.Add(new AfkStrikeChanged(0, 2));
        events.AddRange(Ending(hand, byForfeit: true, winner: 1));
        return Serialize(hand, [new(0, a, aIsBot), new(1, b, bIsBot)], events);
    }

    /// <summary>Os dois só dão check nas duas rodadas e vão ao showdown (B vence). Ninguém aumenta.</summary>
    public static string BothCheck(Guid hand, string a, string b)
    {
        var events = new List<DomainEvent>(Prelude(hand, Weak))
        {
            new BetPlaced(0, BetAction.Check, 0, 0, 990, 0, 20, false),
            new BetPlaced(1, BetAction.Check, 0, 0, 990, 0, 20, false),
            new BettingRoundEnded(1, [], [new Pot(20, [0, 1])], false),
            new PlayerStayed(0, false),
            new PlayerStayed(1, false),
            new BetPlaced(0, BetAction.Check, 0, 0, 990, 0, 20, false),
            new BetPlaced(1, BetAction.Check, 0, 0, 990, 0, 20, false),
            new BettingRoundEnded(2, [], [new Pot(20, [0, 1])], false),
        };
        events.AddRange(Ending(hand, byForfeit: false, winner: 1));
        return Serialize(hand, [new(0, a, false), new(1, b, false)], events);
    }

    /// <summary>A aposta, B paga, showdown (B vence): um aumentou contra o outro.</summary>
    public static string ABetsBCalls(Guid hand, string a, string b)
    {
        var events = new List<DomainEvent>(Prelude(hand, Weak))
        {
            new BetPlaced(0, BetAction.Bet, 20, 20, 970, 20, 40, false),
            new BetPlaced(1, BetAction.Call, 20, 20, 970, 20, 60, false),
            new BettingRoundEnded(1, [], [new Pot(60, [0, 1])], false),
        };
        events.AddRange(Ending(hand, byForfeit: false, winner: 1));
        return Serialize(hand, [new(0, a, false), new(1, b, false)], events);
    }

    public static HandFacts Facts(Guid hand, string summary, DateTimeOffset endedAt) =>
        HandSummaryAnalyzer.Analyze(hand, endedAt, Limit, summary, Weights)
        ?? throw new InvalidOperationException("mão sem conta");

    private static IEnumerable<DomainEvent> Prelude(Guid hand, sbyte[] aCards) =>
    [
        new HandStarted(hand, 1, 0, 0, 10, [0, 1], 35),
        new AntesPosted([new AntePost(0, 10, false, 990), new AntePost(1, 10, false, 990)]),
        new LimitRolled(Limit),
        new CardsDealt([new DealtHand(0, [.. aCards.Select(v => new Card(v))]), new DealtHand(1, [.. BCards.Select(v => new Card(v))])], 29),
        new RevealPhaseStarted(1, 0),
        new CardsRevealed([new Reveal(0, 2, new Card(aCards[2]), false), new Reveal(1, 0, new Card(BCards[0]), false)]),
    ];

    private static IEnumerable<DomainEvent> Ending(Guid hand, bool byForfeit, int winner) =>
    [
        new PotsAwarded(byForfeit, [new PotAward(0, 70, [0, 1], [new SeatAmount(winner, 70)])],
            [new SeatAmount(0, 990), new SeatAmount(1, 1010)]),
        new HandEnded(hand, 0),
    ];

    private static string Serialize(Guid hand, HandHistorySeat[] seats, List<DomainEvent> events)
    {
        var started = (HandStarted)events[0];
        _ = hand;
        return HandHistorySink.SerializeSummary(started, seats, events.Select((e, i) => (e, (long)i + 1)));
    }
}
