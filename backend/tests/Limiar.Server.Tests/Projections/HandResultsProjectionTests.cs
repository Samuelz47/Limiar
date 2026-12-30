using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Projections;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// PROJ-10 e a parte de projeção de PROJ-11 (04 B2, D-305): <c>results</c> congelado em <c>PotsAwarded</c> e no
/// <c>TableSnapshot</c> de <c>HandComplete</c> (inclusive em <c>Showdown</c>), ausente fora disso, sem vazar cartas
/// fechadas por W.O., e <c>leaveAfterHand</c> privado do próprio ocupante no snapshot.
/// </summary>
public sealed class HandResultsProjectionTests
{
    private static readonly string[] AllowedResultKeys =
        ["contributed", "net", "outcome", "received", "seat", "stackBeforePayout"];

    [Fact]
    public async Task PROJ_10_results_match_PotsAwarded_in_showdown_and_payout_stay_frozen_and_disappear_after_cleanup()
    {
        await using var t = new ProjectionTable(11);
        await t.StartSixHandedAsync();

        // Antes da liquidação: results ausente do snapshot.
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 3), async _step =>
        {
            var snap = Payload(await t.SnapshotAsync(0));
            Assert.False(snap.TryGetProperty("results", out _));
        });

        var awarded = Payload(Assert.Single(t.HandFrames, f => f.Type == EventTypes.PotsAwarded));
        var eventResults = awarded.GetProperty("results").GetRawText();
        AssertResultsSchema(awarded.GetProperty("results"));

        var ended = Payload(Assert.Single(t.HandFrames, f => f.Type == EventTypes.HandEnded));
        var payoutAt = ended.GetProperty("payoutAt").GetInt64();
        var nextHandAt = ended.GetProperty("nextHandAt").GetInt64();

        // Showdown (antes de payoutAt) e Payout (a partir de payoutAt): mesmo results para todos os assentos.
        foreach (var (at, expectedPhase) in new[] { (payoutAt - 1, "Showdown"), (payoutAt, "Payout") })
        {
            await t.AdvanceToAsync(at);
            for (var seat = 0; seat < 6; seat++)
            {
                var snap = Payload(await t.SnapshotAsync(seat));
                Assert.Equal(expectedPhase, snap.GetProperty("phase").GetString());
                Assert.Equal(eventResults, snap.GetProperty("results").GetRawText());
                AssertResultsSchema(snap.GetProperty("results"));
            }
        }

        // Saída posterior durante HandComplete não altera o resumo nem inclui novo jogador.
        Assert.True((await t.Actor.SubmitAsync(new LeaveTable(5))).Ok);
        var snapAfterLeave = Payload(await t.SnapshotAsync(0));
        Assert.Equal(eventResults, snapAfterLeave.GetProperty("results").GetRawText());

        // Após a limpeza: results ausente do snapshot.
        await t.AdvanceToAsync(nextHandAt);
        var snapAfterCleanup = Payload(await t.SnapshotAsync(0));
        Assert.False(snapAfterCleanup.TryGetProperty("results", out _));
    }

    [Fact]
    public async Task PROJ_10_walkover_results_do_not_depend_on_closed_cards_and_stay_frozen_after_new_seat_and_rebuy()
    {
        var resultsA = await WalkOverResultsAsync(101UL);
        var resultsB = await WalkOverResultsAsync(202UL);
        Assert.Equal(resultsA, resultsB);

        // Novo assento e recompra após liquidação por W.O. não mudam results.
        await using var t = new ProjectionTable(17);
        await t.SeatHumansAsync(4, 600);
        await t.PlayHandAsync(HandScript.WalkOver());
        var eventResults = Payload(Assert.Single(t.HandFrames, f => f.Type == EventTypes.PotsAwarded))
            .GetProperty("results").GetRawText();

        Assert.True((await t.Actor.SitAsync(4, "human-4", 500)).Ok);
        Assert.True((await t.Actor.RebuyAsync(4, "human-4", 200)).Ok);

        var snap0 = Payload(await t.SnapshotAsync(0));
        var snap4 = Payload(await t.SnapshotAsync(4));
        Assert.Equal(eventResults, snap0.GetProperty("results").GetRawText());
        Assert.Equal(eventResults, snap4.GetProperty("results").GetRawText());
        Assert.DoesNotContain(snap4.GetProperty("results").EnumerateArray(), r => r.GetProperty("seat").GetInt32() == 4);
    }

    [Fact]
    public async Task PROJ_10_old_hand_without_results_omits_field_cleanly()
    {
        await using var t = new ProjectionTable(23);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.WalkOver());
        var legacyState = t.State with { Hand = t.State.Hand! with { Results = [] } };
        var actorState = t.Actor.Current with { State = legacyState };

        var snap = Payload(t.Projector.ProjectSnapshot(actorState, "rookie", 0, t.Clock.NowMs));
        Assert.False(snap.TryGetProperty("results", out _));
        Assert.False(snap.GetProperty("leaveAfterHand").GetBoolean());
    }

    [Fact]
    public async Task PROJ_11_leaveAfterHand_is_private_to_occupant_never_in_public_seats_and_never_inherited()
    {
        await using var t = new ProjectionTable(31);
        await t.StartSixHandedAsync();
        var versionBefore = t.Actor.Current.StateVersion;
        var otherBefore = (await t.SnapshotAsync(1)).Json;

        // Sem marca: servidor envia false no snapshot do próprio ocupante e nada nos assentos públicos.
        var ownBefore = Payload(await t.SnapshotAsync(0));
        Assert.False(ownBefore.GetProperty("leaveAfterHand").GetBoolean());
        foreach (var s in ownBefore.GetProperty("seats").EnumerateArray())
            Assert.False(s.TryGetProperty("leaveAfterHand", out _));

        // Marca seat 0: só o snapshot de seat 0 muda; snapshot de seat 1 é idêntico byte a byte e versão não avança.
        var handId = t.State.Hand!.HandId;
        Assert.True((await t.Actor.SetLeaveAfterHandAsync(0, "human-0", handId, true)).Ok);
        Assert.Equal(versionBefore, t.Actor.Current.StateVersion);
        Assert.Equal(otherBefore, (await t.SnapshotAsync(1)).Json);

        var ownMarked = Payload(await t.SnapshotAsync(0));
        Assert.True(ownMarked.GetProperty("leaveAfterHand").GetBoolean());
        foreach (var s in ownMarked.GetProperty("seats").EnumerateArray())
            Assert.False(s.TryGetProperty("leaveAfterHand", out _));

        // Cancela: volta a false; seat 1 continua idêntico e versão não avança.
        Assert.True((await t.Actor.SetLeaveAfterHandAsync(0, "human-0", handId, false)).Ok);
        Assert.Equal(versionBefore, t.Actor.Current.StateVersion);
        Assert.Equal(otherBefore, (await t.SnapshotAsync(1)).Json);
        Assert.False(Payload(await t.SnapshotAsync(0)).GetProperty("leaveAfterHand").GetBoolean());

        // Marca de novo, termina a mão e deixa limpar; novo ocupante no assento 0 não herda a marca.
        Assert.True((await t.Actor.SetLeaveAfterHandAsync(0, "human-0", handId, true)).Ok);
        await t.PlayHandAsync(HandScript.WalkOver());
        Assert.True(Payload(await t.SnapshotAsync(0)).GetProperty("leaveAfterHand").GetBoolean());
        Assert.True((await t.Actor.SubmitAsync(new LeaveTable(0))).Ok);
        await t.AdvanceToAsync(t.State.NextHandAtMs);
        Assert.True((await t.Actor.SitAsync(0, "new-human-0", 600)).Ok);
        Assert.False(Payload(await t.SnapshotAsync(0)).GetProperty("leaveAfterHand").GetBoolean());
    }

    private static async Task<string> WalkOverResultsAsync(ulong seed)
    {
        await using var t = new ProjectionTable(seed);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.WalkOver());
        var first = t.HandEvents.OfType<Limiar.Engine.Events.HandStarted>().Single().FirstToActSeat;
        var awarded = Payload(Assert.Single(t.HandFrames, f => f.Type == EventTypes.PotsAwarded));
        var snap = Payload(await t.SnapshotAsync(0));
        Assert.Equal(awarded.GetProperty("results").GetRawText(), snap.GetProperty("results").GetRawText());
        var normalized = awarded.GetProperty("results").EnumerateArray().Select(r => new
        {
            Seat = (r.GetProperty("seat").GetInt32() - first + 6) % 6,
            Contributed = r.GetProperty("contributed").GetInt64(),
            Received = r.GetProperty("received").GetInt64(),
            Net = r.GetProperty("net").GetInt64(),
            StackBeforePayout = r.GetProperty("stackBeforePayout").GetInt64(),
            Outcome = r.GetProperty("outcome").GetString(),
        }).ToList();
        return JsonSerializer.Serialize(normalized);
    }

    private static void AssertResultsSchema(JsonElement results)
    {
        Assert.Equal(JsonValueKind.Array, results.ValueKind);
        Assert.True(results.GetArrayLength() >= 2);
        foreach (var item in results.EnumerateArray())
        {
            var keys = item.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(AllowedResultKeys, keys);
        }
    }

    private static JsonElement Payload(OutboundFrame f) => f.Envelope.GetProperty("payload");
}
