using Limiar.Persistence;
using Npgsql;

namespace Limiar.Server.Wallet;

/// <summary>
/// <see cref="IEscrowStore"/> no PostgreSQL (<c>table_escrow</c>, M4-T2). Criar e apagar escrow só acontece junto com a
/// carteira, no <see cref="PgWalletService"/>; aqui ficam as consultas e o stack de cada fim de mão, numa instrução só
/// (03 §5 regra 2).
/// </summary>
public sealed class PgEscrowStore(LedgerService ledger) : IEscrowStore
{
    private readonly LedgerService _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));

    public async ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) =>
        await _ledger.GetEscrowAsync(tableId, seat, ct).ConfigureAwait(false) is { } e ? PgMapping.Entry(e) : null;

    public async ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (!PgMapping.TryAccount(userId, out var id)) return null;
        return await _ledger.FindEscrowByUserAsync(id, ct).ConfigureAwait(false) is { } e ? PgMapping.Entry(e) : null;
    }

    public async ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) =>
        [.. (await _ledger.ListEscrowAsync(ct).ConfigureAwait(false)).Select(PgMapping.Entry)];

    public async ValueTask<int> PersistHandAsync(
        string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        try
        {
            return await _ledger.PersistHandAsync(tableId, handNumber, [.. stacks.Select(s => (s.Seat, s.Stack, s.BaseHand))], ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation)
        {
            // P-183: o CHECK (stack >= 0) recusou a instrução inteira; repetir dá o mesmo erro.
            throw new EscrowRejectedException($"Escrow da mesa {tableId} recusou o fim da mão {handNumber} ({ex.ConstraintName}).", ex);
        }
    }

    public async ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) =>
        await _ledger.IsTableIdUsedAsync(tableId, ct).ConfigureAwait(false);
}
