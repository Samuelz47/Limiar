using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;

namespace Limiar.Engine.Hand;

/// <summary>
/// Fase de compras (01 §5.3, §5.5, §7; 03 §2.2). Em cada volta, na ordem de ação, quem ainda não
/// parou e não desistiu escolhe <c>Hit</c> ou <c>Stay</c>. All-in participa; estourado também. A
/// vez é sempre de um assento por vez (<see cref="HandState.ToActSeat"/>), então a "volta" não
/// precisa de contador: o próximo elegível depois de quem agiu, em ordem circular, é o da vez.
/// Termina quando todos pararam ou o baralho acabou; abre <c>Betting(2)</c> via <see cref="BettingRound.Begin"/>.
/// </summary>
public static class HitOrStayPhase
{
    public const string AutoReason = "hitTimeout";

    /// <summary>
    /// Abre as compras a partir do fim de <c>Betting(1)</c> (chamado pela fase de apostas, M1-T4).
    /// Exige <c>Phase == Betting</c> e <c>BettingRound == 1</c>. O prazo do 1º turno usa <see cref="EngineContext.NowMs"/>.
    /// </summary>
    public static EngineResult Begin(HandState state, EngineContext ctx)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(ctx);
        if (state.Phase != HandPhase.Betting || state.BettingRound != 1)
            throw new InvalidOperationException("As compras só começam ao fim de Betting(1).");

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var next = state with { Phase = HandPhase.HitOrStay, BettingRound = null, ToActSeat = null };
        next = Advance(next, afterIndex: -1, ctx, events);
        return EngineResult.Success(next, events.ToImmutable());
    }

    internal static EngineResult Decide(HandState state, HitOrStay cmd, EngineContext ctx)
    {
        if (!state.Players.TryGetValue(cmd.Seat, out var player))
            return EngineResult.Fail(state, EngineError.NotInHand);
        // Quem já parou ou desistiu nunca age de novo (HIT-04), mesmo fora da vez.
        if (player.Stayed || player.Folded)
            return EngineResult.Fail(state, EngineError.IllegalAction);
        if (cmd.TurnId != state.TurnId)
            return EngineResult.Fail(state, EngineError.StaleTurn);
        if (cmd.Seat != state.ToActSeat)
            return EngineResult.Fail(state, EngineError.NotYourTurn);

        return cmd.Decision switch
        {
            HitDecision.Hit => Hit(state, player, ctx),
            HitDecision.Stay => Stay(state, player, auto: false, ctx),
            _ => EngineResult.Fail(state, EngineError.IllegalAction),
        };
    }

    /// <summary>Estouro de tempo na vez de alguém: <c>Stay</c> automático + ação automática (01 §7).</summary>
    internal static EngineResult Timeout(HandState state, TurnTimeout cmd, EngineContext ctx)
    {
        if (cmd.TurnId != state.TurnId || state.ToActSeat is not { } seat)
            return EngineResult.Fail(state, EngineError.StaleTurn);
        return Stay(state, state.Players[seat], auto: true, ctx);
    }

    /// <summary>
    /// Depois de um <see cref="Forfeit"/> nas compras: W.O. se sobrou 1; se era a vez de quem saiu, passa
    /// ao próximo elegível (ou encerra a fase); senão o turno atual continua.
    /// </summary>
    internal static HandState AfterForfeit(
        HandState state, int seat, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        if (ForfeitAction.LiveCount(state) == 1)
            return ForfeitAction.WalkOver(state);
        return seat == state.ToActSeat ? Advance(state, state.ActionOrder.IndexOf(seat), ctx, events) : state;
    }

    private static EngineResult Hit(HandState state, PlayerHand player, EngineContext ctx)
    {
        var card = state.Deck[0];
        var hits = player.Hits.Add(card);
        var next = state with
        {
            Deck = state.Deck.RemoveAt(0),
            Players = state.Players.SetItem(player.Seat, player with { Hits = hits }),
        };

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.Add(new PlayerHit(player.Seat, card, HandRules.InitialCards + hits.Length, next.Deck.Length));
        next = Advance(next, state.ActionOrder.IndexOf(player.Seat), ctx, events);
        return EngineResult.Success(next, events.ToImmutable());
    }

    private static EngineResult Stay(HandState state, PlayerHand player, bool auto, EngineContext ctx)
    {
        var next = state with { Players = state.Players.SetItem(player.Seat, player with { Stayed = true }) };

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.Add(new PlayerStayed(player.Seat, auto));
        if (auto)
            events.Add(new AutoActionTaken(player.Seat, AutoReason));
        next = Advance(next, state.ActionOrder.IndexOf(player.Seat), ctx, events);
        return EngineResult.Success(next, events.ToImmutable());
    }

    /// <summary>
    /// Dá a vez ao próximo elegível depois de <paramref name="afterIndex"/> (em ordem circular, o próprio
    /// assento por último) ou encerra a fase. Baralho vazio tem precedência sobre "todos pararam".
    /// </summary>
    private static HandState Advance(
        HandState state, int afterIndex, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        if (state.Deck.IsEmpty)
            return End(state, HitPhaseEndReason.DeckEmpty, ctx, events);

        var n = state.ActionOrder.Length;
        for (var step = 1; step <= n; step++)
        {
            var seat = state.ActionOrder[(afterIndex + step + n) % n];
            var p = state.Players[seat];
            if (p.Folded || p.Stayed) continue;

            var turnId = state.TurnId + 1;
            var deadline = ctx.NowMs + HandRules.TurnTimeoutMs;
            events.Add(new TurnStarted(turnId, seat, HandPhase.HitOrStay, BettingRound: null, deadline));
            return state with { ToActSeat = seat, TurnId = turnId, TurnDeadlineMs = deadline };
        }

        return End(state, HitPhaseEndReason.AllStayed, ctx, events);
    }

    private static HandState End(
        HandState state, HitPhaseEndReason reason, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        var players = state.Players;
        // Baralho vazio: quem não parou é tratado como Stay (01 §5.5).
        foreach (var p in state.Players.Values.Where(p => !p.Folded && !p.Stayed))
            players = players.SetItem(p.Seat, p with { Stayed = true });

        events.Add(new HitPhaseEnded(reason));
        // Apostas 2 (M1-T4): abre o 1º turno ou pula a rodada (≤ 1 jogador com fichas → Showdown).
        return BettingRound.Begin(state with { Players = players }, round: 2, ctx, events);
    }
}
