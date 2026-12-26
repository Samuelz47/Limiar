using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Betting;

/// <summary>
/// Rodada de apostas no-limit (01 §5.2, 03 §2.2 <c>Betting(r)</c>): abertura (ou rodada pulada), ações,
/// timeout, fim da rodada com devolução da aposta não paga e <c>BuildPots</c>, e vitória por W.O.
/// </summary>
internal static class BettingRound
{
    public const string TimeoutReason = "betTimeout";

    /// <summary>
    /// Abre a rodada <paramref name="round"/> (1 após a revelação, 2 após as compras). Zera
    /// <c>roundContrib</c> e <c>currentBet</c>. A rodada é pulada se houver ≤ 1 jogador não desistente
    /// com fichas; se sobrar só 1 não desistente, a mão vai direto para o Pagamento.
    /// </summary>
    public static HandState Begin(HandState state, int round, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        var players = state.Players;
        foreach (var seat in state.ActionOrder)
            players = players.SetItem(seat, players[seat] with { RoundContrib = 0 });

        var next = state with
        {
            Players = players,
            Phase = HandPhase.Betting,
            BettingRound = round,
            Betting = new BettingState(0, state.Ante, []),
            ToActSeat = null,
            TurnDeadlineMs = 0,
        };

        var canAct = next.PlayersInOrder.Where(p => !p.Folded && !p.AllIn).ToList();
        if (canAct.Count <= 1)
            return Close(next, events, ctx, skipped: true);
        return StartTurn(next, canAct[0].Seat, ctx, events);
    }

    public static EngineResult Place(HandState state, PlaceBet cmd, EngineContext ctx)
    {
        if (!state.Players.ContainsKey(cmd.Seat))
            return EngineResult.Fail(state, EngineError.NotInHand);
        if (cmd.Seat != state.ToActSeat)
            return EngineResult.Fail(state, EngineError.NotYourTurn);
        if (cmd.TurnId != state.TurnId)
            return EngineResult.Fail(state, EngineError.StaleTurn);

        var legal = BettingRules.Legal(state, cmd.Seat)!;
        var error = Validate(state, cmd, legal, out var added);
        if (error is not null)
            return EngineResult.Fail(state, error.Value);

        return Act(state, cmd.Seat, cmd.Action, added, auto: false, ctx);
    }

    /// <summary>Estouro de tempo (01 §7): Check se <c>toCall == 0</c>, senão Fold. +1 strike via <see cref="AutoActionTaken"/>.</summary>
    public static EngineResult Timeout(HandState state, TurnTimeout cmd, EngineContext ctx)
    {
        if (cmd.TurnId != state.TurnId)
            return EngineResult.Fail(state, EngineError.StaleTurn);

        var seat = state.ToActSeat!.Value;
        var action = BettingRules.Legal(state, seat)!.CanCheck ? BetAction.Check : BetAction.Fold;
        return Act(state, seat, action, added: 0, auto: true, ctx);
    }

    /// <summary>
    /// Depois de um <see cref="Forfeit"/> na rodada: com 1 não desistente fecha a rodada (W.O.); se era a
    /// vez de quem saiu, passa ao próximo ou fecha a rodada; senão o turno atual continua.
    /// </summary>
    public static HandState AfterForfeit(
        HandState state, int seat, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        if (LiveCount(state) == 1)
            return Close(state, events, ctx, skipped: false);
        if (seat != state.ToActSeat)
            return state;
        return NextToAct(state, seat) is { } toAct
            ? StartTurn(state, toAct, ctx, events)
            : Close(state, events, ctx, skipped: false);
    }

    /// <summary>Valida a intenção contra <see cref="LegalActions"/> e calcula as fichas que saem do stack.</summary>
    private static EngineError? Validate(HandState state, PlaceBet cmd, LegalActions legal, out long added)
    {
        added = 0;
        var p = state.Players[cmd.Seat];
        var hasAmount = cmd.Amount is not null;

        switch (cmd.Action)
        {
            case BetAction.Check:
                if (!legal.CanCheck) return EngineError.IllegalAction;
                return hasAmount ? EngineError.InvalidAmount : null;

            case BetAction.Fold:
                if (!legal.CanFold) return EngineError.IllegalAction; // D-006
                return hasAmount ? EngineError.InvalidAmount : null;

            case BetAction.Call:
                if (legal.CallAmount == 0) return EngineError.IllegalAction;
                added = legal.CallAmount;
                return hasAmount ? EngineError.InvalidAmount : null;

            case BetAction.AllIn:
                if (legal.AllInAmount is not { } stack) return EngineError.IllegalAction;
                added = stack;
                return hasAmount ? EngineError.InvalidAmount : null;

            case BetAction.Bet:
                if (state.Betting!.CurrentBet > 0) return EngineError.IllegalAction;
                if (cmd.Amount is not { } bet || legal.MinBet is not { } minBet || bet < minBet || bet > legal.MaxRaiseTo)
                    return EngineError.InvalidAmount; // BET-03: abaixo do ante ou acima do stack
                added = bet - p.RoundContrib;
                return null;

            case BetAction.Raise:
                if (state.Betting!.CurrentBet == 0 || state.Betting.Acted.Contains(cmd.Seat))
                    return EngineError.IllegalAction; // nada a aumentar, ou ação fechada por all-in incompleto
                if (cmd.Amount is not { } to || legal.MinRaiseTo is not { } minTo || to < minTo || to > legal.MaxRaiseTo)
                    return EngineError.InvalidAmount;
                added = to - p.RoundContrib;
                return null;

            default:
                return EngineError.IllegalAction;
        }
    }

    /// <summary>Aplica uma ação já validada, emite <see cref="BetPlaced"/> e avança o turno ou fecha a rodada.</summary>
    private static EngineResult Act(HandState state, int seat, BetAction action, long added, bool auto, EngineContext ctx)
    {
        var b = state.Betting!;
        var p = state.Players[seat];
        var stack = p.Stack - added;
        p = p with
        {
            Stack = stack,
            RoundContrib = p.RoundContrib + added,
            HandContrib = p.HandContrib + added,
            AllIn = stack == 0,
            Folded = action == BetAction.Fold,
        };

        if (action != BetAction.Fold)
        {
            var increase = p.RoundContrib - b.CurrentBet;
            if (increase >= b.MinRaiseIncrement)
                b = new BettingState(p.RoundContrib, increase, [seat]); // aposta/aumento completo: reabre a ação
            else if (increase > 0)
                b = b with { CurrentBet = p.RoundContrib, Acted = b.Acted.Add(seat) }; // all-in incompleto
            else
                b = b with { Acted = b.Acted.Add(seat) };
        }

        var next = state with { Players = state.Players.SetItem(seat, p), Betting = b };
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.Add(new BetPlaced(seat, action, added, p.RoundContrib, p.Stack, b.CurrentBet,
            next.Players.Values.Sum(x => x.HandContrib), auto)
        {
            HandContrib = p.HandContrib,
            Status = p.Status,
        });
        if (auto)
            events.Add(new AutoActionTaken(seat, TimeoutReason));

        next = LiveCount(next) == 1 || NextToAct(next, seat) is not { } toAct
            ? Close(next, events, ctx, skipped: false)
            : StartTurn(next, toAct, ctx, events);
        return EngineResult.Success(next, events.ToImmutable());
    }

    /// <summary>
    /// Próximo a agir no sentido horário: não desistente, não all-in e que ainda não agiu desde o último
    /// aumento completo ou ainda deve fichas. <c>null</c> = rodada encerrada.
    /// </summary>
    private static int? NextToAct(HandState state, int fromSeat)
    {
        var b = state.Betting!;
        var order = state.ActionOrder;
        var start = order.IndexOf(fromSeat);
        for (var i = 1; i <= order.Length; i++)
        {
            var p = state.Players[order[(start + i) % order.Length]];
            if (!p.Folded && !p.AllIn && (!b.Acted.Contains(p.Seat) || p.RoundContrib < b.CurrentBet))
                return p.Seat;
        }
        return null;
    }

    private static HandState StartTurn(HandState state, int seat, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        var turnId = state.TurnId + 1;
        var deadline = ctx.NowMs + HandRules.TurnTimeoutMs;
        var next = state with { ToActSeat = seat, TurnId = turnId, TurnDeadlineMs = deadline };
        events.Add(new TurnStarted(turnId, seat, HandPhase.Betting, state.BettingRound, deadline));
        return next;
    }

    /// <summary>
    /// Fim da rodada: devolve a aposta não paga (01 §5.2), monta os potes (01 §10) e passa para
    /// Compras (r=1, abre o 1º turno de <see cref="HitOrStayPhase"/>), Showdown (r=2) ou Pagamento
    /// (W.O.: sobrou 1 não desistente).
    /// </summary>
    private static HandState Close(
        HandState state, ImmutableArray<DomainEvent>.Builder events, EngineContext ctx, bool skipped)
    {
        var players = state.Players;
        var returned = ImmutableArray<SeatAmount>.Empty;
        var uncalled = UncalledBet.Compute(
            state.PlayersInOrder.Select(p => new SeatAmount(p.Seat, p.RoundContrib)).ToList());
        // Aposta de quem saiu da mão (Forfeit) nunca volta: as fichas ficam no pote (D-008).
        if (uncalled is { } u && !players[u.Seat].Folded)
        {
            var top = players[u.Seat];
            players = players.SetItem(u.Seat, top with
            {
                Stack = top.Stack + u.Amount,
                HandContrib = top.HandContrib - u.Amount,
                AllIn = false,
            });
            returned = [u];
        }

        foreach (var seat in state.ActionOrder)
            players = players.SetItem(seat, players[seat] with { RoundContrib = 0 });

        var pots = PotBuilder.Build(state.ActionOrder
            .Select(s => players[s])
            .Select(p => new PotContributor(p.Seat, p.HandContrib, p.Folded, p.AllIn))
            .ToList());

        var round = state.BettingRound!.Value;
        events.Add(new BettingRoundEnded(round, returned, pots, skipped)
        {
            Seats = [.. state.ActionOrder.Select(s => SeatChips.Of(players[s]))],
        });

        var next = state with { Players = players, Betting = null, Pots = pots, ToActSeat = null, TurnDeadlineMs = 0 };
        if (LiveCount(next) > 1 && round == 1)
        {
            var hits = HitOrStayPhase.Begin(next, ctx); // exige Betting(1); passa para HitOrStay
            events.AddRange(hits.Events);
            return hits.State;
        }

        return next with { Phase = LiveCount(next) == 1 ? HandPhase.Payout : HandPhase.Showdown, BettingRound = null };
    }

    private static int LiveCount(HandState state) => state.Players.Values.Count(p => !p.Folded);
}
