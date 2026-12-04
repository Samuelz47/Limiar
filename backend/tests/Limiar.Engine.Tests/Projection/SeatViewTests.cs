using System.Collections;
using System.Reflection;
using Limiar.Engine.Cards;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Projection;

/// <summary>Casos de exemplo da matriz de visibilidade (04 A2.1) aplicada pela <see cref="SeatView"/>.</summary>
public class SeatViewTests
{
    // Botão 5 → ordem de ação 0,1,2,3. Baralho Sequential (valor = índice % 7 + 1), 1 carta por vez:
    //   assento 0: [1, 5, 2]   assento 1: [2, 6, 3]   assento 2: [3, 7, 4]   assento 3: [4, 1, 5]
    private static EngineResult Dealt(out EngineContext ctx)
    {
        ctx = Rigged(1, Sequential());
        return HandEngine.Start(Setup(5, 10, 0, 1, 2, 3), ctx).Ok();
    }

    /// <summary>Todos escolhem: 0→slot 1 (5), 1→slot 0 (2), 2→slot 2 (4), 3→slot 1 (1).</summary>
    private static HandState Revealed()
    {
        var r = Dealt(out var ctx);
        foreach (var (seat, slot) in new[] { (0, 1), (1, 0), (2, 2), (3, 1) })
            r = r.Then(new ChooseReveal(seat, slot), ctx).Ok();
        Assert.Equal(HandPhase.Betting, r.State.Phase);
        return r.State;
    }

    private static HandState WithHits(HandState s, int seat, params sbyte[] hits) =>
        s with { Players = s.Players.SetItem(seat, s.Players[seat] with { Hits = [.. hits.Select(v => new Card(v))] }) };

    private static HandState WithFolded(HandState s, params int[] seats) =>
        seats.Aggregate(s, (acc, seat) => acc with { Players = acc.Players.SetItem(seat, acc.Players[seat] with { Folded = true }) });

    private static sbyte[] Values(PlayerView p) => p.Cards.Select(c => c switch
    {
        OpenCard o => o.Card.Value,
        OwnClosedCard o => o.Card.Value,
        _ => (sbyte)99, // marcador de carta oculta (não existe valor 99)
    }).ToArray();

    /// <summary>
    /// Forma legível de cada carta (os construtores são internos ao engine de propósito):
    /// <c>?</c> oculta · <c>own:v@slot</c> fechada do dono · <c>reveal|hit|showdown:v[@slot]</c> aberta.
    /// </summary>
    private static string[] Show(PlayerView p) => p.Cards.Select(c => c switch
    {
        HiddenCard => "?",
        OwnClosedCard o => $"own:{o.Card.Value}@{o.Slot}",
        OpenCard o => $"{o.Origin.ToString().ToLowerInvariant()}:{o.Card.Value}" + (o.Slot is { } sl ? $"@{sl}" : ""),
        _ => throw new InvalidOperationException(c.GetType().Name),
    }).ToArray();

    [Fact]
    public void Dealing_owner_sees_three_own_cards_with_slots_and_others_only_hidden()
    {
        var view = SeatViewProjector.Project(Dealt(out _).State, 0);

        var you = Assert.IsType<PlayerView>(view.You);
        Assert.Equal(0, you.Seat);
        Assert.Equal(["own:1@0", "own:5@1", "own:2@2"], Show(you));
        foreach (var other in view.Players.Where(p => !p.IsYou))
        {
            Assert.Equal(3, other.CardCount);
            Assert.Equal(["?", "?", "?"], Show(other));
        }
        Assert.Equal(35 - 12, view.DeckCount);
        Assert.Equal(HandPhase.ChoosingReveal, view.Phase);
        Assert.Equal([0, 1, 2, 3], view.ActionOrder.ToArray());
    }

    [Fact]
    public void Pending_choice_is_visible_only_to_its_owner()
    {
        var r = Dealt(out var ctx).Then(new ChooseReveal(1, 2), ctx).Ok();

        var own = SeatViewProjector.Project(r.State, 1).Player(1)!;
        Assert.True(own.HasChosenReveal);
        Assert.Equal(2, own.ChosenSlot);
        Assert.All(own.Cards, c => Assert.IsType<OwnClosedCard>(c)); // escolher não abre a carta

        var seen = SeatViewProjector.Project(r.State, 0).Player(1)!;
        Assert.True(seen.HasChosenReveal); // público (PlayerReady)
        Assert.Null(seen.ChosenSlot);
        Assert.Equal(["?", "?", "?"], Show(seen));

        Assert.False(SeatViewProjector.Project(r.State, 0).Player(2)!.HasChosenReveal);
    }

    [Fact]
    public void After_reveal_others_see_hidden_hidden_then_revealed_card_without_slot()
    {
        var view = SeatViewProjector.Project(Revealed(), 0);

        var you = view.You!;
        Assert.Equal(["own:1@0", "reveal:5@1", "own:2@2"], Show(you));
        Assert.Null(you.ChosenSlot); // janela fechada: só RevealedSlot importa, e ele está na carta

        var seat1 = view.Player(1)!;
        Assert.Equal(["?", "?", "reveal:2"], Show(seat1));
        Assert.Equal([99, 99, 4], Values(view.Player(2)!));
        Assert.Equal([99, 99, 1], Values(view.Player(3)!));
        Assert.All(view.Players, p => Assert.False(p.RevealAuto));
    }

    [Fact]
    public void Position_of_revealed_card_does_not_depend_on_chosen_slot()
    {
        var bySlot = Enumerable.Range(0, 3).Select(slot =>
        {
            // Assento 1 com três cartas iguais ao valor revelado em todas as posições: só o slot muda.
            var s = Revealed();
            var p = s.Players[1] with { Initial = [new Card(3), new Card(3), new Card(3)], ChosenSlot = slot, RevealedSlot = slot };
            return ViewDump.Of(SeatViewProjector.Project(s with { Players = s.Players.SetItem(1, p) }, 0));
        }).Distinct();
        Assert.Single(bySlot);
    }

    [Fact]
    public void Timeout_reveal_is_public_as_auto()
    {
        var r = Dealt(out var ctx);
        r = r.Then(new ChooseReveal(0, 0), ctx).Then(new ChooseReveal(1, 0), ctx).Then(new ChooseReveal(2, 0), ctx).Ok();
        r = r.Then(new TurnTimeout(r.State.TurnId), ctx).Ok();

        var view = SeatViewProjector.Project(r.State, 0);
        Assert.True(view.Player(3)!.RevealAuto);
        Assert.Single(view.Player(3)!.Cards.OfType<OpenCard>());
        Assert.False(view.Player(1)!.RevealAuto);
    }

    [Fact]
    public void Hits_are_open_to_everyone_in_draw_order()
    {
        var s = WithHits(Revealed(), 2, -1, 6) with { Phase = HandPhase.HitOrStay, BettingRound = null };

        foreach (var viewer in new int?[] { null, 0, 2 })
        {
            var p = SeatViewProjector.Project(s, viewer).Player(2)!;
            Assert.Equal(5, p.CardCount);
            Assert.Equal(["hit:-1", "hit:6"], Show(p)[3..]);
        }
        // Para os outros, as iniciais continuam ocultas.
        Assert.Equal([99, 99, 4, -1, 6], Values(SeatViewProjector.Project(s, 0).Player(2)!));
    }

    [Theory]
    [InlineData(HandPhase.Showdown)]
    [InlineData(HandPhase.Payout)]
    [InlineData(HandPhase.Complete)]
    public void Showdown_opens_closed_cards_of_non_folded_only(HandPhase phase)
    {
        var s = WithFolded(Revealed(), 3) with { Phase = phase, BettingRound = null };
        var view = SeatViewProjector.Project(s, 0);

        Assert.Equal(["showdown:6", "showdown:3", "reveal:2"], Show(view.Player(1)!));
        Assert.Equal(["showdown:3", "showdown:7", "reveal:4"], Show(view.Player(2)!));
        // Desistente: nunca (04 A2.1).
        Assert.Equal([99, 99, 1], Values(view.Player(3)!));
        // O dono vê as próprias abertas, com slot.
        Assert.Equal(["showdown:1@0", "reveal:5@1", "showdown:2@2"], Show(view.You!));
        // O desistente continua vendo as próprias como fechadas.
        Assert.Equal(2, SeatViewProjector.Project(s, 3).You!.Cards.Count(c => c is OwnClosedCard));
    }

    [Theory]
    [InlineData(HandPhase.Payout)]
    [InlineData(HandPhase.Complete)]
    public void Win_by_forfeit_never_opens_closed_cards(HandPhase phase)
    {
        // PROJ-03 no nível do engine: W.O. → nem o vencedor nem os desistentes mostram as fechadas.
        var s = WithFolded(Revealed(), 0, 2, 3) with { Phase = phase, BettingRound = null };
        foreach (var viewer in new int?[] { null, 0, 2, 3 })
        {
            var view = SeatViewProjector.Project(s, viewer);
            foreach (var p in view.Players.Where(p => !p.IsYou))
                Assert.Equal(2, p.Cards.Count(c => c is HiddenCard));
        }
    }

    [Fact]
    public void Showdown_phase_with_one_survivor_is_treated_as_forfeit()
    {
        var s = WithFolded(Revealed(), 1, 2, 3) with { Phase = HandPhase.Showdown };
        Assert.Equal([99, 99, 5], Values(SeatViewProjector.Project(s, 1).Player(0)!));
    }

    [Fact]
    public void Public_view_has_no_owner_and_no_closed_values()
    {
        var view = SeatViewProjector.Project(Revealed(), null);
        Assert.Null(view.ViewerSeat);
        Assert.Null(view.You);
        Assert.False(view.IsYourTurn);
        Assert.All(view.Players, p =>
        {
            Assert.False(p.IsYou);
            Assert.Equal(2, p.Cards.Count(c => c is HiddenCard));
            Assert.DoesNotContain(p.Cards, c => c is OwnClosedCard);
        });
    }

    [Fact]
    public void Seat_outside_the_hand_gets_the_public_view()
    {
        var s = Revealed(); // assentos 4 e 5 não participam
        var asSeat4 = SeatViewProjector.Project(s, 4);
        Assert.Null(asSeat4.You);
        Assert.Null(asSeat4.Player(4));
        Assert.Equal(ViewDump.Of(SeatViewProjector.Project(s, null).Players), ViewDump.Of(asSeat4.Players));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void Seat_out_of_range_is_rejected(int seat) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SeatViewProjector.Project(Revealed(), seat));

    [Fact]
    public void Null_state_is_rejected() =>
        Assert.Throws<ArgumentNullException>(() => SeatViewProjector.Project(null!, 0));

    [Fact]
    public void Public_fields_mirror_the_state()
    {
        var s = Revealed() with { ToActSeat = 2, TurnId = 57, TurnDeadlineMs = Now + 10_000 };
        s = s with { Players = s.Players.SetItem(2, s.Players[2] with { Stack = 420, RoundContrib = 120, HandContrib = 130, AllIn = false, Stayed = true }) };

        var view = SeatViewProjector.Project(s, 2);
        Assert.Equal((HandId, 418L, 2, HandPhase.Betting, (int?)1, 10L, 5, 0), (view.HandId, view.HandNumber, view.ViewerSeat!.Value, view.Phase, view.BettingRound, view.Ante, view.ButtonSeat, view.FirstToActSeat));
        Assert.Equal(s.Limit, view.Limit);
        Assert.Equal((2, 57L, Now + 10_000), (view.ToActSeat!.Value, view.TurnId, view.TurnDeadlineMs));
        Assert.True(view.IsYourTurn);
        Assert.False(SeatViewProjector.Project(s, 0).IsYourTurn);

        var p = SeatViewProjector.Project(s, 0).Player(2)!;
        Assert.Equal((420L, 130L, 120L, false, false, true), (p.Stack, p.HandContrib, p.RoundContrib, p.Folded, p.AllIn, p.Stayed));
    }

    [Fact]
    public void Project_is_pure()
    {
        var s = WithHits(Revealed(), 1, 7) with { Phase = HandPhase.Showdown };
        var before = Dump(s);
        foreach (var viewer in new int?[] { null, 0, 1, 2, 3, 4, 5 })
        {
            Assert.Equal(ViewDump.Of(SeatViewProjector.Project(s, viewer)), ViewDump.Of(SeatViewProjector.Project(s, viewer)));
            Assert.Equal(before, Dump(s));
        }
    }

    // ---- Garantias de tipo (04 A2.2 item 1; A2.3) ----

    [Fact]
    public void HiddenCard_has_no_value_slot_or_id()
    {
        var props = typeof(HiddenCard).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name);
        Assert.Equal(["FaceUp"], props);
        Assert.Empty(typeof(HiddenCard).GetFields(BindingFlags.Public | BindingFlags.Instance));
    }

    [Fact]
    public void Card_types_cannot_be_created_outside_the_engine()
    {
        foreach (var t in new[] { typeof(SeatCard), typeof(HiddenCard), typeof(OwnClosedCard), typeof(OpenCard) })
            Assert.DoesNotContain(t.GetConstructors(BindingFlags.Public | BindingFlags.Instance), c => c.GetParameters().All(p => p.ParameterType != t));
        Assert.DoesNotContain(typeof(HiddenCard).GetFields(BindingFlags.Public | BindingFlags.Static), _ => true);
    }

    [Fact]
    public void Card_values_appear_in_views_only_inside_SeatCard()
    {
        // Nenhum caminho de SeatView/PlayerView chega a um Card a não ser por uma SeatCard: o baralho
        // (só DeckCount) e as cartas cruas da HandState não têm como vazar.
        foreach (var root in new[] { typeof(SeatView), typeof(PlayerView) })
            foreach (var prop in root.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var t = prop.PropertyType;
                var element = t.IsGenericType && typeof(IEnumerable).IsAssignableFrom(t) ? t.GetGenericArguments()[0] : t;
                Assert.False(element == typeof(Card) || element == typeof(HandState) || element == typeof(PlayerHand),
                    $"{root.Name}.{prop.Name} expõe {t.Name}");
            }
    }

    [Fact]
    public void Views_never_expose_total_busted_or_rank()
    {
        // 04 A2.3: total/busted/rank dependem das fechadas e só existem no ShowdownRevealed.
        var forbidden = new[] { "Total", "Busted", "Rank", "Deck", "Profile", "IsBot" };
        foreach (var t in new[] { typeof(SeatView), typeof(PlayerView), typeof(OpenCard), typeof(OwnClosedCard) })
            Assert.DoesNotContain(t.GetProperties().Select(p => p.Name), name => forbidden.Contains(name));
    }
}
