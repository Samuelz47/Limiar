using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;

namespace Limiar.Engine.Table;

/// <summary>
/// Função de transição pura da mesa (03 §2, M1-T8): <c>(TableState, TableCommand) → (TableState, DomainEvent[])</c>.
/// Cuida de assentos, botão, mínimo de 4, strikes AFK que atravessam mãos, entrada, saída, recompra,
/// liquidação da mão e cleanup. Cada mão é delegada a <see cref="HandEngine"/>. Sem I/O, sem relógio e sem
/// RNG global: tempo e aleatoriedade chegam por <see cref="EngineContext"/>. Quem agenda timeouts, debita e
/// credita a carteira é o servidor (<c>TableActor</c>, M2), a partir dos eventos.
/// </summary>
public static class TableEngine
{
    public static TableResult Apply(TableState state, TableCommand command, EngineContext ctx)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(ctx);

        return command switch
        {
            SitDown c => Sit(state, c),
            LeaveTable c => Leave(state, c, ctx),
            Rebuy c => DoRebuy(state, c),
            RebuyTimeout c => ExpireRebuy(state, c, ctx),
            StartHand c => Start(state, c, ctx),
            PlayHand c => Play(state, c, ctx),
            HandCleanup => Cleanup(state, ctx),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, "Comando de mesa desconhecido."),
        };
    }

    // ---------------------------------------------------------------- entrada e saída (01 §8)

    private static TableResult Sit(TableState state, SitDown cmd)
    {
        if (cmd.Seat is < 0 or >= HandRules.SeatCount)
            throw new ArgumentOutOfRangeException(nameof(cmd), cmd.Seat, "Assento fora de 0..5.");
        ArgumentException.ThrowIfNullOrWhiteSpace(cmd.PlayerId);

        if (state.Occupied.Any(s => s.PlayerId == cmd.PlayerId))
            return TableResult.Fail(state, TableError.AlreadySeated);
        if (state.Seats[cmd.Seat] is not null)
            return TableResult.Fail(state, TableError.SeatOccupied);
        if (cmd.BuyIn < state.Config.MinBuyIn || cmd.BuyIn > state.Config.MaxBuyIn)
            return TableResult.Fail(state, TableError.InvalidBuyIn);

        // Quem entra com a mão em andamento só joga a partir da próxima (01 §4, CASH-03).
        var status = state.Phase == TablePhase.InHand ? SeatStatus.Waiting : SeatStatus.Active;
        var seat = new SeatState(cmd.Seat, cmd.PlayerId, cmd.IsBot, cmd.BuyIn, status, 0, null);
        return TableResult.Success(
            state with { Seats = state.Seats.SetItem(cmd.Seat, seat) },
            [new PlayerSeated(cmd.Seat, cmd.PlayerId, cmd.IsBot, cmd.BuyIn, status)]);
    }

    private static TableResult Leave(TableState state, LeaveTable cmd, EngineContext ctx)
    {
        if (Seated(state, cmd.Seat) is null)
            return TableResult.Fail(state, TableError.NotSeated);

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var next = Remove(state, cmd.Seat, RemovalReason.Left, ctx, events);
        return TableResult.Success(next, events.ToImmutable());
    }

    private static TableResult DoRebuy(TableState state, Rebuy cmd)
    {
        if (Seated(state, cmd.Seat) is not { } seat)
            return TableResult.Fail(state, TableError.NotSeated);
        // Só entre mãos: quem está na mão em curso não recompra (01 §8).
        if (state.Phase == TablePhase.InHand && state.InHand(cmd.Seat))
            return TableResult.Fail(state, TableError.WrongPhase);

        var stack = seat.Stack + cmd.Amount;
        if (cmd.Amount <= 0 || stack > state.Config.MaxBuyIn || stack < state.Config.MinBuyIn)
            return TableResult.Fail(state, TableError.InvalidAmount); // CASH-02

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var status = seat.Status;
        if (status == SeatStatus.SittingOut)
            status = state.Phase == TablePhase.InHand ? SeatStatus.Waiting : SeatStatus.Active;

        events.Add(new PlayerRebought(cmd.Seat, cmd.Amount, stack));
        if (status != seat.Status)
            events.Add(new SeatStatusChanged(cmd.Seat, status));
        var next = SetSeat(state, seat with { Stack = stack, Status = status, RebuyDeadlineMs = null });
        return TableResult.Success(next, events.ToImmutable());
    }

    private static TableResult ExpireRebuy(TableState state, RebuyTimeout cmd, EngineContext ctx)
    {
        if (Seated(state, cmd.Seat) is not { Status: SeatStatus.SittingOut, RebuyDeadlineMs: { } deadline }
            || ctx.NowMs < deadline)
            return TableResult.Fail(state, TableError.StaleTimeout);

        // CASH-04: sem recompra na janela → removido. Sentado fora nunca está na mão: o assento fica livre já.
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var next = Remove(state, cmd.Seat, RemovalReason.Broke, ctx, events);
        return TableResult.Success(next, events.ToImmutable());
    }

    // ---------------------------------------------------------------- mão

    private static TableResult Start(TableState state, StartHand cmd, EngineContext ctx)
    {
        if (state.Phase != TablePhase.WaitingForPlayers)
            return TableResult.Fail(state, TableError.WrongPhase);
        var ready = state.ReadySeats;
        if (ready.Length < HandRules.MinPlayers)
            return TableResult.Fail(state, TableError.NotEnoughPlayers);

        var button = NextButton(state.ButtonSeat, ready, ctx);
        var setup = new HandSetup(
            HandId: cmd.HandId,
            HandNumber: state.HandNumber + 1,
            Ante: state.Config.Ante,
            ButtonSeat: button,
            Participants: [.. ready.Select(s => new SeatStack(s, state.Seats[s]!.Stack))],
            NowMs: ctx.NowMs,
            LastTurnId: state.LastTurnId);
        var r = HandEngine.Start(setup, ctx);

        var next = state with
        {
            Phase = TablePhase.InHand,
            ButtonSeat = button,
            HandNumber = setup.HandNumber,
            Hand = r.State,
            LastTurnId = r.State.TurnId,
            NextHandAtMs = 0,
        };
        return TableResult.Success(next, r.Events);
    }

    /// <summary>
    /// 1ª mão da mesa: botão sorteado entre os prontos. Depois: próximo assento pronto no sentido horário
    /// após o botão anterior (01 §4).
    /// </summary>
    private static int NextButton(int? previous, ImmutableArray<int> ready, EngineContext ctx)
    {
        if (previous is not { } prev)
            return ready[ctx.Rng.NextInt(ready.Length)];
        for (var i = 1; i <= HandRules.SeatCount; i++)
        {
            var seat = (prev + i) % HandRules.SeatCount;
            if (ready.Contains(seat)) return seat;
        }
        throw new InvalidOperationException("Nenhum assento pronto para o botão.");
    }

    private static TableResult Play(TableState state, PlayHand cmd, EngineContext ctx)
    {
        ArgumentNullException.ThrowIfNull(cmd.Command);
        if (state.Phase != TablePhase.InHand)
            return TableResult.Fail(state, TableError.WrongPhase);
        if (cmd.Command is Forfeit)
            return TableResult.Fail(state, TableError.Hand, EngineError.IllegalAction);
        // SEC-M1-05: intenção de quem já saiu da mesa (Leaving) ou não está sentado é recusada aqui.
        if (VoluntarySeat(cmd.Command) is { } actor && Seated(state, actor) is null)
            return TableResult.Fail(state, TableError.NotSeated);

        var r = HandEngine.Apply(state.Hand!, cmd.Command, ctx);
        if (!r.Ok)
            return TableResult.Fail(state, TableError.Hand, r.Error); // inclui TurnTimeout obsoleto (AFK-05)

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.AddRange(r.Events);
        var next = state with { Hand = r.State, LastTurnId = r.State.TurnId };

        // Ação voluntária zera o contador (01 §7, AFK-04).
        if (VoluntarySeat(cmd.Command) is { } voluntary)
            next = SetStrikes(next, voluntary, 0, events);

        // Cada ação automática soma 1 strike; com 2, remoção (01 §7, D-008, AFK-01..AFK-03).
        var removals = new List<int>();
        foreach (var auto in r.Events.OfType<AutoActionTaken>())
        {
            var strikes = next.Seats[auto.Seat]!.AfkStrikes + 1;
            next = SetStrikes(next, auto.Seat, strikes, events);
            if (strikes >= TableRules.MaxAfkStrikes) removals.Add(auto.Seat);
        }

        // A ação automática vem antes da remoção: se ela encerrou a mão, liquida primeiro e o removido
        // leva o stack já liquidado.
        next = SettleIfDone(next, ctx, events);
        foreach (var seat in removals)
            next = Remove(next, seat, RemovalReason.Afk, ctx, events);

        return TableResult.Success(next, events.ToImmutable());
    }

    private static int? VoluntarySeat(EngineCommand command) => command switch
    {
        ChooseReveal c => c.Seat,
        PlaceBet c => c.Seat,
        HitOrStay c => c.Seat,
        _ => null,
    };

    /// <summary>Mão chegou a Showdown ou Payout: liquida e agenda o cleanup (03 §2.2).</summary>
    private static TableState SettleIfDone(TableState state, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        if (state.Phase != TablePhase.InHand || state.Hand!.Phase is not (HandPhase.Showdown or HandPhase.Payout))
            return state;

        var settled = HandSettlement.Settle(state.Hand);
        events.AddRange(settled.Events);

        var seats = state.Seats;
        foreach (var (seat, stack) in settled.Stacks)
            seats = seats.SetItem(seat, seats[seat]! with { Stack = stack });

        var delay = settled.ByForfeit ? TableRules.PayoutMs : TableRules.ShowdownMs + TableRules.PayoutMs;
        var nextHandAt = ctx.NowMs + delay;
        events.Add(new HandEnded(settled.Hand.HandId, nextHandAt));

        return state with
        {
            Phase = TablePhase.HandComplete,
            Seats = seats,
            Hand = settled.Hand,
            NextHandAtMs = nextHandAt,
        };
    }

    private static TableResult Cleanup(TableState state, EngineContext ctx)
    {
        if (state.Phase != TablePhase.HandComplete)
            return TableResult.Fail(state, TableError.WrongPhase);

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.Add(new HandCleared(state.Hand!.HandId, state.Hand.ButtonSeat));
        var seats = state.Seats;
        for (var i = 0; i < HandRules.SeatCount; i++)
        {
            switch (seats[i])
            {
                case null:
                    break;
                case { Status: SeatStatus.Leaving }:
                    seats = seats.SetItem(i, null);
                    events.Add(new SeatFreed(i));
                    break;
                case { Status: SeatStatus.Waiting } s:
                    seats = seats.SetItem(i, s with { Status = SeatStatus.Active });
                    events.Add(new SeatStatusChanged(i, SeatStatus.Active));
                    break;
                case { Status: SeatStatus.Active, Stack: 0 } s:
                    // Zerou: sentado fora com oferta de recompra de 10 s (01 §8).
                    var deadline = ctx.NowMs + TableRules.RebuyWindowMs;
                    seats = seats.SetItem(i, s with { Status = SeatStatus.SittingOut, RebuyDeadlineMs = deadline });
                    events.Add(new SeatStatusChanged(i, SeatStatus.SittingOut));
                    events.Add(new RebuyOffered(i, deadline, state.Config.MinBuyIn, state.Config.MaxBuyIn));
                    break;
            }
        }

        var next = state with { Phase = TablePhase.WaitingForPlayers, Seats = seats, Hand = null, NextHandAtMs = 0 };
        return TableResult.Success(next, events.ToImmutable());
    }

    // ---------------------------------------------------------------- auxiliares

    /// <summary>
    /// Remove o jogador e faz o cash-out (01 §7, §8). Na mão em curso: <see cref="Forfeit"/> (fold + stack
    /// sai da mão) e o assento só fica livre no cleanup. Mão já liquidada: cash-out do stack final, assento
    /// livre no cleanup. Fora da mão: cash-out e assento livre na hora.
    /// </summary>
    private static TableState Remove(
        TableState state, int seat, RemovalReason reason, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        var s = state.Seats[seat]!;
        if (state.Phase == TablePhase.InHand && state.InHand(seat))
        {
            var r = HandEngine.Apply(state.Hand!, new Forfeit(seat), ctx);
            events.AddRange(r.Events);
            var cashOut = r.Events.OfType<PlayerForfeited>().Single().StackRemoved;
            events.Add(new PlayerRemoved(seat, s.PlayerId, reason, cashOut));
            var next = SetSeat(state with { Hand = r.State, LastTurnId = r.State.TurnId },
                s with { Stack = 0, Status = SeatStatus.Leaving, RebuyDeadlineMs = null });
            return SettleIfDone(next, ctx, events);
        }

        events.Add(new PlayerRemoved(seat, s.PlayerId, reason, s.Stack));
        if (state.InHand(seat))
            return SetSeat(state, s with { Stack = 0, Status = SeatStatus.Leaving, RebuyDeadlineMs = null });

        events.Add(new SeatFreed(seat));
        return state with { Seats = state.Seats.SetItem(seat, null) };
    }

    private static TableState SetStrikes(TableState state, int seat, int strikes, ImmutableArray<DomainEvent>.Builder events)
    {
        var s = state.Seats[seat]!;
        if (s.AfkStrikes == strikes) return state;
        events.Add(new AfkStrikeChanged(seat, strikes));
        return SetSeat(state, s with { AfkStrikes = strikes });
    }

    private static TableState SetSeat(TableState state, SeatState seat) =>
        state with { Seats = state.Seats.SetItem(seat.Seat, seat) };

    /// <summary>Assento ocupado e ainda na mesa (quem está saindo não conta).</summary>
    private static SeatState? Seated(TableState state, int seat) =>
        seat is >= 0 and < HandRules.SeatCount && state.Seats[seat] is { Status: not SeatStatus.Leaving } s ? s : null;
}
