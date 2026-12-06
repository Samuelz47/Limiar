using System.Text.RegularExpressions;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;
using Limiar.HeadlessClient;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Headless;

/// <summary>
/// O <see cref="TableModel"/> do cliente headless (estado só de snapshot + eventos do fio) tem de montar, em todo
/// ponto da mão, exatamente a <see cref="SeatView"/> que o motor projeta para o assento (<see cref="SeatViewProjector"/>):
/// é isso que a <c>BotPolicy</c> enxerga no cliente. Mesa real de 6 bots (<see cref="ProjectionTable"/>), vários
/// seeds, comparando assento por assento.
/// </summary>
public sealed class TableModelTests
{
    /// <summary>Sem o que o fio não diz: a escolha pendente de carta (só o cliente sabe qual enviou) e o <c>turnId</c> da janela.</summary>
    private static string Normalize(string fingerprint) =>
        fingerprint.Contains("phase=ChoosingReveal", StringComparison.Ordinal)
            ? Regex.Replace(Regex.Replace(fingerprint, @" slot=\d*", " slot="), @" turn=\d+", " turn=0")
            : fingerprint;

    [Theory]
    [InlineData(1UL)]
    [InlineData(7UL)]
    [InlineData(42UL)]
    [InlineData(2026UL)]
    public async Task Event_model_matches_the_engine_view_for_every_seat_after_every_batch(ulong seed)
    {
        await using var t = new ProjectionTable(seed);
        await t.RunBotsWithRefillAsync(12 * 60_000);

        var projector = t.Projector;
        var models = new Dictionary<(int Seat, string PlayerId), TableModel>();
        TableState? previous = null;
        var history = new List<OutboundFrame>(); // o que a mesa já enviou (o cliente de verdade parte de um snapshot)
        var compared = 0;
        var problems = new List<string>();

        foreach (var update in t.Sink.Updates)
        {
            var frames = projector.Project(update);
            var viewers = new HashSet<(int Seat, string PlayerId)>();
            foreach (var state in new[] { previous, update.State })
                if (state is not null)
                    foreach (var s in state.Occupied) viewers.Add((s.Seat, s.PlayerId));

            foreach (var (seat, playerId) in viewers)
            {
                var connection = new TestConnection($"{seat}/{playerId}", playerId, seat, 0);
                if (!models.TryGetValue((seat, playerId), out var model))
                {
                    // Cliente novo: no app, o TableSnapshot traria o estado; aqui reaplica o que ele teria visto.
                    models[(seat, playerId)] = model = new TableModel(seat);
                    foreach (var old in history.Where(connection.Receives))
                        model.Apply(old.Envelope);
                }
                foreach (var frame in frames.Where(connection.Receives))
                    model.Apply(frame.Envelope);

                if (update.State is not { Phase: TablePhase.InHand, Hand: { } hand } || !hand.Players.ContainsKey(seat)
                    || update.State.Seats[seat]?.PlayerId != playerId)
                    continue;
                var expected = Normalize(ViewFingerprint.Of(SeatViewProjector.Project(hand, seat), null, strict: true));
                var actualView = model.ToSeatView();
                var actual = actualView is null ? "<sem view>" : Normalize(ViewFingerprint.Of(actualView, null, strict: true));
                compared++;
                if (expected != actual && problems.Count < 3)
                    problems.Add($"v{update.LastVersion} assento {seat} ({update.Events[^1].GetType().Name}):\n  motor : {expected}\n  modelo: {actual}");
            }
            previous = update.State;
            history.AddRange(frames);
        }

        Assert.True(compared > 1_000, $"só {compared} comparações: a mesa quase não jogou");
        Assert.True(problems.Count == 0, "O modelo divergiu do motor:\n" + string.Join("\n", problems));
    }

    [Theory]
    [InlineData(3UL)]
    [InlineData(99UL)]
    public async Task Snapshot_model_matches_the_engine_view_for_every_seat(ulong seed)
    {
        await using var t = new ProjectionTable(seed);
        var compared = 0;
        var problems = new List<string>();

        for (var step = 0; step < 500; step++)
        {
            await t.RunBotsWithRefillAsync(1_500);
            if (t.State is not { Phase: TablePhase.InHand, Hand: { } hand }) continue;
            foreach (var seat in hand.Players.Keys)
            {
                var snapshot = await t.SnapshotAsync(seat);
                var model = new TableModel();
                model.Apply(snapshot.Envelope);
                var current = t.State.Hand;
                if (current is null || current.HandId != hand.HandId) continue; // o relógio andou entre a leitura e o snapshot
                var expected = Normalize(ViewFingerprint.Of(SeatViewProjector.Project(current, seat), null, strict: false));
                var actualView = model.ToSeatView();
                var actual = actualView is null ? "<sem view>" : Normalize(ViewFingerprint.Of(actualView, null, strict: false));
                compared++;
                if (expected != actual && problems.Count < 3)
                    problems.Add($"passo {step} assento {seat} fase {current.Phase}:\n  motor : {expected}\n  modelo: {actual}");
            }
        }

        Assert.True(compared > 200, $"só {compared} comparações");
        Assert.True(problems.Count == 0, "O snapshot divergiu do motor:\n" + string.Join("\n", problems));
    }
}
