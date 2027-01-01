using System.Collections.Immutable;
using Limiar.Bots;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Simulator.Private;

namespace Limiar.Simulator.Tests;

/// <summary>Experimento da partida privada (<c>03</c> §3.12.5, PRV-14, PRV-28, PRV-29). Poucas partidas: não pesa no CI.</summary>
public class PrivateMatchTests
{
    private static readonly BotParameters Parameters =
        BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    private static MatchResult[] Play(PrivateScenario scenario, int matches = 100, ulong seed = 11, int maxHands = 200) =>
        PrivateExperiment.Play(scenario, Parameters, [seed], matches, maxHands: maxHands);

    // Linhas e exemplos de 03 §3.12.5: pessoas (com quem está na janela de recompra), lugares, bots usados.
    [Theory]
    [InlineData(2, 3, true, 2, 4, null, 1)]                          // A, B e 1 bot; o outro quebrou: entra um novo
    [InlineData(2, 3, true, 3, 4, null, 1)]                          // quebra outro e é trocado: 4 usados de 4
    [InlineData(2, 3, true, 4, 4, MatchEnd.BotQuotaSpent, 0)]        // cota gasta: acaba
    [InlineData(2, 3, true, 1, 4, null, 1)]                          // C sai: entra bot no lugar
    [InlineData(1, 2, true, 2, 4, MatchEnd.FewPeople, 0)]            // B sai: nunca só contra bots
    [InlineData(1, 4, true, 0, 4, MatchEnd.FewPeople, 0)]
    [InlineData(3, 3, false, 0, 4, MatchEnd.FewSeats, 0)]            // sem bots, 4 → 3
    [InlineData(4, 4, false, 0, 4, null, 0)]
    [InlineData(2, 2, true, 3, 4, MatchEnd.BotQuotaSpent, 0)]        // faltam 2 e resta 1: não compra só um
    [InlineData(2, 2, true, 2, 4, null, 2)]
    [InlineData(3, 3, true, 1, 2, null, 1)]                          // 0 trocas: a cota é 2, o bot do 3 + 1 é trocado 1 vez
    [InlineData(3, 3, true, 2, 2, MatchEnd.BotQuotaSpent, 0)]
    public void When_the_match_ends_follows_the_contract_table(
        int people, int seated, bool fill, int botsUsed, int quota, MatchEnd? end, int add) =>
        Assert.Equal((end, add), PrivateMatch.Decide(people, seated, fill, botsUsed, quota));

    [Theory]
    [InlineData(2, 0, 400)]
    [InlineData(2, 2, 800)]
    [InlineData(2, 4, 1200)]
    [InlineData(3, 2, 800)]
    public void Bank_never_puts_more_than_the_bot_quota(int people, int replacements, long ceiling)
    {
        // PRV-14. Um terceiro bot sentado ou um bot além da cota lançaria dentro da partida.
        var results = Play(new PrivateScenario(people, true, replacements, PrivateScenario.Unlimited), matches: 150);

        Assert.All(results, r => Assert.InRange(r.BankPut, 200, ceiling));
        Assert.All(results, r => Assert.Equal(r.BankPut, 200 * r.BotsUsed));
        Assert.Equal(ceiling, results.Max(r => r.BankPut));
    }

    [Fact]
    public void Nobody_pays_more_than_the_loss_limit_and_rebuys_stop_there()
    {
        var results = Play(new PrivateScenario(4, false, 2, PrivateScenario.Unlimited), matches: 50);

        // Sem bots, "recompra sempre" acaba: 200 de entrada e no máximo 5 recompras.
        Assert.All(results, r => Assert.Equal(MatchEnd.FewSeats, r.End));
        Assert.All(results, r => Assert.InRange(r.MaxPaidByPerson, PrivateMatch.EntryStack, PrivateMatch.DailyLossLimit));
        Assert.Contains(results, r => r.MaxPaidByPerson == PrivateMatch.DailyLossLimit);
        Assert.All(results, r => Assert.Equal((0, 0L), (r.BotsUsed, r.BankLoss)));
    }

    [Theory]
    [InlineData(Cooperation.None)]
    [InlineData(Cooperation.SharedCards)]
    [InlineData(Cooperation.SharedCardsIgnoringMates)]
    public void Same_seed_gives_the_same_matches_in_any_thread_order(Cooperation cooperation)
    {
        var scenario = new PrivateScenario(3, true, 1, 1, cooperation);
        var parallel = Play(scenario, matches: 12);
        var single = Enumerable.Range(0, 12)
            .Select(i => new PrivateMatch(scenario, Parameters, 11, i, maxHands: 200).Play());

        Assert.Equal(single, parallel);
    }

    [Fact]
    public void Projections_of_a_private_table_keep_hidden_cards_hidden()
    {
        // INV-12 (PROJ-01/02 no JSON do servidor) sobre a mesa privada; qualquer violação lança.
        var result = new PrivateMatch(new PrivateScenario(2, true, 4, 1), Parameters, 11, 0, projectionChecks: true).Play();

        Assert.True(result.Hands > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sharing_opens_only_the_cards_of_the_group(bool ignoreMates)
    {
        var table = TableState.Create(PrivateMatch.Config);
        var ctx = EngineContext.Create(new SeededRandomSource(5));
        for (var seat = 0; seat < 4; seat++)
            table = TableEngine.Apply(table, new SitDown(seat, $"p{seat}", 200, IsBot: seat >= 2), ctx).State;
        var hand = TableEngine.Apply(table, new StartHand(Guid.Empty), ctx).State.Hand!;

        var view = PrivateMatch.Share(SeatViewProjector.Project(hand, 0), hand, 0, new HashSet<int> { 0, 1 }, ignoreMates);

        var mate = view.Player(1)!;
        Assert.Equal(hand.Players[1].Initial.Select(c => c.Value),
            mate.Cards.Cast<OpenCard>().Select(c => c.Card.Value));
        Assert.Equal(ignoreMates, mate.Folded);
        foreach (var outsider in new[] { 2, 3 })
        {
            Assert.All(view.Player(outsider)!.Cards, c => Assert.IsType<HiddenCard>(c));
            Assert.False(view.Player(outsider)!.Folded);
        }
        Assert.Equal(HandPhase.ChoosingReveal, view.Phase);
    }
}
