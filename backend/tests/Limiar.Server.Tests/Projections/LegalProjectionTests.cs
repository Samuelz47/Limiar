using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Projections;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// PROJ-05 (04 B2, A2.3): <c>legal</c> depende só de fichas e apostas, nunca das cartas. E o <c>Legal</c> de
/// apostas no fio (03 §3.5, D-024): <c>null</c> do engine sai como <c>null</c>, nunca como <c>0</c>.
/// </summary>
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
    /// BET-05 (01 §5.2) projetado (D-024): depois de um all-in incompleto, quem já agiu só pode pagar ou desistir. O
    /// <c>TurnStarted</c> e o snapshot dele trazem <c>allInAmount: null</c> (e <c>minRaiseTo</c>/<c>maxRaiseTo</c>
    /// <c>null</c>), nunca <c>0</c>; quem ainda não agiu recebe o all-in preenchido.
    /// </summary>
    [Fact]
    public async Task BET_05_closed_action_projects_allInAmount_null()
    {
        const ulong seed = 59;
        int[] order;
        await using (var probe = new ProjectionTable(seed))
        {
            await probe.SeatHumansAsync(4, 1000);
            order = [.. probe.State.Hand!.ActionOrder];
        }

        // O 3º a agir tem 200 (190 depois do ante): o all-in dele aumenta só 90 sobre a aposta de 100 (< 100).
        await using var t = new ProjectionTable(seed);
        for (var seat = 0; seat < 4; seat++)
            await t.SeatHumanAsync(seat, seat == order[2] ? 200 : 1000);
        Assert.Equal(order, t.State.Hand!.ActionOrder);

        var script = new HandScript(
            seat => seat % 3,
            (round, i, legal) => (round, i) switch
            {
                (1, 0) => (Engine.Betting.BetAction.Bet, 100),
                (1, 2) => (Engine.Betting.BetAction.AllIn, null),
                _ => legal.CanCheck ? (Engine.Betting.BetAction.Check, null) : (Engine.Betting.BetAction.Call, null),
            },
            hits => hits == 0);

        string? closedSnapshot = null;
        await t.PlayHandAsync(script, async state =>
        {
            if (state.Hand is { Phase: HandPhase.Betting, ToActSeat: { } toAct } hand
                && BettingRules.Legal(hand, toAct) is { AllInAmount: null })
            {
                var snap = await t.SnapshotAsync(toAct);
                FrameChecks.AssertAll(snap, t.Connections.Single(c => c.Seat == toAct));
                closedSnapshot ??= snap.Envelope.GetProperty("payload").GetProperty("turn").GetProperty("legal").GetRawText();
            }
        });

        var allIn = t.HandEvents.OfType<BetPlaced>().Single(b => b.Action == Engine.Betting.BetAction.AllIn);
        Assert.Equal((order[2], 190L), (allIn.Seat, allIn.ChipsAdded));

        const string closed = """{"canCheck":false,"callAmount":90,"canFold":true,"minBet":null,"minRaiseTo":null,"maxRaiseTo":null,"allInAmount":null,"halfPotTo":null,"potTo":null}""";
        var ownTurns = t.HandFrames
            .Where(f => f.Type == EventTypes.TurnStarted && f.Recipient is FrameRecipient.Player)
            .Select(f => (Seat: ((FrameRecipient.Player)f.Recipient).Seat, Legal: f.Envelope.GetProperty("payload").GetProperty("legal")))
            .Where(x => x.Legal.ValueKind == JsonValueKind.Object && x.Legal.TryGetProperty("canCheck", out _))
            .ToList();

        // Quem já tinha agido (1º e 2º) volta com a ação fechada: só call/fold, allInAmount null.
        Assert.Equal([order[0], order[1]], ownTurns.Where(x => x.Legal.GetRawText() == closed).Select(x => x.Seat));
        Assert.Equal(closed, closedSnapshot);
        // Quem ainda não agiu (4º) pode aumentar e tem o all-in preenchido.
        Assert.Contains(ownTurns, x => x.Seat == order[3]
            && x.Legal.GetProperty("allInAmount").ValueKind == JsonValueKind.Number
            && x.Legal.GetProperty("minRaiseTo").ValueKind == JsonValueKind.Number);
        // allInAmount sempre presente; nunca 0 em frame nenhum.
        Assert.All(ownTurns, x => Assert.True(x.Legal.TryGetProperty("allInAmount", out _)));
        Assert.DoesNotContain(t.Frames, f => f.Json.Contains("\"allInAmount\":0", StringComparison.Ordinal));
        foreach (var c in t.Connections)
            foreach (var f in t.FramesFor(c))
                FrameChecks.AssertAll(f, c);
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
