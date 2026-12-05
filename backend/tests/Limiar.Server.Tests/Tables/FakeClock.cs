using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>
/// Relógio virtual: o tempo só anda com <see cref="AdvanceTo"/>, que dispara os agendamentos vencidos em
/// ordem de prazo (e de criação, no empate), com <see cref="NowMs"/> igual ao prazo de cada um.
/// Thread-safe: a mesa agenda da thread dela e o teste avança da dele.
/// </summary>
internal sealed class FakeClock(long startMs) : IClock
{
    private readonly Lock _gate = new();
    private readonly List<Entry> _pending = [];
    private long _now = startMs;
    private long _sequence;

    public long NowMs { get { lock (_gate) return _now; } }

    /// <summary>Prazo do próximo agendamento pendente.</summary>
    public long? NextDueMs
    {
        get { lock (_gate) return _pending.Count == 0 ? null : _pending.Min(e => e.DueAtMs); }
    }

    public IDisposable Schedule(long dueAtMs, Action callback)
    {
        lock (_gate)
        {
            var entry = new Entry(this, dueAtMs, _sequence++, callback);
            _pending.Add(entry);
            return entry;
        }
    }

    /// <summary>Avança até <paramref name="targetMs"/>, disparando o que vencer no caminho.</summary>
    public void AdvanceTo(long targetMs)
    {
        while (true)
        {
            Entry? next;
            lock (_gate)
            {
                next = _pending.Where(e => e.DueAtMs <= targetMs)
                    .OrderBy(e => e.DueAtMs).ThenBy(e => e.Sequence).FirstOrDefault();
                if (next is null)
                {
                    _now = Math.Max(_now, targetMs);
                    return;
                }
                _pending.Remove(next);
                _now = Math.Max(_now, next.DueAtMs);
            }
            next.Callback(); // fora do lock: o callback posta na fila da mesa
        }
    }

    private sealed class Entry(FakeClock owner, long dueAtMs, long sequence, Action callback) : IDisposable
    {
        public long DueAtMs { get; } = dueAtMs;
        public long Sequence { get; } = sequence;
        public Action Callback { get; } = callback;

        public void Dispose()
        {
            lock (owner._gate) owner._pending.Remove(this);
        }
    }
}
