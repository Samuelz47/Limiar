using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;

namespace Limiar.Engine.Hand;

/// <summary>
/// <see cref="Forfeit"/> (01 §7, §8, D-008): o jogador sai da mão fora da vez. Dá fold se ainda não
/// desistiu (inclusive com Check disponível: D-006 só vale para a intenção do jogador), zera o stack da
/// mão (cash-out feito pela mesa) e devolve o fluxo à fase em curso: passa a vez se era dele, fecha a
/// janela de revelação se só faltava ele, ou encerra a mão por W.O. se sobrou 1 não desistente.
/// </summary>
internal static class ForfeitAction
{
    public static EngineResult Apply(HandState state, Forfeit cmd, EngineContext ctx)
    {
        if (!state.Players.TryGetValue(cmd.Seat, out var player))
            return EngineResult.Fail(state, EngineError.NotInHand);

        var foldedNow = !player.Folded;
        var next = state with
        {
            Players = state.Players.SetItem(cmd.Seat, player with { Folded = true, Stack = 0 }),
        };
        var events = ImmutableArray.CreateBuilder<DomainEvent>();
        events.Add(new PlayerForfeited(cmd.Seat, foldedNow, player.Stack));

        // Já tinha desistido: só o stack sai; a mão segue igual.
        if (foldedNow)
        {
            next = next.Phase switch
            {
                HandPhase.ChoosingReveal => RevealPhase.AfterForfeit(next, ctx, events),
                HandPhase.Betting => BettingRound.AfterForfeit(next, cmd.Seat, ctx, events),
                _ => HitOrStayPhase.AfterForfeit(next, cmd.Seat, ctx, events),
            };
        }

        return EngineResult.Success(next, events.ToImmutable());
    }

    /// <summary>Sobrou 1 não desistente fora de uma rodada de apostas: a mão vai direto ao Pagamento (01 §5 atalhos).</summary>
    internal static HandState WalkOver(HandState state) => state with
    {
        Phase = HandPhase.Payout,
        BettingRound = null,
        Betting = null,
        ToActSeat = null,
        TurnDeadlineMs = 0,
    };

    internal static int LiveCount(HandState state) => state.Players.Values.Count(p => !p.Folded);
}
