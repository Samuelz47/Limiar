using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;

namespace Limiar.Engine.Hand;

/// <summary>
/// <c>Dealing.ChoosingReveal</c> (01 §5.1): escolha simultânea, pode trocar até a janela fechar;
/// fecha quando todos escolheram ou no timeout (slot aleatório + estouro de tempo).
/// </summary>
internal static class RevealPhase
{
    public const string AutoReason = "revealTimeout";

    public static EngineResult Choose(HandState state, ChooseReveal cmd, EngineContext ctx)
    {
        if (!state.Players.TryGetValue(cmd.Seat, out var player))
            return EngineResult.Fail(state, EngineError.NotInHand);
        if (player.Folded)
            return EngineResult.Fail(state, EngineError.IllegalAction); // SEC-M1-05
        if (cmd.Slot is < 0 or >= HandRules.InitialCards)
            return EngineResult.Fail(state, EngineError.InvalidSlot);

        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        if (player.ChosenSlot is null)
            events.Add(new PlayerReady(cmd.Seat)); // só na 1ª escolha; trocar não gera evento público
        var next = state with { Players = state.Players.SetItem(cmd.Seat, player with { ChosenSlot = cmd.Slot }) };

        if (AllLiveChose(next))
            next = Close(next, events, ctx); // todos escolheram: o RNG não é consumido
        return EngineResult.Success(next, events.ToImmutable());
    }

    /// <summary>
    /// Depois de um <see cref="Forfeit"/> na janela: W.O. se sobrou 1 (sem revelar nada), ou fecha a
    /// janela se todos os que seguem na mão já escolheram.
    /// </summary>
    internal static HandState AfterForfeit(HandState state, EngineContext ctx, ImmutableArray<DomainEvent>.Builder events)
    {
        if (ForfeitAction.LiveCount(state) == 1)
            return ForfeitAction.WalkOver(state);
        return AllLiveChose(state) ? Close(state, events, ctx) : state;
    }

    private static bool AllLiveChose(HandState state) =>
        state.Players.Values.All(p => p.Folded || p.ChosenSlot is not null);

    public static EngineResult Timeout(HandState state, TurnTimeout cmd, EngineContext ctx)
    {
        if (cmd.TurnId != state.TurnId)
            return EngineResult.Fail(state, EngineError.StaleTurn);
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        var next = Close(state, events, ctx);
        return EngineResult.Success(next, events.ToImmutable());
    }

    /// <summary>Revela todas as escolhas juntas, na ordem de ação, e abre Apostas 1 (ou a pula, 01 §5).</summary>
    private static HandState Close(HandState state, ImmutableArray<DomainEvent>.Builder events, EngineContext ctx)
    {
        var players = state.Players;
        var reveals = ImmutableArray.CreateBuilder<Reveal>(state.ActionOrder.Length);
        var autos = new List<int>();
        foreach (var seat in state.ActionOrder)
        {
            var p = players[seat];
            var auto = p.ChosenSlot is null;
            // Ordem de consumo do RNG: ordem de ação (determinística).
            var slot = p.ChosenSlot ?? ctx.Rng.NextInt(HandRules.InitialCards);
            players = players.SetItem(seat, p with { ChosenSlot = slot, RevealedSlot = slot, RevealAuto = auto });
            reveals.Add(new Reveal(seat, slot, p.Initial[slot], auto));
            // Quem saiu da mão (Forfeit) também mostra 1 carta (INV-09), mas não leva strike: já foi removido.
            if (auto && !p.Folded) autos.Add(seat);
        }

        events.Add(new CardsRevealed(reveals.ToImmutable()));
        foreach (var seat in autos)
            events.Add(new AutoActionTaken(seat, AutoReason));

        return BettingRound.Begin(state with { Players = players }, round: 1, ctx, events);
    }
}
