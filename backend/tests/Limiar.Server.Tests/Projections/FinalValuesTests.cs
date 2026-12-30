using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Server.Projections;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// Contrato da D-228: PROJ-08 (os valores finais de fichas e o <c>payoutAt</c> não dependem de cartas), a hora do
/// <c>Payout</c> e o fim explícito da mão.
/// </summary>
public sealed class FinalValuesTests
{
    [Theory]
    [InlineData(101UL, 202UL)]
    [InlineData(3UL, 4UL)]
    public async Task PROJ_08_chip_events_are_byte_identical_with_different_cards(ulong seedA, ulong seedB)
    {
        var a = await ChipPayloadsAsync(seedA);
        Assert.True(a.Count > 15);
        Assert.Equal(a, await ChipPayloadsAsync(seedB));
    }

    /// <summary>Payloads públicos de fichas até o fim das apostas, na ordem; os assentos viram posição em relação ao 1º a agir.</summary>
    private static async Task<List<string>> ChipPayloadsAsync(ulong seed)
    {
        await using var t = new ProjectionTable(seed);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 3));
        var first = t.HandEvents.OfType<HandStarted>().Single().FirstToActSeat;
        string[] types = [EventTypes.AntesPosted, EventTypes.BetPlaced, EventTypes.BettingRoundEnded, EventTypes.HandEnded];
        return [.. t.HandFrames.Where(f => types.Contains(f.Type)).Select(f =>
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(f.Envelope.GetProperty("payload").GetRawText())!;
            Relative(node, first);
            // As posições mudam a ordem de `eligibleSeats`: compara como conjunto.
            return f.Type + node.ToJsonString();
        })];
    }

    private static void Relative(System.Text.Json.Nodes.JsonNode? node, int first)
    {
        if (node is System.Text.Json.Nodes.JsonObject o)
            foreach (var (key, value) in o.ToList())
            {
                if (key == "seat") o[key] = (value!.GetValue<int>() - first + 6) % 6;
                else if (key == "eligibleSeats")
                    o[key] = new System.Text.Json.Nodes.JsonArray([.. value!.AsArray().Select(s => (s!.GetValue<int>() - first + 6) % 6).Order()
                        .Select(s => (System.Text.Json.Nodes.JsonNode)s)]);
                else Relative(value, first);
            }
        else if (node is System.Text.Json.Nodes.JsonArray array)
            foreach (var item in array) Relative(item, first);
    }

    [Fact]
    public async Task HandEnded_payoutAt_is_when_the_snapshot_turns_to_payout()
    {
        await using var t = new ProjectionTable(11);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown());
        var ended = Payload(Assert.Single(t.HandFrames, f => f.Type == EventTypes.HandEnded));
        var payoutAt = ended.GetProperty("payoutAt").GetInt64();
        Assert.Equal(t.Clock.NowMs + 3_000, payoutAt);
        Assert.Equal(payoutAt + 3_000, ended.GetProperty("nextHandAt").GetInt64());

        await t.AdvanceToAsync(payoutAt - 1);
        Assert.Equal("Showdown", Payload(await t.SnapshotAsync(0)).GetProperty("phase").GetString());
        await t.AdvanceToAsync(payoutAt);
        Assert.Equal("Payout", Payload(await t.SnapshotAsync(0)).GetProperty("phase").GetString());
    }

    [Fact]
    public async Task HandEnded_payoutAt_by_forfeit_is_the_end_of_the_hand()
    {
        await using var t = new ProjectionTable(23);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.WalkOver());
        var frame = Assert.Single(t.HandFrames, f => f.Type == EventTypes.HandEnded);
        var payoutAt = Payload(frame).GetProperty("payoutAt").GetInt64();
        Assert.Equal(frame.Envelope.GetProperty("serverTime").GetInt64(), payoutAt);
        Assert.Equal(payoutAt + 3_000, Payload(frame).GetProperty("nextHandAt").GetInt64());
    }

    [Fact]
    public async Task Snapshot_ending_repeats_HandEnded_in_showdown_and_payout_and_is_null_elsewhere()
    {
        await using var t = new ProjectionTable(11);
        await t.StartSixHandedAsync();
        var during = new HashSet<string>();
        await t.PlayHandAsync(HandScript.ToShowdown(), async _ =>
        {
            var snap = Payload(await t.SnapshotAsync(0));
            during.Add(snap.GetProperty("phase").GetString()!);
            Assert.Equal(JsonValueKind.Null, snap.GetProperty("ending").ValueKind);
        });
        Assert.Superset(new HashSet<string> { "Dealing", "Betting", "HitOrStay" }, during);
        var ended = Payload(Assert.Single(t.HandFrames, f => f.Type == EventTypes.HandEnded));
        var payoutAt = ended.GetProperty("payoutAt").GetInt64();
        var nextHandAt = ended.GetProperty("nextHandAt").GetInt64();

        foreach (var (at, phase) in new[] { (payoutAt - 1, "Showdown"), (payoutAt, "Payout"), (nextHandAt - 1, "Payout") })
        {
            await t.AdvanceToAsync(at);
            foreach (var seat in Enumerable.Range(0, 6))
            {
                var snap = Payload(await t.SnapshotAsync(seat));
                Assert.Equal(phase, snap.GetProperty("phase").GetString());
                AssertEnding(snap, payoutAt, nextHandAt);
            }
        }

        await t.AdvanceToAsync(nextHandAt);
        Assert.Equal(JsonValueKind.Null, Payload(await t.SnapshotAsync(0)).GetProperty("ending").ValueKind);
    }

    [Fact]
    public async Task Snapshot_ending_by_forfeit_repeats_HandEnded()
    {
        await using var t = new ProjectionTable(23);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.WalkOver());
        var frame = Assert.Single(t.HandFrames, f => f.Type == EventTypes.HandEnded);
        var snap = Payload(await t.SnapshotAsync(0));
        Assert.Equal("Payout", snap.GetProperty("phase").GetString());
        AssertEnding(snap, frame.Envelope.GetProperty("serverTime").GetInt64(), Payload(frame).GetProperty("nextHandAt").GetInt64());
    }

    [Fact]
    public async Task Snapshot_ending_is_null_while_waiting_for_players()
    {
        await using var t = new ProjectionTable(5);
        await t.SeatHumansAsync(2, 600);
        var snap = Payload(await t.SnapshotAsync(0));
        Assert.Equal("WaitingForPlayers", snap.GetProperty("phase").GetString());
        Assert.Equal(JsonValueKind.Null, snap.GetProperty("ending").ValueKind);
    }

    /// <summary><c>ending</c> traz os dois horários e nada mais (P-710).</summary>
    private static void AssertEnding(JsonElement snapshot, long payoutAt, long nextHandAt)
    {
        var ending = snapshot.GetProperty("ending");
        Assert.Equal(["nextHandAt", "payoutAt"], ending.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(payoutAt, ending.GetProperty("payoutAt").GetInt64());
        Assert.Equal(nextHandAt, ending.GetProperty("nextHandAt").GetInt64());
    }

    [Fact]
    public async Task HandCleared_marks_exactly_one_SeatChanged_per_hand_before_the_next_one()
    {
        await using var t = new ProjectionTable(7);
        await t.RunBotsWithRefillAsync(4 * 60_000);
        var spectator = t.FramesFor(t.Connections.Single(c => c.Name == TestConnection.Spectator));

        var open = false;
        var cleared = 0;
        foreach (var f in spectator)
        {
            if (f.Type == EventTypes.HandStarted)
            {
                Assert.False(open, "mão nova sem handCleared da anterior");
                open = true;
            }
            if (f.Type != EventTypes.SeatChanged || !Payload(f).TryGetProperty("handCleared", out var flag))
                continue;
            Assert.True(flag.GetBoolean() && open);
            Assert.Equal(JsonValueKind.Null, f.Envelope.GetProperty("handId").ValueKind);
            open = false;
            cleared++;
        }
        Assert.True(cleared >= 2, $"{cleared} mãos");
    }

    private static JsonElement Payload(OutboundFrame f) => f.Envelope.GetProperty("payload");
}
