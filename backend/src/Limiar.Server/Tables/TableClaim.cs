namespace Limiar.Server.Tables;

/// <summary>
/// Disputa única por uma mensagem da fila da mesa (P-08, SEC-T8-04): ou a mesa a pega (<see cref="TryTake"/>, logo antes de
/// aplicar) ou quem enviou desiste (<see cref="TryCancel"/>). Só o primeiro ganha, e o resultado é definitivo:
/// <list type="bullet">
/// <item>desistência aceita → a mesa <b>nunca</b> aplica a mensagem, mesmo que ela ainda esteja na fila; quem enviou pode
/// estornar o débito sem risco de fichas criadas (regras de ouro 5 e 6, INV-02);</item>
/// <item>desistência recusada → a mesa já está aplicando (ou aplicou): quem enviou tem de esperar a resposta.</item>
/// </list>
/// Desistir só de esperar (timeout no <c>Task</c>) não tem essa garantia: a mensagem continuaria na fila e seria aplicada.
/// </summary>
public sealed class TableClaim
{
    private const int Pending = 0, Taken = 1, Cancelled = 2;
    private int _state;

    public bool IsCancelled => Volatile.Read(ref _state) == Cancelled;

    /// <summary>A mesa pega a mensagem. Falso: quem enviou já desistiu; a mesa a descarta sem efeito.</summary>
    internal bool TryTake() => Interlocked.CompareExchange(ref _state, Taken, Pending) == Pending;

    /// <summary>Quem enviou desiste. Falso: a mesa já a pegou; é preciso esperar a resposta.</summary>
    public bool TryCancel() => Interlocked.CompareExchange(ref _state, Cancelled, Pending) == Pending;
}
