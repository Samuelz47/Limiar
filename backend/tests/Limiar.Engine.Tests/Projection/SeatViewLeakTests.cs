using Limiar.Engine.Cards;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Testing;

namespace Limiar.Engine.Tests.Projection;

/// <summary>
/// DoD de M1-T9: para todo estado gerado por 10.000 seeds, a <see cref="SeatView"/> do assento S
/// não contém valor de carta fechada de outro assento. Verificado de duas formas, para todo
/// observador (assentos 0..5 e visão pública):
/// <list type="number">
/// <item>Estrutural: carta fechada alheia é <see cref="HiddenCard"/>; as abertas são exatamente as que
/// a matriz de 04 A2.1 permite.</item>
/// <item>Não-interferência: trocar tudo o que S não pode saber (cartas fechadas dos outros, o slot
/// que eles escolheram, a ordem do baralho) não muda <b>nenhum byte</b> da view de S. Isso cobre
/// também canais laterais (ordem das cartas, flags, contadores) e qualquer campo que alguém
/// adicionar à view no futuro.</item>
/// </list>
/// </summary>
public class SeatViewLeakTests
{
    private const int Seeds = 10_000;
    private static readonly int?[] Viewers = [null, 0, 1, 2, 3, 4, 5];

    [Fact]
    public void SeatView_never_contains_closed_card_of_another_seat_for_10000_seeds()
    {
        var stages = new Dictionary<HandStateGen.Stage, int>();
        long views = 0, perturbed = 0, otherSeatChanged = 0, otherSeatChecks = 0;

        for (ulong seed = 0; seed < Seeds; seed++)
        {
            var state = HandStateGen.Generate(seed, out var stage);
            stages[stage] = stages.GetValueOrDefault(stage) + 1;
            var cardsBefore = Multiset(HandStateGen.AllCards(state));

            foreach (var viewer in Viewers)
            {
                var view = SeatViewProjector.Project(state, viewer);
                AssertStructure(state, viewer, view, seed);

                // Não-interferência.
                var rng = new SeededRandomSource(seed * 31 + (ulong)(viewer + 1 ?? 0));
                var other = Perturb(state, viewer, rng);
                Assert.Equal(cardsBefore, Multiset(HandStateGen.AllCards(other))); // continua um baralho válido
                var a = ViewDump.Of(view);
                var b = ViewDump.Of(SeatViewProjector.Project(other, viewer));
                if (a != b)
                    Assert.Fail($"seed={seed} stage={stage} viewer={viewer}: a view mudou ao trocar informação oculta.\n{a}\n{b}");

                views++;
                if (ViewDump.Of(state) != ViewDump.Of(other)) perturbed++;

                // Dente do teste: o dono das cartas trocadas enxerga a diferença (1 assento oculto por view).
                var hiddenSeats = HiddenSeats(state, viewer).ToArray();
                if (hiddenSeats.Length > 0)
                {
                    var seat = hiddenSeats[(int)(seed % (ulong)hiddenSeats.Length)];
                    otherSeatChecks++;
                    if (ViewDump.Of(SeatViewProjector.Project(state, seat)) != ViewDump.Of(SeatViewProjector.Project(other, seat)))
                        otherSeatChanged++;
                }
            }
        }

        // O gerador cobre todas as fases e a perturbação realmente troca informação oculta.
        foreach (var stage in Enum.GetValues<HandStateGen.Stage>())
            Assert.True(stages.GetValueOrDefault(stage) > Seeds / 20, $"Estágio {stage} pouco exercitado: {stages.GetValueOrDefault(stage)}");
        Assert.True(perturbed > views * 0.95, $"Perturbação trivial demais: {perturbed}/{views}");
        Assert.True(otherSeatChanged > otherSeatChecks * 0.5, $"Perturbação invisível até para o dono: {otherSeatChanged}/{otherSeatChecks}");
    }

    /// <summary>Oráculo independente de 04 A2.1 (não reutiliza o código do projetor).</summary>
    private static bool ClosedCardsPublic(HandState s, PlayerHand p) =>
        !p.Folded
        && s.Phase is HandPhase.Showdown or HandPhase.Payout or HandPhase.Complete
        && s.Players.Values.Count(x => !x.Folded) >= 2;

    private static IEnumerable<int> HiddenSeats(HandState s, int? viewer) =>
        s.ActionOrder.Where(seat => seat != viewer && !ClosedCardsPublic(s, s.Players[seat]));

    private static void AssertStructure(HandState s, int? viewer, SeatView view, ulong seed)
    {
        var ctx = $"seed={seed} viewer={viewer} phase={s.Phase}";
        Assert.Equal(s.Deck.Length, view.DeckCount);
        Assert.Equal(s.ActionOrder, view.Players.Select(p => p.Seat));

        foreach (var pv in view.Players)
        {
            var p = s.Players[pv.Seat];
            Assert.Equal(p.Initial.Length + p.Hits.Length, pv.CardCount);
            Assert.Equal(pv.Seat == viewer, pv.IsYou);

            if (pv.IsYou)
            {
                // Dono: as 3 iniciais em ordem de slot, com valor.
                for (var slot = 0; slot < p.Initial.Length; slot++)
                {
                    var c = pv.Cards[slot];
                    var (card, cslot) = c switch
                    {
                        OwnClosedCard o => (o.Card, (int?)o.Slot),
                        OpenCard o => (o.Card, o.Slot),
                        _ => throw new Xunit.Sdk.XunitException($"{ctx}: carta do dono sem valor ({c})."),
                    };
                    Assert.Equal(p.Initial[slot], card);
                    Assert.Equal(slot, cslot);
                }
                continue;
            }

            // Outros: nenhuma carta fechada do dono, nenhum slot, nenhuma escolha pendente.
            Assert.Null(pv.ChosenSlot);
            Assert.DoesNotContain(pv.Cards, c => c is OwnClosedCard);
            Assert.All(pv.Cards.OfType<OpenCard>(), c => Assert.Null(c.Slot));

            var closedPublic = ClosedCardsPublic(s, p);
            var closedSlots = Enumerable.Range(0, p.Initial.Length).Where(i => i != p.RevealedSlot).ToArray();
            var expectedOpen = new List<Card>(p.Hits);
            if (p.RevealedSlot is { } r) expectedOpen.Add(p.Initial[r]);
            if (closedPublic) expectedOpen.AddRange(closedSlots.Select(i => p.Initial[i]));

            Assert.True(closedPublic ? 0 == pv.Cards.Count(c => c is HiddenCard) : closedSlots.Length == pv.Cards.Count(c => c is HiddenCard),
                $"{ctx}: assento {pv.Seat} com contagem errada de cartas ocultas.");
            Assert.Equal(Multiset(expectedOpen), Multiset(pv.Cards.OfType<OpenCard>().Select(c => c.Card)));
        }
    }

    /// <summary>
    /// Troca tudo o que <paramref name="viewer"/> não pode saber: embaralha o multiconjunto
    /// {baralho + cartas fechadas ocultas} entre essas posições, permuta os slots dos outros
    /// (levando junto o slot revelado/escolhido) e troca a escolha pendente alheia.
    /// </summary>
    private static HandState Perturb(HandState s, int? viewer, SeededRandomSource rng)
    {
        var hidden = HiddenSeats(s, viewer).ToArray();
        var players = s.Players;

        foreach (var seat in hidden)
        {
            var p = players[seat];
            var perm = Shuffle([0, 1, 2], rng);
            var initial = new Card[3];
            for (var i = 0; i < 3; i++) initial[perm[i]] = p.Initial[i];
            int? Map(int? slot) => slot is { } x ? perm[x] : null;
            var chosen = s.Phase == HandPhase.ChoosingReveal && p.ChosenSlot is not null
                ? rng.NextInt(3)                       // escolha pendente: qualquer slot
                : Map(p.ChosenSlot);
            players = players.SetItem(seat, p with { Initial = [.. initial], RevealedSlot = Map(p.RevealedSlot), ChosenSlot = chosen });
        }

        // Pool oculto = baralho + cartas fechadas (não reveladas) dos assentos ocultos.
        var pool = new List<Card>(s.Deck);
        foreach (var seat in hidden)
        {
            var p = players[seat];
            pool.AddRange(Enumerable.Range(0, 3).Where(i => i != p.RevealedSlot).Select(i => p.Initial[i]));
        }
        var shuffled = new Queue<Card>(Shuffle(pool.ToArray(), rng));

        var deck = s.Deck.Select(_ => shuffled.Dequeue()).ToArray();
        foreach (var seat in hidden)
        {
            var p = players[seat];
            var initial = p.Initial.ToArray();
            for (var i = 0; i < 3; i++)
                if (i != p.RevealedSlot) initial[i] = shuffled.Dequeue();
            players = players.SetItem(seat, p with { Initial = [.. initial] });
        }
        Assert.Empty(shuffled);
        return s with { Players = players, Deck = [.. deck] };
    }

    private static T[] Shuffle<T>(T[] items, SeededRandomSource rng)
    {
        for (var i = items.Length - 1; i > 0; i--)
        {
            var j = rng.NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
        return items;
    }

    private static string Multiset(IEnumerable<Card> cards) =>
        string.Join(",", cards.Select(c => c.Value).Order());
}
