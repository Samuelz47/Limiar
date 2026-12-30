using System.Collections.Immutable;
using Limiar.Contracts;
using BetAction = Limiar.Engine.Betting.BetAction;
using RemovalReason = Limiar.Engine.Table.RemovalReason;
using SeatStatus = Limiar.Engine.Table.SeatStatus;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;
using Limiar.Engine.Table;
using Limiar.Server.Projections;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Projections;

/// <summary>Tabela <see cref="EventRouting"/> (04 A2.2 item 4): todo evento de domínio tem rota e sai para todos.</summary>
public sealed class EventRoutingTests
{
    private static readonly IReadOnlyList<Type> DomainEventTypes = typeof(DomainEvent).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(DomainEvent).IsAssignableFrom(t))
        .OrderBy(t => t.FullName, StringComparer.Ordinal)
        .ToList();

    private static Card C(int v) => new((sbyte)v);

    /// <summary>Um exemplo de cada evento, montado sobre uma mesa com 6 assentos em mão.</summary>
    private static readonly Dictionary<Type, DomainEvent> Samples = new[]
    {
        (DomainEvent)new HandStarted(Guid.NewGuid(), 3, 0, 1, 10, [1, 2, 3, 4, 5, 0], 35),
        new AntesPosted([new AntePost(1, 10, false, 990), new AntePost(2, 5, true, 0), new AntePost(3, 10, false, 990)]),
        new LimitRolled(9),
        new CardsDealt([.. Enumerable.Range(0, 6).Select(s => new DealtHand(s, [C(s), C(1), C(-1)]))], 17),
        new RevealPhaseStarted(40, 1_796_320_810_000),
        new PlayerReady(2),
        new CardsRevealed([.. Enumerable.Range(0, 6).Select(s => new Reveal(s, s % 3, C(5), s == 4))]),
        new AutoActionTaken(3, "betTimeout"),
        new PlayerForfeited(3, true, 990),
        new TurnStarted(41, 1, HandPhase.Betting, 1, 1_796_320_820_000),
        new BetPlaced(1, BetAction.Raise, 110, 120, 870, 120, 180, false),
        new BettingRoundEnded(1, [new SeatAmount(1, 60)], [new Pot(120, [0, 1, 2]), new Pot(40, [1, 2])], false),
        new PlayerHit(1, C(-1), 4, 14),
        new PlayerStayed(1, true),
        new HitPhaseEnded(Engine.Events.HitPhaseEndReason.DeckEmpty),
        new PlayerSeated(2, "human-2", false, 600, SeatStatus.Waiting),
        new SeatStatusChanged(2, SeatStatus.SittingOut),
        new AfkStrikeChanged(3, 1),
        new PlayerRemoved(3, "human-3", RemovalReason.Afk, 990),
        new SeatFreed(3),
        new RebuyOffered(4, 1_796_320_871_000, 200, 1000),
        new PlayerRebought(4, 400, 400),
        new ShowdownRevealed(9, [new ShowdownHand(0, [C(2), C(5), C(1)], 1, [C(1)], 9, false, 4, 1)]),
        new PotsAwarded(false, [new PotAward(0, 250, [0, 1], [new SeatAmount(0, 125), new SeatAmount(1, 125)])],
            [new SeatAmount(0, 505), new SeatAmount(1, 125)])
        {
            Results = [new SeatResult(0, 125, 125, 380, SeatOutcome.Split), new SeatResult(1, 125, 125, 0, SeatOutcome.Split)],
        },
        new HandEnded(Guid.NewGuid(), 1_796_320_861_000),
        new HandCleared(Guid.NewGuid(), 0),
    }.ToDictionary(e => e.GetType());

    [Fact]
    public void Every_concrete_domain_event_has_a_route()
    {
        Assert.True(DomainEventTypes.Count >= 25);
        var missing = DomainEventTypes.Where(t => !EventRouting.Routes.ContainsKey(t)).Select(t => t.Name).ToList();
        Assert.True(missing.Count == 0, $"Sem rota em EventRouting: {string.Join(", ", missing)}");
        Assert.Equal(DomainEventTypes.ToHashSet(), EventRouting.Routes.Keys.ToHashSet());
    }

    [Fact]
    public void Routes_use_contract_event_types_and_follow_docs_03_section_3_6()
    {
        var wire = typeof(EventTypes).GetFields().Select(f => (string)f.GetRawConstantValue()!).ToHashSet();
        foreach (var (type, route) in EventRouting.Routes)
        {
            Assert.Contains(route.WireType, wire);
            if (route.OthersWireType is { } others) Assert.Contains(others, wire);
            Assert.True(route.Route == EventRoute.PerSeat || route.OthersWireType is null, type.Name);
        }

        // Individuais de 03 §3.6 / 04 A2.2: dado privado projetado por assento.
        Assert.Equal(
            new[] { typeof(CardsDealt), typeof(CardsRevealed), typeof(RebuyOffered), typeof(TurnStarted) }.ToHashSet(),
            EventRouting.Routes.Where(r => r.Value.Route == EventRoute.PerSeat).Select(r => r.Key).ToHashSet());
        Assert.Equal(EventRoute.TableAndSubject, EventRouting.Routes[typeof(PlayerRemoved)].Route);
        Assert.Equal(EventRoute.Table, EventRouting.Routes[typeof(ShowdownRevealed)].Route);
    }

    [Fact]
    public void Unrouted_event_type_fails_loudly()
    {
        Assert.Throws<InvalidOperationException>(() => EventRouting.For(new UnknownEvent()));
    }

    private sealed record UnknownEvent : DomainEvent;

    [Fact]
    public void Samples_cover_every_routed_event()
    {
        Assert.Equal(EventRouting.Routes.Keys.ToHashSet(), Samples.Keys.ToHashSet());
    }

    /// <summary>
    /// Cada tipo, sozinho num lote: o número e o tipo dos frames seguem a rota e cada conexão (6 assentos + espectador)
    /// recebe exatamente um frame da versão, que passa por todas as verificações de vazamento e de contrato.
    /// </summary>
    [Fact]
    public async Task Each_event_type_reaches_every_connection_exactly_once()
    {
        await using var t = new ProjectionTable(9);
        await t.SeatHumansAsync(6);
        var state = t.State;
        Assert.Equal(TablePhase.InHand, state.Phase);
        var connections = t.Connections;

        foreach (var (type, evt) in Samples)
        {
            var update = new TableUpdate(ProjectionTable.TableId, 500, 1_796_320_800_000, state, [evt]);
            var frames = t.Projector.Project(update);
            var route = EventRouting.Routes[type];

            var expected = route.Route switch
            {
                EventRoute.Table => 1,
                EventRoute.PerSeat => 7,
                _ => 2,
            };
            Assert.True(frames.Count == expected, $"{type.Name}: {frames.Count} frames");
            Assert.All(frames, f => Assert.Equal(500, f.StateVersion));
            Assert.All(frames, f => Assert.True(f.Type == route.WireType || f.Type == route.OthersWireType, $"{type.Name} → {f.Type}"));

            foreach (var c in connections)
            {
                var received = frames.Where(c.Receives).ToList();
                Assert.True(received.Count == 1, $"{type.Name}: {c.Name} recebeu {received.Count} frames");
                FrameChecks.AssertAll(received[0], c);
            }
        }
    }

    [Fact]
    public async Task RebuyOffer_goes_only_to_its_owner_with_the_wallet_balance()
    {
        await using var t = new ProjectionTable(9);
        await t.SeatHumansAsync(6);
        var frames = t.Projector.Project(new TableUpdate(ProjectionTable.TableId, 7, 1, t.State, [Samples[typeof(RebuyOffered)]]));

        var offer = Assert.Single(frames, f => f.Type == EventTypes.RebuyOffer);
        Assert.Equal(new FrameRecipient.Player(4, "human-4"), offer.Recipient);
        Assert.Equal(3_150, offer.Envelope.GetProperty("payload").GetProperty("walletBalance").GetInt64());
        Assert.All(frames.Where(f => f != offer), f => Assert.Equal(EventTypes.SeatChanged, f.Type));
    }

    [Fact]
    public async Task PlayerRemoved_goes_to_the_group_without_the_subject_and_to_the_subject_once()
    {
        await using var t = new ProjectionTable(9);
        await t.SeatHumansAsync(6);
        var frames = t.Projector.Project(new TableUpdate(ProjectionTable.TableId, 7, 1, t.State, [Samples[typeof(PlayerRemoved)]]));

        Assert.Equal(2, frames.Count);
        Assert.Equal(new FrameRecipient.GroupExcept(["human-3"]), frames[0].Recipient);
        Assert.Equal(new FrameRecipient.Player(3, "human-3"), frames[1].Recipient);
        Assert.Equal(frames[0].Json, frames[1].Json);
    }

    [Fact]
    public async Task Rosters_follow_seat_changes_inside_the_batch()
    {
        await using var t = new ProjectionTable(9);
        await t.SeatHumansAsync(6);
        var state = t.State;
        // Removido no meio do lote: antes da remoção recebe a versão individual; depois, só a pública.
        var removedThenTurn = new TableUpdate(ProjectionTable.TableId, 10, 1, state with
        {
            Seats = state.Seats.SetItem(5, state.Seats[5]! with { Status = SeatStatus.Leaving }),
        }, [new TurnStarted(90, 0, HandPhase.Betting, 1, 2), new PlayerRemoved(5, "human-5", RemovalReason.Left, 0),
            new TurnStarted(91, 1, HandPhase.Betting, 1, 3)]);
        var frames = t.Projector.Project(removedThenTurn);

        Assert.Contains(frames, f => f.StateVersion == 10 && f.Recipient == new FrameRecipient.Player(5, "human-5"));
        Assert.DoesNotContain(frames, f => f.StateVersion == 12 && f.Recipient == new FrameRecipient.Player(5, "human-5"));
        var publicV12 = Assert.Single(frames, f => f.StateVersion == 12 && f.Recipient is FrameRecipient.GroupExcept);
        Assert.False(((FrameRecipient.GroupExcept)publicV12.Recipient).Excludes("human-5"));
        // Turno já encerrado no próprio lote: ninguém recebe `legal`.
        Assert.All(frames.Where(f => f.StateVersion == 10), f => Assert.DoesNotContain("\"canCheck\"", f.Json, StringComparison.Ordinal));

        // Sentado no meio do lote: antes de sentar não é destinatário individual.
        var seatedLater = new TableUpdate(ProjectionTable.TableId, 20, 1, state,
            [new TurnStarted(92, 0, HandPhase.Betting, 1, 2), new PlayerSeated(5, "human-5", false, 600, SeatStatus.Waiting)]);
        Assert.Equal(6, t.Projector.Project(seatedLater).Count(f => f.StateVersion == 20)); // 5 assentos + público
    }

    [Fact]
    public void Opaque_directory_hides_internal_ids_and_is_stable_per_table()
    {
        var dir = new OpaquePlayerDirectory(ProjectionTable.DirectorySecret);
        var a = dir.Describe("tbl_1", "bot-3");
        Assert.Equal(a, dir.Describe("tbl_1", "bot-3"));
        Assert.NotEqual(a.PublicId, dir.Describe("tbl_2", "bot-3").PublicId);
        Assert.NotEqual(a.PublicId, dir.Describe("tbl_1", "human-3").PublicId);
        Assert.DoesNotContain("bot", a.PublicId + a.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("^p_[0-9a-f]{12}$", a.PublicId);
        Assert.True(Limiar.Server.Auth.DisplayNames.IsGenerated(a.DisplayName), a.DisplayName);
        Assert.Throws<ArgumentException>(() => new OpaquePlayerDirectory(new byte[31]));
    }

    [Fact]
    public async Task Projection_is_deterministic()
    {
        await using var t = new ProjectionTable(19);
        await t.SeatHumansAsync(6);
        await t.PlayHandAsync(HandScript.ToShowdown(foldAt: 2));
        var again = new Projector(new OpaquePlayerDirectory(ProjectionTable.DirectorySecret), new FixedWallet(3_150));

        var replay = t.Sink.Updates.SelectMany(again.Project).Select(f => (f.Recipient.ToString(), f.Json));
        Assert.Equal(t.Frames.Select(f => (f.Recipient.ToString(), f.Json)), replay);
    }
}
