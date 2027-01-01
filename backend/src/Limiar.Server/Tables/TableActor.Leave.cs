using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

/// <summary>
/// Saída protegida por mão (D-305; 01 §8, 03 §3.3, 04 A1). Tudo é conferido e aplicado na thread da mesa: a fila ordena
/// marcar, cancelar, sair e limpar, então um pedido que perdeu a corrida é recusado e nunca dá fold na mão seguinte.
/// </summary>
public sealed partial class TableActor
{
    /// <summary>
    /// Define (não inverte) a marca de saída ao fim da mão <paramref name="handId"/>, durante a mão ou no intervalo. Não gera
    /// evento nem avança <c>StateVersion</c>. Conta no teto de pedidos do cliente (<see cref="TableBusyException"/>).
    /// </summary>
    internal Task<TableResult> SetLeaveAfterHandAsync(int seat, string playerId, Guid handId, bool enabled) =>
        InvokeFromClientAsync(playerId, _ =>
        {
            if (OwnedInHand(seat, playerId, handId) is { } refused) return refused;
            var state = _current.State;
            var occupant = state.Seats[seat]!;
            if (occupant.LeaveAfterHand != enabled)
            {
                state = state with { Seats = state.Seats.SetItem(seat, occupant with { LeaveAfterHand = enabled }) };
                Volatile.Write(ref _current, _current with { State = state });
            }
            return new TableResult(state, [], null);
        });

    /// <summary>
    /// Saída imediata, só com a mão <paramref name="handId"/> liquidada e ainda não limpa. Chamado só pelo Matchmaker, com o
    /// mesmo <paramref name="claim"/> da saída normal; também conta no teto de pedidos do cliente.
    /// </summary>
    internal Task<TableResult> LeaveSettledHandAsync(int seat, string playerId, Guid handId, TableClaim? claim = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        var (message, reply) = Invocation(_ =>
        {
            if (OwnedInHand(seat, playerId, handId) is { } refused) return refused;
            return _current.State.Phase == TablePhase.HandComplete
                ? Apply(new LeaveTable(seat), _services.Clock.NowMs)
                : new TableResult(_current.State, [], TableError.WrongPhase);
        });
        return EnqueueFromClient(playerId, message with { Claim = claim }, reply);
    }

    /// <summary>
    /// Recusa se o assento não é do ocupante (<c>NOT_SEATED</c>), se <paramref name="handId"/> não é a mão atual
    /// (<c>STALE_TURN</c>) ou se ele não participa dela (<c>NOT_SEATED</c>: sentou depois das cartas).
    /// </summary>
    private TableResult? OwnedInHand(int seat, string playerId, Guid handId)
    {
        if (Owned(seat, playerId) is { } refused) return refused;
        var state = _current.State;
        if (state.Hand is not { } hand || hand.HandId != handId)
            return new TableResult(state, [], TableError.StaleTimeout); // STALE_TURN
        return state.InHand(seat) ? null : new TableResult(state, [], TableError.NotSeated);
    }

    /// <summary>
    /// Saída decidida pelo servidor (03 §3.12.5, SEC-S1-180): separada de <c>LeaveAfterHand</c>, então
    /// <see cref="SetLeaveAfterHandAsync"/> não a desfaz e o jogador não recompra. Sem mão em curso
    /// (<see cref="TablePhase.WaitingForPlayers"/>, inclusive na janela de recompra de outro), executa
    /// <see cref="LeaveTable"/> na hora (sem forfeit). Com mão em curso ou liquidada, marca o assento para sair em
    /// <see cref="LeaveMarked"/>, antes do <c>HandCleanup</c>. Idempotente; <c>false</c> se o assento não é dele.
    /// </summary>
    internal Task<bool> MarkServerRemovalAsync(int seat, string playerId, TableClaim? claim = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        return OnTable(() =>
        {
            if (Owned(seat, playerId) is not null)
                return false;
            if (_current.State.Phase == TablePhase.WaitingForPlayers)
            {
                _serverRemovals.Remove(playerId);
                return Apply(new LeaveTable(seat), _services.Clock.NowMs).Ok;
            }
            _serverRemovals.Add(playerId);
            return true;
        }, claim);
    }

    /// <summary>
    /// Efetiva as saídas marcadas (do jogador e do servidor, 03 §3.12.5) e, em mesa privada, os bots quebrados
    /// (03 §3.12.6: sem janela de 10 s de recompra) ainda em <c>HandComplete</c>, antes do <c>HandCleanup</c>: stack
    /// final para a carteira, sem oferta de recompra e sem o próximo ante. O cleanup em seguida libera o assento.
    /// </summary>
    private void LeaveMarked(long nowMs)
    {
        for (var seat = 0; seat < _current.State.Seats.Length; seat++)
            if (_current.State.Seats[seat] is { Status: not SeatStatus.Leaving } s
                && (s.LeaveAfterHand
                    || _serverRemovals.Contains(s.PlayerId)
                    || (_privateTable && s.IsBot && s.Stack == 0)))
            {
                _serverRemovals.Remove(s.PlayerId);
                Apply(new LeaveTable(seat), nowMs);
            }
    }

    /// <summary>A marca só vive com o ocupante na mesa e a mão não limpa: sair (por qualquer motivo) ou limpar a apaga.</summary>
    private static TableState DropDeadMarks(TableState state)
    {
        var seats = state.Seats;
        for (var i = 0; i < seats.Length; i++)
            if (seats[i] is { LeaveAfterHand: true } s && (state.Hand is null || s.Status == SeatStatus.Leaving))
                seats = seats.SetItem(i, s with { LeaveAfterHand = false });
        return seats == state.Seats ? state : state with { Seats = seats };
    }
}
