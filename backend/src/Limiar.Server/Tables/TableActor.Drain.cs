using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

public sealed partial class TableActor
{
    /// <summary>
    /// Modo drain (03 §9, M2-T9). A mesa para de iniciar mãos; se está entre mãos (<c>WaitingForPlayers</c>) todos saem
    /// já, senão no próximo <c>HandCleanup</c>. Cada saída é um <c>LeaveTable</c> normal (<c>PlayerRemoved</c> com
    /// cash-out, tratado pelo Matchmaker). Idempotente.
    /// </summary>
    public Task DrainAsync()
    {
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _inbox.Writer.TryWrite(new DrainMessage(reply)) ? reply.Task : Task.FromException(Closed());
    }

    private void OnDrain(DrainMessage message)
    {
        _draining = true;
        _initialHold = false;
        CancelHold();
        foreach (var swap in _pendingSwaps) swap.Reply.TrySetResult(false);
        _pendingSwaps.Clear();
        if (_current.State.Phase == TablePhase.WaitingForPlayers)
            LeaveAll(_services.Clock.NowMs);
        message.Reply.TrySetResult(true);
    }

    private void LeaveAll(long nowMs)
    {
        for (var seat = 0; seat < _current.State.Seats.Length; seat++)
            if (_current.State.Seats[seat] is { Status: not SeatStatus.Leaving })
                Apply(new LeaveTable(seat), nowMs);
    }
}
