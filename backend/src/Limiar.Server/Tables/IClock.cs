namespace Limiar.Server.Tables;

/// <summary>
/// Relógio do servidor (regra de ouro 4): hora em epoch ms UTC e agendamento de callbacks. Os
/// <c>TableActor</c> leem o tempo só por aqui, então os testes trocam por um relógio virtual
/// (<c>FakeClock</c>) e avançam o tempo sem esperar.
/// </summary>
public interface IClock
{
    /// <summary>Agora, em epoch ms UTC.</summary>
    long NowMs { get; }

    /// <summary>
    /// Chama <paramref name="callback"/> uma vez em <paramref name="dueAtMs"/> (ou logo, se já passou), numa
    /// thread qualquer. O callback deve ser curto e não bloquear: o <c>TableActor</c> só posta uma mensagem
    /// na própria fila. <see cref="IDisposable.Dispose"/> cancela o agendamento (idempotente).
    /// </summary>
    IDisposable Schedule(long dueAtMs, Action callback);
}

/// <summary>Relógio de produção sobre <see cref="TimeProvider"/>.</summary>
public sealed class SystemClock(TimeProvider time) : IClock
{
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));

    public long NowMs => _time.GetUtcNow().ToUnixTimeMilliseconds();

    public IDisposable Schedule(long dueAtMs, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var delay = TimeSpan.FromMilliseconds(Math.Max(0, dueAtMs - NowMs));
        return _time.CreateTimer(static s => ((Action)s!)(), callback, delay, Timeout.InfiniteTimeSpan);
    }
}
