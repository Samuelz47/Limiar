using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Rng;
using Limiar.Engine.Testing;

namespace Limiar.Bots.Tests;

/// <summary>Fonte de aleatoriedade roteirizada: devolve os valores dados, em ordem; depois, 0.</summary>
internal sealed class ScriptedRandomSource(params int[] values) : IRandomSource
{
    private int _next;

    public int NextInt(int maxExclusive)
    {
        var v = _next < values.Length ? values[_next++] : 0;
        if (v < 0 || v >= maxExclusive)
            throw new InvalidOperationException($"Valor roteirizado {v} fora de [0, {maxExclusive}).");
        return v;
    }
}

internal static class BotKit
{
    public static readonly Guid HandId = Guid.Parse("0f3c2a91-7d4e-4b6a-9c51-2e8f6d7a1b03");

    public static readonly BotParameters Params =
        BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    /// <summary>Parâmetros reais sem o ruído ε, para verificar a tabela de 01 §9.3 literalmente.</summary>
    public static readonly BotParameters NoNoise = Params with { NoiseEpsilon = 0 };

    public static readonly BotProfile[] Profiles = Enum.GetValues<BotProfile>();

    /// <summary>
    /// Mão real (pelo <see cref="HandEngine"/>) com assentos 0..n−1, botão no último (ordem de ação 0, 1, …),
    /// limite <paramref name="limit"/>, mãos e cartas mostradas dadas. Termina em Apostas 1, vez do assento 0.
    /// O resto do baralho é a composição de 01 §2 menos as cartas distribuídas.
    /// </summary>
    public static (HandState State, EngineContext Ctx) Betting1(
        int limit, sbyte[][] hands, int[] revealSlots, long[]? stacks = null, long ante = 10)
    {
        var (state, ctx) = Dealt(limit, hands, stacks, ante);
        for (var seat = 0; seat < hands.Length; seat++)
            state = Ok(HandEngine.Apply(state, new ChooseReveal(seat, revealSlots[seat]), ctx));
        Assert.Equal(HandPhase.Betting, state.Phase);
        return (state, ctx);
    }

    /// <summary>Mão recém-distribuída (janela de escolha aberta).</summary>
    public static (HandState State, EngineContext Ctx) Dealt(int limit, sbyte[][] hands, long[]? stacks = null, long ante = 10)
    {
        var n = hands.Length;
        var deck = new List<sbyte>();
        for (var round = 0; round < HandRules.InitialCards; round++)
            for (var seat = 0; seat < n; seat++)
                deck.Add(hands[seat][round]);
        var rest = DeckFactory.CreateOrdered().Select(c => c.Value).ToList();
        foreach (var v in deck)
            Assert.True(rest.Remove(v), $"Carta {v} além da composição de 01 §2.");
        deck.AddRange(rest);

        var ctx = new EngineContext(new ScriptedRandomSource(limit - LimitRoller.Min), new RiggedDeckProvider([.. deck]));
        var setup = new HandSetup(HandId, 1, ante, n - 1,
            [.. Enumerable.Range(0, n).Select(s => new SeatStack(s, stacks?[s] ?? 1000))], 1_796_320_800_000);
        var state = HandEngine.Start(setup, ctx).State;
        Assert.Equal(limit, state.Limit);
        return (state, ctx);
    }

    /// <summary>Todos dão check na rodada em curso (só vale se ninguém apostou).</summary>
    public static HandState AllCheck(HandState state, EngineContext ctx)
    {
        var round = state.BettingRound;
        while (state.Phase == HandPhase.Betting && state.BettingRound == round)
            state = Ok(HandEngine.Apply(state, new PlaceBet(state.ToActSeat!.Value, state.TurnId, BetAction.Check), ctx));
        return state;
    }

    public static HandState Ok(EngineResult r)
    {
        Assert.True(r.Ok, $"Esperava sucesso, veio {r.Error}");
        return r.State;
    }

    /// <summary>
    /// Segredo fixo de teste. 32 zeros dão a mesma HMAC da chave vazia (preenchimento do HMAC), que os testes
    /// usavam antes de o segredo ser obrigatório: as sementes e as decisões esperadas não mudam.
    /// </summary>
    public static readonly byte[] TestSecret = new byte[BotSeed.MinSecretBytes];

    /// <summary>O contexto que o servidor montaria para o bot no assento <paramref name="seat"/>.</summary>
    public static BotContext Context(HandState state, int seat, BotProfile profile, IRandomSource? rng = null) =>
        new(SeatViewProjector.Project(state, seat),
            BettingRules.Legal(state, seat),
            profile,
            rng ?? new SeededRandomSource(BotSeed.Compute(state.HandId, seat, state.TurnId, TestSecret)));

    public static BotDecision Decide(BotParameters p, HandState state, int seat, BotProfile profile, IRandomSource? rng = null) =>
        new BotPolicy(p).Decide(Context(state, seat, profile, rng))
        ?? throw new Xunit.Sdk.XunitException("Esperava uma decisão do bot.");

    // ---- Cenário de 01 §9.4 (BOT-01): L = 9; bot 3, 4, 1; oponentes mostram 7, 5, 2 (2 fechadas cada).
    public static readonly sbyte[][] Bot01Hands = [[3, 4, 1], [7, 1, 1], [5, 2, 2], [2, 3, 3]];
    public static readonly int[] Bot01Reveals = [0, 0, 0, 0];
}
