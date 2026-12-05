namespace Limiar.Server.Tables;

/// <summary>
/// Agenda o <c>TurnTimeout(turnId)</c> do turno aberto (03 §2.2): há no máximo um turno pendente por mesa,
/// e abrir um turno novo cancela o anterior. Usado só pela thread do <see cref="TableActor"/>; o callback do
/// timer apenas devolve <c>(turnId, deadline)</c> para a fila da mesa.
/// <para>
/// Cancelar não basta como garantia: o timer pode ter disparado e postado a mensagem antes do cancelamento.
/// Por isso a mesa ainda confere <see cref="IsPending"/> e o <c>turnId</c> do estado ao processar (AFK-05).
/// </para>
/// </summary>
public sealed class TurnScheduler(IClock clock, Action<long, long> onDue) : IDisposable
{
    private readonly IClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly Action<long, long> _onDue = onDue ?? throw new ArgumentNullException(nameof(onDue));
    private IDisposable? _timer;

    /// <summary><c>turnId</c> do timeout agendado, ou <c>null</c>.</summary>
    public long? PendingTurnId { get; private set; }

    /// <summary>Prazo (epoch ms UTC) do timeout agendado, ou <c>null</c>.</summary>
    public long? PendingDeadlineMs { get; private set; }

    /// <summary>Agenda o timeout do turno <paramref name="turnId"/> em <paramref name="deadlineMs"/>, cancelando o anterior.</summary>
    public void Schedule(long turnId, long deadlineMs)
    {
        if (PendingTurnId == turnId && PendingDeadlineMs == deadlineMs)
            return;
        Cancel();
        PendingTurnId = turnId;
        PendingDeadlineMs = deadlineMs;
        _timer = _clock.Schedule(deadlineMs, () => _onDue(turnId, deadlineMs));
    }

    /// <summary><paramref name="turnId"/> é o turno com timeout agendado (o disparo ainda vale).</summary>
    public bool IsPending(long turnId) => PendingTurnId == turnId;

    /// <summary>Cancela o timeout pendente (turno encerrado, mão encerrada).</summary>
    public void Cancel()
    {
        _timer?.Dispose();
        _timer = null;
        PendingTurnId = null;
        PendingDeadlineMs = null;
    }

    /// <summary>Consome o timeout que acabou de disparar.</summary>
    internal void Complete(long turnId)
    {
        if (PendingTurnId == turnId) Cancel();
    }

    public void Dispose() => Cancel();
}
