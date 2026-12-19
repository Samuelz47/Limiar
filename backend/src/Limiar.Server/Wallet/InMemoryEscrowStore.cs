namespace Limiar.Server.Wallet;

/// <summary>
/// <see cref="IEscrowStore"/> em memória (M2). Thread-safe: tudo passa por <see cref="Gate"/>, que é o mesmo
/// lock usado por <see cref="InMemoryWalletService"/>, então carteira + escrow mudam juntos (a "transação"
/// de 03 §5 regra 1). Não sobrevive a reinício: o crash recovery real é do M4 (PostgreSQL).
/// </summary>
public sealed class InMemoryEscrowStore : IEscrowStore
{
    private readonly Dictionary<(string TableId, int Seat), EscrowEntry> _entries = [];
    private readonly HashSet<string> _tableIds = new(StringComparer.Ordinal);

    /// <summary>Lock compartilhado com a carteira em memória.</summary>
    internal Lock Gate { get; } = new();

    public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default)
    {
        lock (Gate) return ValueTask.FromResult(Find(tableId, seat));
    }

    public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default)
    {
        lock (Gate) return ValueTask.FromResult(FindUser(userId));
    }

    public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default)
    {
        lock (Gate) return ValueTask.FromResult<IReadOnlyList<EscrowEntry>>([.. _entries.Values]);
    }

    public ValueTask<int> PersistHandAsync(
        string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        lock (Gate)
        {
            // Atômico como o UPDATE do PostgreSQL: confere tudo antes de mudar qualquer assento.
            var updates = new Dictionary<int, EscrowEntry>();
            foreach (var s in stacks)
            {
                if (s.BaseHand is null) ArgumentOutOfRangeException.ThrowIfNegative(s.Stack);
                if (Find(tableId, s.Seat) is not { } e) continue;
                var applies = s.BaseHand is { } baseHand ? e.HandNumber == baseHand && baseHand < handNumber : e.HandNumber < handNumber;
                if (!applies) continue;
                var stack = s.BaseHand is null ? s.Stack : e.Stack + s.Stack;
                if (stack < 0)
                    throw new InvalidOperationException($"Escrow {tableId}:{s.Seat} ficaria negativo ({e.Stack} + {s.Stack}).");
                if (!updates.TryAdd(s.Seat, e with { Stack = stack, HandNumber = handNumber }))
                    throw new ArgumentException($"Mais de uma linha casa com o escrow {tableId}:{s.Seat}.", nameof(stacks));
            }
            foreach (var e in updates.Values)
                _entries[(tableId, e.Seat)] = e;
            return ValueTask.FromResult(updates.Count);
        }
    }

    public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default)
    {
        lock (Gate) return ValueTask.FromResult(_tableIds.Contains(tableId));
    }

    /// <summary>Σ stacks em escrow (conservação, regra de ouro 6). Para testes e métricas.</summary>
    public long TotalStack
    {
        get { lock (Gate) return _entries.Values.Sum(e => e.Stack); }
    }

    // ------------------------------------------------ usados pela carteira, sempre com Gate tomado

    internal EscrowEntry? Find(string tableId, int seat) =>
        _entries.TryGetValue((tableId, seat), out var e) ? e : null;

    internal long TableStack(string tableId) =>
        _entries.Values.Where(e => e.TableId == tableId).Sum(e => e.Stack);

    internal EscrowEntry? FindUser(string userId) =>
        _entries.Values.FirstOrDefault(e => e.Owner.Type == EscrowOwnerType.User && e.Owner.UserId == userId);

    internal void Insert(EscrowEntry entry)
    {
        _entries.Add((entry.TableId, entry.Seat), entry);
        _tableIds.Add(entry.TableId);
    }

    internal void Replace(EscrowEntry entry) => _entries[(entry.TableId, entry.Seat)] = entry;

    internal void Remove(string tableId, int seat) => _entries.Remove((tableId, seat));
}
