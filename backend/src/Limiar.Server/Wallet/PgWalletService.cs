using System.Collections.Concurrent;
using Limiar.Contracts;
using Limiar.Persistence;

namespace Limiar.Server.Wallet;

/// <summary>
/// <see cref="IWalletService"/> no PostgreSQL (M4-T2, D-051): adaptador fino do <see cref="LedgerService"/>, que faz cada
/// operação numa transação (carteira/banca, <c>chip_ledger</c>/<c>house_ledger</c>, escrow e <c>wallet_operations</c>).
/// Mesma suíte de contrato do <see cref="InMemoryWalletService"/> (<c>WalletContractTests</c>).
/// <para>
/// A conta é o <c>users.id</c> (uuid). Um <c>userId</c> que não é uuid (token de dev/tester sem conta no banco) não tem
/// carteira: saldo 0 e débito recusado com <c>INSUFFICIENT_BALANCE</c>.
/// </para>
/// </summary>
public sealed class PgWalletService(LedgerService ledger) : IWalletService
{
    private readonly LedgerService _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
    private readonly ConcurrentDictionary<Guid, long> _cache = new();

    /// <summary>
    /// Último saldo conhecido da conta (de qualquer operação ou leitura feita por este serviço), sem I/O: a thread da
    /// mesa não pode esperar o banco (<see cref="PgWalletBalanceReader"/>). Só exibição; nunca decide débito.
    /// </summary>
    public bool TryGetCachedBalance(string userId, out long balance)
    {
        balance = 0;
        return Guid.TryParse(userId, out var id) && _cache.TryGetValue(id, out balance);
    }

    /// <summary>
    /// Saldo novo de um crédito feito fora deste serviço (login diário, M4-T5; SEC-M4L-08): só atualiza o cache de
    /// exibição, sem I/O. Aditivo; nunca decide débito.
    /// </summary>
    public void NotifyBalance(Guid userId, long balance) => _cache[userId] = balance;

    public async ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (!Guid.TryParse(userId, out var id)) return 0;
        var balance = await _ledger.GetBalanceAsync(id, ct).ConfigureAwait(false);
        _cache[id] = balance;
        return balance;
    }

    public async ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) =>
        await _ledger.GetHouseBalanceAsync(PgMapping.Tier(tier), ct).ConfigureAwait(false);

    public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (PgMapping.Owner(request.Owner) is not { } owner)
            return WalletResult.Fail(ErrorCodes.InsufficientBalance, 0);
        return Map(await _ledger.BuyInAsync(
            request.TableId, request.Seat, PgMapping.Tier(request.Tier), owner, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false));
    }

    public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Map(await _ledger.TopUpAsync(request.TableId, request.Seat, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false));
    }

    public async ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await _ledger.FindTopUpAsync(request.TableId, request.Seat, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false)
            is { } r ? Map(r) : null;
    }

    public async ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        return Map(await _ledger.RevertTopUpAsync(
            original.TableId, original.Seat, original.Amount, original.IdempotencyKey, refusalCode, ct).ConfigureAwait(false));
    }

    public async ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CheckedReverts() is { } buyIn)
            return PgMapping.Owner(buyIn.Owner) is { } owner
                ? Map(await _ledger.RevertBuyInAsync(buyIn.TableId, buyIn.Seat, PgMapping.Tier(buyIn.Tier), owner, buyIn.Amount,
                    buyIn.IdempotencyKey, ErrorCodes.ServerDraining, ct).ConfigureAwait(false))
                : WalletResult.Fail(ErrorCodes.NotSeated, 0); // sem conta no banco: o buy-in nunca debitou
        if (request.RefundsTo is { } orphanOwner)
            return PgMapping.Owner(orphanOwner) is { } payee
                ? Map(await _ledger.RefundOrphanEscrowAsync(request.TableId, request.Seat, payee, request.IdempotencyKey, ct).ConfigureAwait(false))
                : WalletResult.Fail(ErrorCodes.NotSeated, 0);
        return Map(await _ledger.CashOutAsync(request.TableId, request.Seat, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false));
    }

    public async ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        return await _ledger.GetTableNetAsync(tableId, ct).ConfigureAwait(false);
    }

    public async ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        var a = await _ledger.AuditTableAsync(tableId, ct).ConfigureAwait(false);
        return new TableLedgerAudit(a.LedgerNet, a.EscrowTotal);
    }

    private WalletResult Map(LedgerResult r)
    {
        if (r.Account is { } account) _cache[account] = r.Balance;
        return Translate(r);
    }

    private static WalletResult Translate(LedgerResult r) => r.Status switch
    {
        LedgerStatus.Ok => WalletResult.Success(r.Balance) with { Replayed = r.Replayed },
        LedgerStatus.Refused => WalletResult.Fail(r.RefusalCode!, r.Balance) with { Replayed = r.Replayed },
        LedgerStatus.InsufficientBalance => WalletResult.Fail(ErrorCodes.InsufficientBalance, r.Balance) with { Replayed = r.Replayed },
        LedgerStatus.AlreadySeated => WalletResult.Fail(ErrorCodes.AlreadySeated, r.Balance) with { Replayed = r.Replayed },
        LedgerStatus.NotSeated => WalletResult.Fail(ErrorCodes.NotSeated, r.Balance) with { Replayed = r.Replayed },
        _ => WalletResult.Fail(ErrorCodes.InvalidAmount, r.Balance) with { Replayed = r.Replayed },
    };
}

/// <summary>Conversões entre os tipos do Server (strings de tier e de usuário) e os do <c>Limiar.Persistence</c>.</summary>
internal static class PgMapping
{
    public static RoomTier Tier(string tier) => tier switch
    {
        "rookie" => RoomTier.Rookie,
        "mid" => RoomTier.Mid,
        "high" => RoomTier.High,
        _ => throw new ArgumentException($"Tier desconhecido: '{tier}'.", nameof(tier)),
    };

    public static string Tier(RoomTier tier) => tier switch
    {
        RoomTier.Rookie => "rookie",
        RoomTier.Mid => "mid",
        RoomTier.High => "high",
        _ => throw new ArgumentOutOfRangeException(nameof(tier)),
    };

    /// <summary>Dono no banco; <c>null</c> se o usuário não é um uuid (sem conta).</summary>
    public static LedgerOwner? Owner(EscrowOwner owner) => owner.Type switch
    {
        EscrowOwnerType.Bot => LedgerOwner.Bot,
        _ => Guid.TryParse(owner.UserId, out var id) ? LedgerOwner.User(id) : null,
    };

    public static EscrowOwner Owner(LedgerOwner owner) =>
        owner.IsBot ? EscrowOwner.Bot : EscrowOwner.User(owner.UserId!.Value.ToString("D"));

    public static EscrowEntry Entry(LedgerEscrow e) =>
        new(e.TableId, e.Seat, Tier(e.Tier), Owner(e.Owner), e.Stack, e.HandNumber);
}
