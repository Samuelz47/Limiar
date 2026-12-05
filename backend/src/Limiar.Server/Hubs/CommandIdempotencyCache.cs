using System.Collections.Concurrent;
using Limiar.Contracts;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Hubs;

/// <summary>
/// Idempotência por <c>commandId</c> (03 §3.3, HUB-02): a primeira chamada de <c>(userId, commandId)</c> executa o
/// comando; as repetidas na janela (60 s desde a primeira) recebem o <b>mesmo</b> <see cref="CommandAck"/>, sem
/// reexecutar. Chamadas concorrentes (duas conexões do mesmo usuário) esperam a mesma execução. Se a execução
/// lançar exceção (falha inesperada, sem ack), a entrada é descartada e o cliente pode repetir.
/// </summary>
/// <remarks>
/// Em memória, por processo (03: 1 VPS; sem Redis, regra de ouro 11). O volume é limitado pelo rate limit
/// (≤ 10 cmd/s × 60 s por conexão). Entradas vencidas saem numa varredura a cada <see cref="SweepInterval"/>.
/// </remarks>
public sealed class CommandIdempotencyCache
{
    internal static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Key, Entry> _entries = new();
    private readonly TimeProvider _time;
    private readonly long _windowMs;
    private long _nextSweepMs;

    public CommandIdempotencyCache(TimeProvider time, IOptions<LimiarHubOptions> options)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(options);
        _time = time;
        _windowMs = (long)options.Value.IdempotencyWindow.TotalMilliseconds;
        if (_windowMs <= 0) throw new ArgumentOutOfRangeException(nameof(options), "IdempotencyWindow deve ser > 0.");
        _nextSweepMs = NowMs + (long)SweepInterval.TotalMilliseconds;
    }

    /// <summary>Entradas guardadas (vencidas ainda não varridas incluídas). Para testes e métricas.</summary>
    public int Count => _entries.Count;

    private long NowMs => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Devolve o ack já produzido para <c>(userId, commandId)</c> ou executa <paramref name="execute"/> uma vez.</summary>
    public Task<CommandAck> GetOrExecuteAsync(string userId, Guid commandId, Func<Task<CommandAck>> execute)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(execute);

        var now = NowMs;
        SweepIfDue(now);
        var key = new Key(userId, commandId);
        while (true)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                if (!existing.IsExpired(now)) return existing.Ack.Task;
                _entries.TryRemove(new KeyValuePair<Key, Entry>(key, existing));
                continue;
            }

            var entry = new Entry(now + _windowMs);
            if (_entries.TryAdd(key, entry))
            {
                _ = RunAsync(key, entry, execute);
                return entry.Ack.Task;
            }
        }
    }

    private async Task RunAsync(Key key, Entry entry, Func<Task<CommandAck>> execute)
    {
        try
        {
            entry.Ack.TrySetResult(await execute().ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            // Sem ack: a repetição do commandId deve poder tentar de novo.
            _entries.TryRemove(new KeyValuePair<Key, Entry>(key, entry));
            entry.Ack.TrySetException(ex);
        }
    }

    private void SweepIfDue(long now)
    {
        var due = Interlocked.Read(ref _nextSweepMs);
        if (now < due) return;
        if (Interlocked.CompareExchange(ref _nextSweepMs, now + (long)SweepInterval.TotalMilliseconds, due) != due) return;
        foreach (var pair in _entries)
        {
            if (pair.Value.IsExpired(now)) _entries.TryRemove(pair);
        }
    }

    private readonly record struct Key(string UserId, Guid CommandId);

    private sealed class Entry(long expiresAtMs)
    {
        public TaskCompletionSource<CommandAck> Ack { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Ainda em execução nunca vence: quem repetir espera o mesmo resultado.
        public bool IsExpired(long nowMs) => nowMs >= expiresAtMs && Ack.Task.IsCompleted;
    }
}
