using System.Collections.Immutable;
using Limiar.Bots;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Simulator.Private;

namespace Limiar.Simulator.Tests;

/// <summary>Experimento da partida privada (<c>03</c> §3.12.5, PRV-14, PRV-28). Poucas partidas: não pesa no CI.</summary>
public class PrivateMatchTests
{
    private static readonly BotParameters Parameters =
        BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    private static MatchResult[] Play(PrivateScenario scenario, int matches = 100, ulong seed = 11, int maxHands = 200) =>
        PrivateExperiment.Play(scenario, Parameters, [seed], matches, maxHands: maxHands);

    [Theory]
    [InlineData(2, 0, 400)]
    [InlineData(2, 1, 600)]
    [InlineData(2, 4, 1200)]
    [InlineData(3, 0, 400)]
    public void Bank_never_puts_more_than_the_rule_allows(int people, int replacements, long ceiling)
    {
        // Sem recompra, o lugar de quem quebra é completado por bot; é o caminho que leva a banca ao teto.
        var results = Play(new PrivateScenario(people, true, replacements, HumanRebuys: 0), matches: 150);

        Assert.All(results, r => Assert.InRange(r.BankPut, 200, ceiling));
        Assert.All(results, r => Assert.True(r.BankLoss <= r.BankPut));
        Assert.Equal(ceiling, results.Max(r => r.BankPut));
    }

    [Fact]
    public void Under_the_contract_a_broken_bot_ends_the_match_and_is_not_replaced()
    {
        var results = Play(new PrivateScenario(2, true, 0, PrivateScenario.Unlimited));

        // 2 pessoas com recompra sem fim: só um bot quebrado encerra, e a banca pôs os 2 do começo.
        Assert.All(results, r => Assert.True(r.End is MatchEnd.BotBroke or MatchEnd.Capped));
        Assert.All(results, r => Assert.Equal(2, r.BotsSeated));
        Assert.Contains(results, r => r.End == MatchEnd.BotBroke);
    }

    [Fact]
    public void Four_people_without_bots_end_at_the_first_bust_and_never_with_endless_rebuys()
    {
        var once = Play(new PrivateScenario(4, false, 0, 0), matches: 50);
        Assert.All(once, r => Assert.True(r.End is MatchEnd.FewSeats or MatchEnd.FewPeople));
        Assert.All(once, r => Assert.Equal((0, 0L), (r.BotsSeated, r.BankLoss)));

        var endless = Play(new PrivateScenario(4, false, 0, PrivateScenario.Unlimited), matches: 5, maxHands: 100);
        Assert.All(endless, r => Assert.Equal((MatchEnd.Capped, 100), (r.End, r.Hands)));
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
