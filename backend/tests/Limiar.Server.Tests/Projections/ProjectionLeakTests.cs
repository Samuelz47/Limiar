using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Projections;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// PROJ-01..PROJ-04 (04 B2) no nível do frame serializado: mesa real com 6 assentos (<see cref="TableActor"/> +
/// <see cref="ProjectingEventSink"/>), todos os frames capturados e conferidos na visão de cada conexão.
/// </summary>
public sealed class ProjectionLeakTests
{
    /// <summary>Todas as verificações de frame, por conexão, em mesas de 6 bots com várias seeds.</summary>
    [Theory]
    [InlineData(1UL)]
    [InlineData(7UL)]
    [InlineData(42UL)]
    [InlineData(2026UL)]
    public async Task Bot_tables_never_leak_hidden_information_in_any_frame(ulong seed)
    {
        await using var t = new ProjectionTable(seed);
        await t.RunBotsWithRefillAsync(10 * 60_000);
        Assert.True(t.State.HandNumber >= 6, $"só {t.State.HandNumber} mãos");

        AssertEveryConnection(t);
        AssertShowdownsMatchTheDomain(t);
    }

    [Fact]
    public async Task PROJ_01_02_full_hand_with_six_humans_to_showdown()
    {
        await using var t = new ProjectionTable(11);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 3));

        var showdown = Assert.Single(t.HandFrames, f => f.Type == EventTypes.ShowdownRevealed);
        Assert.Equal(5, showdown.Envelope.GetProperty("payload").GetProperty("hands").GetArrayLength());
        AssertEveryConnection(t);
        AssertShowdownsMatchTheDomain(t);

        // PROJ-02 na letra: antes do ShowdownRevealed, nenhum frame de nenhum destinatário tem total/busted/rank.
        foreach (var c in t.Connections)
            foreach (var f in t.FramesFor(c).TakeWhile(f => f.Type != EventTypes.ShowdownRevealed))
                foreach (var key in new[] { "\"total\"", "\"busted\"", "\"rank\"" })
                    Assert.DoesNotContain(key, f.Json, StringComparison.Ordinal);
    }

    /// <summary>PROJ-03: W.O. não mostra carta fechada de ninguém (vencedor nem desistentes).</summary>
    [Fact]
    public async Task PROJ_03_walkover_reveals_no_closed_card()
    {
        await using var t = new ProjectionTable(23);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.WalkOver());

        var awarded = Assert.Single(t.HandFrames, f => f.Type == EventTypes.PotsAwarded);
        Assert.True(awarded.Envelope.GetProperty("payload").GetProperty("byForfeit").GetBoolean());
        Assert.DoesNotContain(t.HandFrames, f => f.Type == EventTypes.ShowdownRevealed);
        Assert.DoesNotContain(t.HandFrames, f => f.Json.Contains("\"showdown\"", StringComparison.Ordinal));
        AssertEveryConnection(t);

        // Na visão de cada S, de cada outro assento só se sabe a carta revelada (as compras não houve).
        var dealt = t.HandEvents.OfType<CardsDealt>().Single();
        foreach (var c in t.Connections)
        {
            var known = KnownValuesOfOthers(t.HandFramesFor(c), c);
            foreach (var (seat, values) in known)
                Assert.True(values.Count <= 1, $"{c.Name} conhece {values.Count} cartas do assento {seat}");
            // Nenhuma carta inicial alheia aparece fora do CardsRevealed.
            Assert.DoesNotContain(t.HandFramesFor(c), f => f.Type == EventTypes.CardsDealt
                && f.Envelope.GetProperty("payload").GetProperty("yourCards") is { ValueKind: JsonValueKind.Array }
                && c.Seat is null);
        }
        Assert.Equal(6, dealt.Hands.Length);
    }

    /// <summary>PROJ-04: quem desistiu não entra no <c>ShowdownRevealed</c>.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task PROJ_04_folded_player_is_not_in_showdown(int foldAt)
    {
        await using var t = new ProjectionTable(31);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt));

        var folded = t.HandEvents.OfType<BetPlaced>()
            .Single(b => b.Action == Engine.Betting.BetAction.Fold).Seat;
        var showdown = Assert.Single(t.HandFrames, f => f.Type == EventTypes.ShowdownRevealed);
        var seats = showdown.Envelope.GetProperty("payload").GetProperty("hands").EnumerateArray()
            .Select(h => h.GetProperty("seat").GetInt32()).ToList();
        Assert.DoesNotContain(folded, seats);
        Assert.Equal(5, seats.Count);
        Assert.Equal(FrameRecipient.Group.Instance, showdown.Recipient);

        // A carta fechada do desistente nunca sai para outro assento.
        foreach (var c in t.Connections.Where(c => c.Seat != folded))
            Assert.True(KnownValuesOfOthers(t.HandFramesFor(c), c).GetValueOrDefault(folded, []).Count <= 1);
    }

    [Fact]
    public async Task CardsDealt_carries_only_the_recipients_own_cards()
    {
        await using var t = new ProjectionTable(5);
        await t.StartSixHandedAsync();
        var dealt = t.HandEvents.OfType<CardsDealt>().Single();

        var frames = t.HandFrames.Where(f => f.Type == EventTypes.CardsDealt).ToList();
        Assert.Equal(7, frames.Count); // 6 assentos + o público para o resto do grupo
        foreach (var f in frames)
        {
            var yourCards = f.Envelope.GetProperty("payload").GetProperty("yourCards");
            if (f.Recipient is FrameRecipient.Player p)
            {
                var truth = dealt.Hands.Single(h => h.Seat == p.Seat).Cards;
                var cards = yourCards.EnumerateArray().ToList();
                Assert.Equal(3, cards.Count);
                for (var slot = 0; slot < 3; slot++)
                {
                    Assert.False(cards[slot].GetProperty("faceUp").GetBoolean());
                    Assert.Equal(truth[slot].Value, cards[slot].GetProperty("value").GetInt32());
                    Assert.Equal(slot, cards[slot].GetProperty("slot").GetInt32());
                }
            }
            else
            {
                Assert.IsType<FrameRecipient.GroupExcept>(f.Recipient);
                Assert.Equal(JsonValueKind.Null, yourCards.ValueKind);
            }
            Assert.Equal(dealt.DeckCount, f.Envelope.GetProperty("payload").GetProperty("deckCount").GetInt32());
        }
    }

    /// <summary>
    /// SEC-R167-01 (P-339): quem está sentado e espera a próxima mão também recebe um <c>CardsDealt</c> próprio, e o
    /// <see cref="FrameChecks"/> não distingue carta alheia ali (sem dono = do destinatário). Cinco na mão e um sem
    /// fichas, sentado fora (janela de recompra): o frame dele tem de vir com <c>yourCards</c> nulo.
    /// </summary>
    [Fact]
    public async Task CardsDealt_of_a_seated_player_waiting_for_the_next_hand_has_no_cards()
    {
        await using var t = new ProjectionTable(5);
        await t.StartSixHandedAsync();

        // Só os assentos 0 e 1 vão all-in (mesmo stack): quem perde fica sem fichas; os outros 4 desistem.
        int? toAct = null;
        var allInDuel = new HandScript(
            _ => 0,
            (_, _, legal) => toAct is 0 or 1
                ? (legal.AllInAmount is null ? Engine.Betting.BetAction.Call : Engine.Betting.BetAction.AllIn, null)
                : (legal.CanCheck ? Engine.Betting.BetAction.Check : Engine.Betting.BetAction.Fold, null),
            _ => false);
        await t.PlayHandAsync(allInDuel, state =>
        {
            toAct = state.Hand!.ToActSeat;
            return Task.CompletedTask;
        });
        var waiting = Assert.Single(t.State.Occupied, s => s.Stack == 0).Seat;

        var before = t.Frames.Count;
        var updates = t.Sink.Updates.Count;
        await t.AdvanceToAsync(t.State.NextHandAtMs);
        Assert.Equal(TablePhase.InHand, t.State.Phase);
        Assert.Equal(5, t.State.Hand!.Players.Count);
        Assert.False(t.State.InHand(waiting));
        Assert.Equal(Engine.Table.SeatStatus.SittingOut, t.State.Seats[waiting]!.Status);

        var dealt = t.Sink.Updates.Skip(updates).SelectMany(u => u.Events).OfType<CardsDealt>().Single();
        var frames = t.Frames.Skip(before).Where(f => f.Type == EventTypes.CardsDealt).ToList();
        Assert.Equal(7, frames.Count); // 6 sentados (o que espera inclusive) + o público
        var own = Assert.Single(frames, f => f.Recipient is FrameRecipient.Player p && p.Seat == waiting);
        Assert.Equal(JsonValueKind.Null, own.Envelope.GetProperty("payload").GetProperty("yourCards").ValueKind);
        foreach (var f in frames)
        {
            var yourCards = f.Envelope.GetProperty("payload").GetProperty("yourCards");
            if (f.Recipient is FrameRecipient.Player p && p.Seat != waiting)
                Assert.Equal(dealt.Hands.Single(h => h.Seat == p.Seat).Cards.Select(c => (int)c.Value),
                    yourCards.EnumerateArray().Select(c => c.GetProperty("value").GetInt32()));
            else
                Assert.Equal(JsonValueKind.Null, yourCards.ValueKind);
        }
        AssertEveryConnection(t);
    }

    [Fact]
    public async Task CardsRevealed_includes_slot_only_in_the_owners_payload()
    {
        await using var t = new ProjectionTable(8);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown());
        var revealed = t.HandEvents.OfType<CardsRevealed>().Single();

        foreach (var f in t.HandFrames.Where(f => f.Type == EventTypes.CardsRevealed))
        {
            var reveals = f.Envelope.GetProperty("payload").GetProperty("reveals").EnumerateArray().ToList();
            Assert.Equal(6, reveals.Count);
            foreach (var r in reveals)
            {
                var seat = r.GetProperty("seat").GetInt32();
                var truth = revealed.Reveals.Single(x => x.Seat == seat);
                Assert.Equal(truth.Card.Value, r.GetProperty("value").GetInt32());
                var own = f.Recipient is FrameRecipient.Player p && p.Seat == seat;
                Assert.Equal(own, r.TryGetProperty("slot", out var slot));
                if (own) Assert.Equal(truth.Slot, slot.GetInt32());
            }
        }
    }

    [Fact]
    public async Task Only_the_turn_player_receives_legal_and_always_does()
    {
        await using var t = new ProjectionTable(13);
        await t.StartSixHandedAsync();
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 2));

        var turns = t.HandFrames.Where(f => f.Type == EventTypes.TurnStarted).GroupBy(f => f.StateVersion).ToList();
        Assert.NotEmpty(turns);
        foreach (var version in turns)
        {
            var turnSeat = version.First().Envelope.GetProperty("payload").GetProperty("seat").GetInt32();
            foreach (var f in version)
            {
                var legal = f.Envelope.GetProperty("payload").GetProperty("legal");
                var isTurnPlayer = f.Recipient is FrameRecipient.Player p && p.Seat == turnSeat;
                // Com humanos, todo turno é o atual no fim do lote: o jogador da vez sempre tem legal.
                Assert.Equal(isTurnPlayer, legal.ValueKind == JsonValueKind.Object);
            }
        }
        Assert.Contains(t.HandFrames, f => f.Type == EventTypes.TurnStarted && f.Json.Contains("\"canHit\":true", StringComparison.Ordinal));
        Assert.Contains(t.HandFrames, f => f.Type == EventTypes.TurnStarted && f.Json.Contains("\"canCheck\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Snapshots_at_every_phase_show_only_the_viewers_closed_cards()
    {
        await using var t = new ProjectionTable(17);
        await t.StartSixHandedAsync();
        var phases = new HashSet<string>();

        async Task CheckSnapshots(TableState state)
        {
            for (var seat = 0; seat < 6; seat++)
            {
                var snap = await t.SnapshotAsync(seat);
                var c = t.Connections.Single(x => x.Seat == seat);
                FrameChecks.AssertAll(snap, c);
                var payload = snap.Envelope.GetProperty("payload");
                phases.Add(payload.GetProperty("phase").GetString()!);
                Assert.Equal(seat, payload.GetProperty("yourSeat").GetInt32());
                Assert.Equal(t.Actor.Current.StateVersion, snap.StateVersion);
                var seats = payload.GetProperty("seats").EnumerateArray().ToList();
                Assert.Equal(6, seats.Count);
                foreach (var s in seats)
                    Assert.Equal(s.GetProperty("seat").GetInt32() == seat, s.GetProperty("isYou").GetBoolean());
                var own = seats[seat].GetProperty("cards").EnumerateArray().Take(3).ToList();
                Assert.All(own, card => Assert.True(card.TryGetProperty("value", out _) && card.TryGetProperty("slot", out _)));
            }
        }

        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 2), CheckSnapshots);
        await CheckSnapshots(t.State); // mão liquidada (showdown na tela)
        Assert.Superset(new HashSet<string> { "Dealing", "Betting", "HitOrStay", "Showdown" }, phases);
    }

    // ---------------------------------------------------------------- auxiliares

    private static void AssertEveryConnection(ProjectionTable t)
    {
        Assert.True(t.Connections.Count >= 7);
        var lastVersion = t.Actor.Current.StateVersion;
        foreach (var c in t.Connections)
        {
            var frames = t.FramesFor(c);
            Assert.NotEmpty(frames);
            FrameChecks.AssertContiguous(frames, c.Name);
            foreach (var f in frames)
                FrameChecks.AssertAll(f, c);
        }

        // Quem está no grupo desde o início recebe todas as versões, de 1 até a última.
        var spectator = t.FramesFor(t.Connections.Single(c => c.Name == TestConnection.Spectator));
        Assert.Equal(1, spectator[0].StateVersion);
        Assert.Equal(lastVersion, spectator[^1].StateVersion);
    }

    /// <summary><c>ShowdownRevealed</c> traz exatamente os não desistentes; W.O. não tem showdown (PROJ-03/04).</summary>
    private static void AssertShowdownsMatchTheDomain(ProjectionTable t)
    {
        var frames = t.Frames.Where(f => f.Type is EventTypes.ShowdownRevealed or EventTypes.PotsAwarded)
            .ToDictionary(f => f.StateVersion);
        var hands = 0;
        foreach (var u in t.Sink.Updates)
        {
            for (var i = 0; i < u.Events.Length; i++)
            {
                switch (u.Events[i])
                {
                    case ShowdownRevealed s:
                        var payload = frames[u.FirstVersion + i].Envelope.GetProperty("payload");
                        var seats = payload.GetProperty("hands").EnumerateArray().Select(h => h.GetProperty("seat").GetInt32());
                        Assert.Equal(s.Hands.Select(h => h.Seat), seats);
                        var live = u.State.Hand!.Players.Values.Where(p => !p.Folded).Select(p => p.Seat).Order();
                        Assert.Equal(live, s.Hands.Select(h => h.Seat).Order());
                        break;
                    case PotsAwarded p:
                        hands++;
                        Assert.Equal(p.ByForfeit, frames[u.FirstVersion + i].Envelope.GetProperty("payload").GetProperty("byForfeit").GetBoolean());
                        Assert.Equal(p.ByForfeit, !u.Events.OfType<ShowdownRevealed>().Any());
                        break;
                }
            }
        }
        Assert.True(hands > 0);
    }

    /// <summary>Valores de carta de outros assentos que a conexão viu (abertas e revelações), por assento.</summary>
    private static Dictionary<int, List<int>> KnownValuesOfOthers(IReadOnlyList<OutboundFrame> frames, TestConnection c)
    {
        var known = new Dictionary<int, List<int>>();
        foreach (var f in frames.Where(f => f.Type is not (EventTypes.PlayerHit or EventTypes.CardsRevealed)))
        {
            FrameChecks.Walk(f.Envelope.GetProperty("payload"), null, (obj, owner) =>
            {
                if (owner is { } seat && seat != c.Seat && obj.TryGetProperty("faceUp", out _) && obj.TryGetProperty("value", out var v)
                    && obj.GetProperty("origin").GetString() != "hit")
                    (known.TryGetValue(seat, out var list) ? list : known[seat] = []).Add(v.GetInt32());
            });
        }
        foreach (var f in frames.Where(f => f.Type == EventTypes.CardsRevealed))
            foreach (var r in f.Envelope.GetProperty("payload").GetProperty("reveals").EnumerateArray())
            {
                var seat = r.GetProperty("seat").GetInt32();
                if (seat == c.Seat) continue;
                var list = known.TryGetValue(seat, out var l) ? l : known[seat] = [];
                if (list.Count == 0) list.Add(r.GetProperty("value").GetInt32());
            }
        return known;
    }
}
