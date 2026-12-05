using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Server.Projections;

namespace Limiar.Server.Tests.Projections;

/// <summary>PROJ-05 (04 B2, A2.3): <c>legal</c> depende só de fichas e apostas, nunca das cartas.</summary>
public sealed class LegalProjectionTests
{
    [Theory]
    [InlineData(101UL, 202UL)]
    [InlineData(3UL, 4UL)]
    [InlineData(77UL, 1_000_003UL)]
    public async Task PROJ_05_legal_is_byte_identical_with_different_cards_and_same_stacks_and_bets(ulong seedA, ulong seedB)
    {
        var (legalA, cardsA) = await PlayAsync(seedA);
        var (legalB, cardsB) = await PlayAsync(seedB);

        Assert.NotEqual(cardsA, cardsB); // cartas diferentes…
        Assert.True(legalA.Count >= 10, $"só {legalA.Count} turnos");
        Assert.Equal(legalA, legalB);    // …e o mesmo `legal`, byte a byte, turno a turno
    }

    /// <summary>
    /// Uma mão com 6 humanos de stacks iguais e o roteiro que não olha cartas. Devolve o JSON cru de cada `legal`
    /// recebido pelo jogador da vez (na ordem dos turnos) e as cartas distribuídas na ordem de ação.
    /// </summary>
    private static async Task<(List<string> Legal, List<int> Cards)> PlayAsync(ulong seed)
    {
        await using var t = new ProjectionTable(seed);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 3));

        var legal = t.HandFrames
            .Where(f => f.Type == EventTypes.TurnStarted && f.Recipient is FrameRecipient.Player)
            .Select(f => f.Envelope.GetProperty("payload").GetProperty("legal"))
            .Where(l => l.ValueKind == JsonValueKind.Object)
            .Select(l => l.GetRawText())
            .ToList();

                var order = t.HandEvents.OfType<HandStarted>().Single().Participants;
        var dealt = t.HandEvents.OfType<CardsDealt>().Single();
        var first = t.HandEvents.OfType<HandStarted>().Single().FirstToActSeat;
        var byPosition = dealt.Hands.OrderBy(h => (h.Seat - first + 6) % 6)
            .SelectMany(h => h.Cards.Select(c => (int)c.Value)).ToList();
        Assert.Equal(6, order.Length);
        return (legal, byPosition);
    }
}
