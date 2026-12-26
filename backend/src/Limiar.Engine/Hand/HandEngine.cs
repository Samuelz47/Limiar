using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Rng;

namespace Limiar.Engine.Hand;

/// <summary>
/// Função de transição pura da mão: <c>(HandState, EngineCommand) → (HandState, DomainEvent[])</c>
/// (regra de ouro 2, 03 §1). Sem I/O, sem relógio, sem RNG global: tempo chega como dado e
/// aleatoriedade via <see cref="EngineContext"/>. Nunca altera o estado recebido.
/// </summary>
public static class HandEngine
{
    /// <summary>
    /// Fase <c>Dealing</c> inteira (01 §5 passos 1–4, 03 §2.2): antes → limite → 3 cartas por
    /// jogador em 3 voltas na ordem de ação → abre a janela de escolha de 10 s.
    /// </summary>
    public static EngineResult Start(HandSetup setup, EngineContext ctx)
    {
        Validate(setup);

        var order = SeatOrder.FromButton(setup.ButtonSeat, setup.Participants.Select(p => p.Seat));
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.Add(new HandStarted(setup.HandId, setup.HandNumber, setup.ButtonSeat, order[0], setup.Ante,
            order, DeckFactory.Size));

        // 1. Ante: dinheiro morto; quem tem stack ≤ ante entra all-in com o que tem (BET-10).
        var stacks = setup.Participants.ToDictionary(p => p.Seat, p => p.Stack);
        var posted = ImmutableArray.CreateBuilder<AntePost>(order.Length);
        foreach (var seat in order)
        {
            var amount = Math.Min(setup.Ante, stacks[seat]);
            posted.Add(new AntePost(seat, amount, AllIn: amount == stacks[seat], Stack: stacks[seat] - amount));
        }
        events.Add(new AntesPosted(posted.ToImmutable()));

        // 2. Limite: sorteado depois do ante e antes da distribuição (01 §3).
        var limit = LimitRoller.Roll(ctx.Rng);
        events.Add(new LimitRolled(limit));

        // 3. Distribuição: baralho novo por mão, 1 carta por vez na ordem de ação, 3 voltas.
        var deck = ctx.Deck.NewDeck();
        var needed = order.Length * HandRules.InitialCards;
        if (deck.Count < needed)
            throw new InvalidOperationException($"Baralho com {deck.Count} cartas; a distribuição exige {needed}.");
        var dealt = order.ToDictionary(s => s, _ => new Card[HandRules.InitialCards]);
        var next = 0;
        for (var round = 0; round < HandRules.InitialCards; round++)
            foreach (var seat in order)
                dealt[seat][round] = deck[next++];
        var remaining = deck.Skip(next).ToImmutableArray();
        events.Add(new CardsDealt(
            order.Select(s => new DealtHand(s, [.. dealt[s]])).ToImmutableArray(), remaining.Length));

        // 4. Janela de escolha da carta revelada.
        var turnId = setup.LastTurnId + 1;
        var deadline = setup.NowMs + HandRules.TurnTimeoutMs;
        events.Add(new RevealPhaseStarted(turnId, deadline));

        var players = posted.ToImmutableDictionary(
            a => a.Seat,
            a => new PlayerHand(
                Seat: a.Seat,
                Stack: stacks[a.Seat] - a.Amount,
                Initial: [.. dealt[a.Seat]],
                ChosenSlot: null,
                RevealedSlot: null,
                RevealAuto: false,
                Hits: [],
                Folded: false,
                Stayed: false,
                AllIn: a.AllIn,
                HandContrib: a.Amount,
                RoundContrib: 0));

        var state = new HandState(
            HandId: setup.HandId,
            HandNumber: setup.HandNumber,
            Ante: setup.Ante,
            ButtonSeat: setup.ButtonSeat,
            Limit: limit,
            Deck: remaining,
            ActionOrder: order,
            Players: players,
            Phase: HandPhase.ChoosingReveal,
            BettingRound: null,
            ToActSeat: null,
            TurnId: turnId,
            TurnDeadlineMs: deadline);

        return EngineResult.Success(state, events.ToImmutable());
    }

    /// <summary>Aplica um comando à mão. Comando inválido → erro, mesmo estado, nenhum evento.</summary>
    public static EngineResult Apply(HandState state, EngineCommand command, EngineContext ctx)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(ctx);

        return (state.Phase, command) switch
        {
            (HandPhase.ChoosingReveal, ChooseReveal c) => RevealPhase.Choose(state, c, ctx),
            (HandPhase.ChoosingReveal, TurnTimeout t) => RevealPhase.Timeout(state, t, ctx),
            (HandPhase.Betting, PlaceBet b) => BettingRound.Place(state, b, ctx),
            (HandPhase.Betting, TurnTimeout t) => BettingRound.Timeout(state, t, ctx),
            (HandPhase.HitOrStay, HitOrStay h) => HitOrStayPhase.Decide(state, h, ctx),
            (HandPhase.HitOrStay, TurnTimeout t) => HitOrStayPhase.Timeout(state, t, ctx),
            (HandPhase.ChoosingReveal or HandPhase.Betting or HandPhase.HitOrStay, Forfeit f) => ForfeitAction.Apply(state, f, ctx),
            // Timeout fora de uma janela/turno ativo é sempre obsoleto (AFK-05): descartado.
            (_, TurnTimeout) => EngineResult.Fail(state, EngineError.StaleTurn),
            _ => EngineResult.Fail(state, EngineError.WrongPhase),
        };
    }

    private static void Validate(HandSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (setup.Ante <= 0)
            throw new ArgumentOutOfRangeException(nameof(setup), "Ante deve ser > 0.");
        if (setup.ButtonSeat is < 0 or >= HandRules.SeatCount)
            throw new ArgumentOutOfRangeException(nameof(setup), "Botão fora de 0..5.");
        var ps = setup.Participants;
        if (ps.IsDefault || ps.Length is < HandRules.MinPlayers or > HandRules.MaxPlayers)
            throw new ArgumentException($"A mão exige de {HandRules.MinPlayers} a {HandRules.MaxPlayers} jogadores.", nameof(setup));
        if (ps.Any(p => p.Seat is < 0 or >= HandRules.SeatCount))
            throw new ArgumentException("Assento fora de 0..5.", nameof(setup));
        if (ps.Select(p => p.Seat).Distinct().Count() != ps.Length)
            throw new ArgumentException("Assento repetido.", nameof(setup));
        if (ps.Any(p => p.Stack <= 0))
            throw new ArgumentException("Todo participante precisa de stack > 0 (01 §4).", nameof(setup));
    }
}
