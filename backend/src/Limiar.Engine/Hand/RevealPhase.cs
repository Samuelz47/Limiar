using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Rng;

namespace Limiar.Engine.Hand;

/// <summary>
/// <c>Dealing.ChoosingReveal</c> (01 §5.1): escolha simultânea, pode trocar até a janela fechar;
/// fecha quando todos escolheram ou no timeout (slot aleatório + estouro de tempo).
/// </summary>
internal static class RevealPhase
{
    public const string AutoReason = "revealTimeout";

    public static EngineResult Choose(HandState state, ChooseReveal cmd)
    {
        if (!state.Players.TryGetValue(cmd.Seat, out var player))
            return EngineResult.Fail(state, EngineError.NotInHand);
        if (cmd.Slot is < 0 or >= HandRules.InitialCards)
            return EngineResult.Fail(state, EngineError.InvalidSlot);

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        if (player.ChosenSlot is null)
            events.Add(new PlayerReady(cmd.Seat)); // só na 1ª escolha; trocar não gera evento público
        var next = state with { Players = state.Players.SetItem(cmd.Seat, player with { ChosenSlot = cmd.Slot }) };

        if (next.Players.Values.All(p => p.ChosenSlot is not null))
            next = Close(next, events, rng: null);
        return EngineResult.Success(next, events.ToImmutable());
    }

    public static EngineResult Timeout(HandState state, TurnTimeout cmd, IRandomSource rng)
    {
        if (cmd.TurnId != state.TurnId)
            return EngineResult.Fail(state, EngineError.StaleTurn);
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var next = Close(state, events, rng);
        return EngineResult.Success(next, events.ToImmutable());
    }

    /// <summary>Revela todas as escolhas juntas, na ordem de ação, e passa para Apostas 1.</summary>
    private static HandState Close(HandState state, ImmutableArray<DomainEvent>.Builder events, IRandomSource? rng)
    {
        var players = state.Players;
        var reveals = ImmutableArray.CreateBuilder<Reveal>(state.ActionOrder.Length);
        var autos = new List<int>();
        foreach (var seat in state.ActionOrder)
        {
            var p = players[seat];
            var auto = p.ChosenSlot is null;
            // Ordem de consumo do RNG: ordem de ação (determinística).
            var slot = p.ChosenSlot ?? rng!.NextInt(HandRules.InitialCards);
            players = players.SetItem(seat, p with { ChosenSlot = slot, RevealedSlot = slot, RevealAuto = auto });
            reveals.Add(new Reveal(seat, slot, p.Initial[slot], auto));
            if (auto) autos.Add(seat);
        }

        events.Add(new CardsRevealed(reveals.ToImmutable()));
        foreach (var seat in autos)
            events.Add(new AutoActionTaken(seat, AutoReason));

        return state with
        {
            Players = players,
            Phase = HandPhase.Betting,
            BettingRound = 1,
            ToActSeat = null,
            TurnDeadlineMs = 0,
        };
    }
}
