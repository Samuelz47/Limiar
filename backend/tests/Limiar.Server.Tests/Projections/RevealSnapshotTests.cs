using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Projections;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// PROJ-07 (04 B2, D-024): <c>TableSnapshot.reveal</c> em <c>Dealing.ChoosingReveal</c> (03 §3.6). O snapshot de S
/// nunca depende do slot escolhido (nem da troca) de outro assento; <c>readySeats</c> = assentos com
/// <c>PlayerReady</c> na mão; <c>deadline</c> = <c>RevealPhaseStarted.deadline</c>; <c>yourChoice</c> só de S.
/// </summary>
public sealed class RevealSnapshotTests
{
    private const ulong Seed = 41;
    private const int Other = 3;

    /// <summary>(a) Outro assento escolheu slot 0 × slot 2 (e × slot 1): snapshot de todo S ≠ esse assento idêntico byte a byte.</summary>
    [Fact]
    public async Task PROJ_07a_other_seats_slot_does_not_change_the_snapshot()
    {
        var bySlot = new List<Scenario>();
        foreach (var slot in new[] { 0, 2, 1 })
            bySlot.Add(await RunAsync((1, 1), (Other, slot)));

        AssertSameForEveryoneBut(Other, bySlot);
        for (var i = 0; i < bySlot.Count; i++)
            Assert.Equal(new[] { 0, 2, 1 }[i], YourChoice(bySlot[i].Snapshots[Other]).GetProperty("slot").GetInt32());
    }

    /// <summary>(b) Outro assento escolheu e trocou × só escolheu: snapshot de todo S ≠ esse assento idêntico byte a byte.</summary>
    [Fact]
    public async Task PROJ_07b_other_seat_switching_its_choice_does_not_change_the_snapshot()
    {
        var scenarios = new List<Scenario>
        {
            await RunAsync((1, 1), (Other, 2)),               // só escolheu
            await RunAsync((1, 1), (Other, 0), (Other, 2)),   // escolheu e trocou (mesmo slot final)
            await RunAsync((1, 1), (Other, 2), (Other, 0)),   // escolheu e trocou (slot final diferente)
            await RunAsync((1, 1), (Other, 1), (Other, 1), (Other, 0)),
        };

        AssertSameForEveryoneBut(Other, scenarios);
        // Trocar não gera evento: mesmo stateVersion e o mesmo snapshot também para o dono quando o slot final é igual.
        Assert.Equal(scenarios[0].Snapshots[Other], scenarios[1].Snapshots[Other]);
        Assert.Equal(0, YourChoice(scenarios[2].Snapshots[Other]).GetProperty("slot").GetInt32());
    }

    /// <summary>
    /// (c) S ainda não escolheu × S escolheu (e trocou): só o <c>yourChoice</c> de S muda (<c>{slot:null}</c> →
    /// <c>{slot:n}</c>); os outros só ganham S em <c>readySeats</c>. <c>deadline</c> = <c>RevealPhaseStarted</c>.
    /// </summary>
    [Fact]
    public async Task PROJ_07c_only_the_choosers_own_snapshot_shows_its_choice()
    {
        const int s = 0;
        await using var t = await OpenWindowAsync();
        var deadline = t.HandEvents.OfType<RevealPhaseStarted>().Single().DeadlineMs;
        Assert.Equal(t.State.Hand!.TurnDeadlineMs, deadline);

        var before = await SnapshotsAsync(t);
        for (var seat = 0; seat < 6; seat++)
        {
            var reveal = Reveal(before[seat]);
            Assert.Equal(deadline, reveal.GetProperty("deadline").GetInt64());
            Assert.Empty(ReadySeats(before[seat]));
            Assert.Equal("""{"slot":null}""", YourChoice(before[seat]).GetRawText());
        }

        await ChooseAsync(t, s, 2);
        var chose = await SnapshotsAsync(t);
        await ChooseAsync(t, s, 0);
        var switched = await SnapshotsAsync(t);

        Assert.Equal("""{"slot":2}""", YourChoice(chose[s]).GetRawText());
        Assert.Equal("""{"slot":0}""", YourChoice(switched[s]).GetRawText());
        for (var seat = 0; seat < 6; seat++)
        {
            Assert.Equal([s], ReadySeats(chose[seat]));
            Assert.Equal(deadline, Reveal(chose[seat]).GetProperty("deadline").GetInt64());
            if (seat == s) continue;
            Assert.Equal("""{"slot":null}""", YourChoice(chose[seat]).GetRawText());
            Assert.Equal(chose[seat], switched[seat]); // a troca de S não muda nada para os outros
        }
        AssertAllFrames(t, chose.Concat(switched));
    }

    /// <summary>
    /// <c>readySeats</c> = os <c>PlayerReady</c> da mão, em ordem crescente, inclusive quem escolheu e saiu (status
    /// <c>folded</c>); quem saiu sem escolher não entra. Quem saiu da mão tem <c>yourChoice: null</c>.
    /// </summary>
    [Fact]
    public async Task PROJ_07_readySeats_are_the_PlayerReady_seats_including_who_chose_and_left()
    {
        await using var t = await OpenWindowAsync();
        await ChooseAsync(t, 5, 1);
        await ChooseAsync(t, 1, 0);
        Assert.True((await t.Actor.SubmitAsync(new LeaveTable(5))).Ok); // escolheu e saiu
        Assert.True((await t.Actor.SubmitAsync(new LeaveTable(4))).Ok); // saiu sem escolher
        await t.SyncAsync();
        Assert.Equal(HandPhase.ChoosingReveal, t.State.Hand!.Phase);

        var ready = t.HandEvents.OfType<PlayerReady>().Select(r => r.Seat).Order().ToArray();
        Assert.Equal([1, 5], ready);
        foreach (var seat in new[] { 0, 1, 2, 3 })
        {
            var snap = await t.SnapshotAsync(seat);
            FrameChecks.AssertAll(snap, t.Connections.Single(c => c.Seat == seat));
            var json = snap.Json;
            Assert.Equal(ready, ReadySeats(json));
            var seats = JsonDocument.Parse(json).RootElement.GetProperty("payload").GetProperty("seats");
            Assert.Equal("folded", seats[5].GetProperty("status").GetString());
            Assert.Equal("folded", seats[4].GetProperty("status").GetString());
        }

        // Quem saiu não recebe snapshot pelo SnapshotBuilder (assento Leaving); a projeção direta mostra yourChoice null.
        var left = (await t.SnapshotAsync(5)).Json;
        Assert.Equal(JsonValueKind.Null, YourChoice(left).ValueKind);
        Assert.Equal(ready, ReadySeats(left));
    }

    /// <summary>Sentado, mas fora da mão (entrou durante a janela): <c>reveal</c> preenchido com <c>yourChoice: null</c>.</summary>
    [Fact]
    public async Task Seat_not_in_the_hand_gets_the_window_with_yourChoice_null()
    {
        await using var t = new ProjectionTable(Seed);
        await t.SeatHumansAsync(4, 600);
        Assert.Equal(HandPhase.ChoosingReveal, t.State.Hand!.Phase);
        await ChooseAsync(t, 2, 1);
        var late = await t.SeatHumanAsync(4, 600);
        Assert.Equal(Engine.Table.SeatStatus.Waiting, t.State.Seats[4]!.Status);

        var snap = await t.SnapshotAsync(4);
        FrameChecks.AssertAll(snap, late);
        Assert.Equal(JsonValueKind.Null, YourChoice(snap.Json).ValueKind);
        Assert.Equal([2], ReadySeats(snap.Json));
        Assert.Equal(t.HandEvents.OfType<RevealPhaseStarted>().Single().DeadlineMs,
            Reveal(snap.Json).GetProperty("deadline").GetInt64());
    }

    /// <summary><c>reveal</c> só existe com <c>phase: "Dealing"</c> + <c>step: "ChoosingReveal"</c>; em qualquer outra fase é <c>null</c>.</summary>
    [Fact]
    public async Task Reveal_is_null_in_every_other_phase()
    {
        await using var t = new ProjectionTable(Seed);
        var phases = new HashSet<string>();
        await t.SeatHumansAsync(3, 600);
        await AssertPhaseRule(t, phases, seats: 3); // WaitingForPlayers

        await t.SeatHumanAsync(3, 600);
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 2), _ => AssertPhaseRule(t, phases, seats: 4));
        await AssertPhaseRule(t, phases, seats: 4); // mão liquidada
        await t.AdvanceToAsync(t.State.NextHandAtMs - 1);
        await AssertPhaseRule(t, phases, seats: 4);

        Assert.Superset(new HashSet<string> { "WaitingForPlayers", "Dealing", "Betting", "HitOrStay", "Showdown", "Payout" }, phases);
    }

    // ---------------------------------------------------------------- auxiliares

    private sealed record Scenario(string[] Snapshots, long Version);

    private static async Task<ProjectionTable> OpenWindowAsync()
    {
        var t = new ProjectionTable(Seed);
        await t.StartSixHandedAsync();
        Assert.Equal(HandPhase.ChoosingReveal, t.State.Hand!.Phase);
        return t;
    }

    /// <summary>Mesma mesa (mesma seed, mesmo relógio) com uma sequência de escolhas; snapshots dos 6 assentos.</summary>
    private static async Task<Scenario> RunAsync(params (int Seat, int Slot)[] choices)
    {
        await using var t = await OpenWindowAsync();
        foreach (var (seat, slot) in choices)
            await ChooseAsync(t, seat, slot);
        var snaps = await SnapshotsAsync(t);
        AssertAllFrames(t, snaps);
        Assert.Equal([.. choices.Select(c => c.Seat).Distinct().Order()], ReadySeats(snaps[0]));
        return new Scenario(snaps, t.Actor.Current.StateVersion);
    }

    private static void AssertSameForEveryoneBut(int chooser, IReadOnlyList<Scenario> scenarios)
    {
        var first = scenarios[0];
        foreach (var other in scenarios.Skip(1))
        {
            Assert.Equal(first.Version, other.Version);
            for (var seat = 0; seat < 6; seat++)
                if (seat != chooser)
                    Assert.True(first.Snapshots[seat] == other.Snapshots[seat],
                        $"PROJ-07: snapshot do assento {seat} mudou com a escolha do assento {chooser}\n{first.Snapshots[seat]}\n{other.Snapshots[seat]}");
        }
    }

    private static async Task ChooseAsync(ProjectionTable t, int seat, int slot)
    {
        var r = await t.Actor.SubmitAsync(new PlayHand(new ChooseReveal(seat, slot)));
        Assert.True(r.Ok, $"ChooseReveal({seat}, {slot}) recusado: {r.Code}");
        await t.SyncAsync();
        Assert.Equal(HandPhase.ChoosingReveal, t.State.Hand!.Phase);
    }

    private static async Task<string[]> SnapshotsAsync(ProjectionTable t)
    {
        var snaps = new string[6];
        for (var seat = 0; seat < 6; seat++)
        {
            var f = await t.SnapshotAsync(seat);
            FrameChecks.AssertAll(f, t.Connections.Single(c => c.Seat == seat));
            snaps[seat] = f.Json;
        }
        return snaps;
    }

    private static void AssertAllFrames(ProjectionTable t, IEnumerable<string> snapshots)
    {
        // Nenhum frame de evento nem snapshot carrega o slot de outro assento (PROJ-01 já cobre `slot` em cartas).
        foreach (var c in t.Connections)
            foreach (var f in t.FramesFor(c))
                FrameChecks.AssertAll(f, c);
        Assert.All(snapshots, s => Assert.Equal(JsonValueKind.Object, Reveal(s).ValueKind));
    }

    private static async Task AssertPhaseRule(ProjectionTable t, HashSet<string> phases, int seats)
    {
        for (var seat = 0; seat < seats; seat++)
        {
            var snap = await t.SnapshotAsync(seat);
            FrameChecks.AssertAll(snap, t.Connections.Single(c => c.Seat == seat));
            var payload = snap.Envelope.GetProperty("payload");
            var phase = payload.GetProperty("phase").GetString()!;
            var step = payload.GetProperty("step").GetString();
            phases.Add(phase);
            var window = phase == "Dealing" && step == "ChoosingReveal";
            Assert.True(payload.TryGetProperty("reveal", out var reveal), "reveal sempre presente no snapshot");
            Assert.Equal(window ? JsonValueKind.Object : JsonValueKind.Null, reveal.ValueKind);
        }
    }

    private static JsonElement Payload(string json) => JsonDocument.Parse(json).RootElement.GetProperty("payload");

    private static JsonElement Reveal(string json) => Payload(json).GetProperty("reveal");

    private static JsonElement YourChoice(string json) => Reveal(json).GetProperty("yourChoice");

    private static int[] ReadySeats(string json) => [.. Reveal(json).GetProperty("readySeats").EnumerateArray().Select(e => e.GetInt32())];
}
