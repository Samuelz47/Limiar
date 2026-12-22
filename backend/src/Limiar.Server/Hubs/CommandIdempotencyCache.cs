using Limiar.Contracts;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Hubs;

/// <summary>
/// Idempotência por <c>commandId</c> (03 §3.3, HUB-02): a primeira chamada de <c>(userId, commandId)</c> executa o
/// comando; as repetidas na janela (60 s desde a primeira) recebem o <b>mesmo</b> <see cref="CommandAck"/>, sem
/// reexecutar. Chamadas concorrentes (duas conexões do mesmo usuário) esperam a mesma execução. Não fica guardado o que
/// não teve efeito e pode ser tentado de novo com o mesmo id: execução que lançou exceção (sem ack) e recusa por limite
/// (<c>RATE_LIMITED</c>: do <c>Rebuy</c> ou da fila da mesa).
/// <para>
/// <b>Teto</b> (P-03 c, SEC-T12-03): <see cref="LimiarHubOptions.IdempotencyMaxPerUser"/> por usuário e, somados todos, a
/// área comum (<see cref="LimiarHubOptions.IdempotencyMaxTotal"/>). Com a comum cheia, só quem tem menos que a própria reserva
/// (<see cref="LimiarHubOptions.IdempotencyReservedPerUser"/>) ainda guarda comando novo, na área reservada
/// (<see cref="LimiarHubOptions.IdempotencyReservedTotal"/>): poucas contas que a encham não travam as outras (SEC-R176-01). O
/// total nunca passa de comum + reservada. No teto, comando <b>novo</b> é recusado
/// (<c>RATE_LIMITED</c>, sem executar); nenhuma entrada viva é expulsa, porque a repetição dela rodaria o comando outra vez.
/// Repetição de um comando guardado continua respondida com o teto cheio.
/// </para>
/// </summary>
/// <remarks>
/// Em memória, por processo (03: 1 VPS; sem Redis, regra de ouro 11). Um lock só: as operações sob ele são de dicionário, e o
/// comando roda fora. Entradas vencidas saem numa varredura a cada <see cref="SweepInterval"/>, e as do usuário também
/// quando ele bate no teto.
/// </remarks>
public sealed class CommandIdempotencyCache
{
    internal static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);

    /// <summary>Com o teto total atingido, a varredura fora de hora roda no máximo uma vez por este intervalo.</summary>
    private const long FullSweepIntervalMs = 1_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Dictionary<Guid, Entry>> _byUser = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private readonly long _windowMs;
    private readonly int _maxPerUser;
    private readonly int _maxTotal; // área comum
    private readonly int _reserve; // por usuário
    private readonly int _hardTotal; // comum + reservada
    private int _count;
    private long _lastSweepMs;

    public CommandIdempotencyCache(TimeProvider time, IOptions<LimiarHubOptions> options)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(options);
        _time = time;
        _windowMs = (long)options.Value.IdempotencyWindow.TotalMilliseconds;
        _maxPerUser = options.Value.IdempotencyMaxPerUser;
        _maxTotal = options.Value.IdempotencyMaxTotal;
        if (_windowMs <= 0) throw new ArgumentOutOfRangeException(nameof(options), "IdempotencyWindow deve ser > 0.");
        _reserve = options.Value.IdempotencyReservedPerUser;
        if (_maxPerUser < 1 || _maxTotal < 1 || _reserve < 0 || options.Value.IdempotencyReservedTotal < 0) throw new ArgumentOutOfRangeException(nameof(options), "Tetos de idempotência inválidos.");
        _hardTotal = checked(_maxTotal + options.Value.IdempotencyReservedTotal);
        _lastSweepMs = NowMs;
    }

    /// <summary>Entradas guardadas (vencidas ainda não varridas incluídas). Para testes e métricas.</summary>
    public int Count
    {
        get { lock (_gate) return _count; }
    }

    private long NowMs => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>
    /// Devolve o ack já produzido para <c>(userId, commandId)</c> ou executa <paramref name="execute"/> uma vez. Comando novo
    /// com o teto cheio: <c>RATE_LIMITED</c>, sem executar.
    /// </summary>
    public Task<CommandAck> GetOrExecuteAsync(string userId, Guid commandId, Func<Task<CommandAck>> execute)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(execute);

        Entry entry;
        lock (_gate)
        {
            var now = NowMs;
            if (now - _lastSweepMs >= (long)SweepInterval.TotalMilliseconds) Sweep(now);
            if (_byUser.TryGetValue(userId, out var mine) && mine.TryGetValue(commandId, out var existing))
            {
                if (!existing.IsExpired(now)) return existing.Ack.Task;
                Remove(userId, commandId, existing);
            }

            if (mine is not null && IsFull(mine.Count)) SweepUser(userId, mine, now); // as vencidas dele não contam contra ele
            if (_count >= _maxTotal && now - _lastSweepMs >= FullSweepIntervalMs) Sweep(now);
            if (!_byUser.TryGetValue(userId, out mine)) mine = null; // as varreduras tiram o usuário sem entradas
            if (IsFull(mine?.Count ?? 0))
                return Task.FromResult(HubAcks.Fail(commandId, ErrorCodes.RateLimited));

            if (mine is null) _byUser[userId] = mine = [];
            mine[commandId] = entry = new Entry(now + _windowMs);
            _count++;
        }
        _ = RunAsync(userId, commandId, entry, execute);
        return entry.Ack.Task;
    }

    /// <summary>Quem já tem <paramref name="mine"/> entradas não pode guardar mais uma agora? Sob o lock.</summary>
    private bool IsFull(int mine) =>
        mine >= _maxPerUser || _count >= _hardTotal || (_count >= _maxTotal && mine >= _reserve);

    private async Task RunAsync(string userId, Guid commandId, Entry entry, Func<Task<CommandAck>> execute)
    {
        try
        {
            var ack = await execute().ConfigureAwait(false);
            if (ack.Error?.Code == ErrorCodes.RateLimited) Forget(); // recusado sem efeito: repetir depois vale
            entry.Ack.TrySetResult(ack);
        }
        catch (Exception ex)
        {
            Forget(); // sem ack: a repetição do commandId deve poder tentar de novo
            entry.Ack.TrySetException(ex);
        }

        void Forget()
        {
            lock (_gate) Remove(userId, commandId, entry);
        }
    }

    /// <summary>Tira a entrada se ainda for ela. Sob o lock.</summary>
    private void Remove(string userId, Guid commandId, Entry entry)
    {
        if (!_byUser.TryGetValue(userId, out var mine) || !mine.TryGetValue(commandId, out var current) || current != entry) return;
        mine.Remove(commandId);
        _count--;
        if (mine.Count == 0) _byUser.Remove(userId);
    }

    private void Sweep(long now)
    {
        _lastSweepMs = now;
        foreach (var (user, entries) in _byUser) SweepUser(user, entries, now); // remover na enumeração é permitido no Dictionary
    }

    private void SweepUser(string userId, Dictionary<Guid, Entry> entries, long now)
    {
        foreach (var (id, entry) in entries)
            if (entry.IsExpired(now) && entries.Remove(id)) _count--;
        if (entries.Count == 0) _byUser.Remove(userId);
    }

    private sealed class Entry(long expiresAtMs)
    {
        public TaskCompletionSource<CommandAck> Ack { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Ainda em execução nunca vence: quem repetir espera o mesmo resultado.
        public bool IsExpired(long nowMs) => nowMs >= expiresAtMs && Ack.Task.IsCompleted;
    }
}
