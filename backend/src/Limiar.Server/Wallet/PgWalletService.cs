using Limiar.Contracts;
using Limiar.Persistence;

namespace Limiar.Server.Wallet;

/// <summary>
/// <see cref="IWalletService"/> no PostgreSQL (M4-T2, D-051): adaptador fino do <see cref="LedgerService"/>, que faz cada
/// operação numa transação (carteira/banca, <c>chip_ledger</c>/<c>house_ledger</c>, escrow e <c>wallet_operations</c>).
/// Mesma suíte de contrato do <see cref="InMemoryWalletService"/> (<c>WalletContractTests</c>).
/// <para>
/// A conta é o <c>users.id</c>, no formato canônico do <c>sub</c> (<see cref="PgMapping.TryAccount"/>). Qualquer outro
/// <c>userId</c> (token de dev/tester, ou o mesmo uuid escrito de outro jeito) não tem carteira: saldo 0 e débito recusado com
/// <c>INSUFFICIENT_BALANCE</c>. Crédito não depende do formato: o cash-out paga o dono gravado no escrow, e a devolução de escrow
/// órfão para um dono que não é conta lança exceção.
/// </para>
/// </summary>
public sealed class PgWalletService(LedgerService ledger) : IWalletService
{
    private readonly LedgerService _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
    private readonly BalanceCache _cache = new(id => ledger.GetBalanceAsync(id));

    /// <summary>
    /// Último saldo conhecido da conta (de qualquer operação ou leitura feita por este serviço), sem I/O: a thread da
    /// mesa não pode esperar o banco (<see cref="PgWalletBalanceReader"/>). Só exibição; nunca decide débito.
    /// </summary>
    public bool TryGetCachedBalance(string userId, out long balance)
    {
        balance = 0;
        return PgMapping.TryAccount(userId, out var id) && _cache.TryGet(id, out balance);
    }

    /// <summary>
    /// Marca do início de uma movimentação feita fora deste serviço (compra, crédito de anúncio). Tirar antes de ir ao
    /// banco e passar a <see cref="NotifyBalance"/>.
    /// </summary>
    public long BeginBalanceChange() => _cache.Begin();

    /// <summary>
    /// Saldo novo de uma movimentação feita fora deste serviço (login diário, anúncio, compra; SEC-M4L-08, SEC-M4L2-05),
    /// só depois do COMMIT. Atualiza o cache de exibição sem esperar o banco; nunca decide débito. Se cruzou com outra
    /// movimentação da conta, ou sem <paramref name="start"/> numa conta já conhecida, o saldo é relido em segundo plano
    /// (<see cref="BalanceCache"/>).
    /// </summary>
    public void NotifyBalance(Guid userId, long balance, long start = 0) => _ = _cache.Changed(userId, start, balance);

    /// <summary>Esquece o saldo de uma conta que está sendo excluída (03 §5.1).</summary>
    public void Forget(Guid userId) => _cache.Forget(userId);

    public async ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (!PgMapping.TryAccount(userId, out var id)) return 0;
        var start = _cache.Begin();
        var balance = await _ledger.GetBalanceAsync(id, ct).ConfigureAwait(false);
        _cache.Observed(id, start, balance);
        return balance;
    }

    public async ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) =>
        await _ledger.GetHouseBalanceAsync(PgMapping.Tier(tier), ct).ConfigureAwait(false);

    public async ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (PgMapping.Owner(request.Owner) is not { } owner)
            return WalletResult.Fail(ErrorCodes.InsufficientBalance, 0);
        var start = _cache.Begin();
        return Map(start, await _ledger.BuyInAsync(
            request.TableId, request.Seat, PgMapping.Tier(request.Tier), owner, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false));
    }

    public async ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        var mark = _cache.Begin();
        var r = await _ledger.BuyInGroupAsync(start, PgMapping.Tier(tier), amount, ct).ConfigureAwait(false);
        foreach (var (account, balance) in r.Balances) _ = _cache.Changed(account, mark, balance);
        return r.Refusal;
    }

    public async ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var start = _cache.Begin();
        return Map(start, await _ledger.TopUpAsync(request.TableId, request.Seat, request.Amount, request.IdempotencyKey, ct, request.PrivateTable).ConfigureAwait(false));
    }

    public async ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var start = _cache.Begin();
        return await _ledger.FindTopUpAsync(request.TableId, request.Seat, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false)
            is { } r ? Map(start, r) : null;
    }

    public async ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        var start = _cache.Begin();
        return Map(start, await _ledger.RevertTopUpAsync(
            original.TableId, original.Seat, original.Amount, original.IdempotencyKey, refusalCode, ct).ConfigureAwait(false));
    }

    public async ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var start = _cache.Begin();
        if (request.CheckedReverts() is { } buyIn)
            return PgMapping.Owner(buyIn.Owner) is { } owner
                ? Map(start, await _ledger.RevertBuyInAsync(buyIn.TableId, buyIn.Seat, PgMapping.Tier(buyIn.Tier), owner, buyIn.Amount,
                    buyIn.IdempotencyKey, ErrorCodes.ServerDraining, ct).ConfigureAwait(false))
                : WalletResult.Fail(ErrorCodes.NotSeated, 0); // sem conta no banco: o buy-in nunca debitou
        if (request.RefundsTo is { } orphanOwner)
            return PgMapping.Owner(orphanOwner) is { } payee
                ? Map(start, await _ledger.RefundOrphanEscrowAsync(request.TableId, request.Seat, payee, request.IdempotencyKey, ct).ConfigureAwait(false))
                : throw new ArgumentException( // crédito: nunca vira recusa comum; o escrow fica intacto (SEC-M4L-06)
                    $"Devolução {request.IdempotencyKey}: o dono '{orphanOwner.UserId}' não é uma conta no formato canônico.");
        return Map(start, await _ledger.CashOutAsync(request.TableId, request.Seat, request.Amount, request.IdempotencyKey, ct).ConfigureAwait(false));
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

    private WalletResult Map(long start, LedgerResult r)
    {
        if (r.Account is { } account) _ = _cache.Changed(account, start, r.Balance);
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

    /// <summary>
    /// A conta de um <c>userId</c>: só o uuid no formato <c>D</c> minúsculo, o que o auth emite no <c>sub</c>. Mesas, hub e
    /// Matchmaker comparam o <c>userId</c> como texto, então aceitar aqui outra escrita do mesmo uuid daria a dois "usuários" a
    /// mesma carteira (SEC-M4L-06).
    /// </summary>
    public static bool TryAccount(string? userId, out Guid id) =>
        Guid.TryParseExact(userId, "D", out id) && string.Equals(id.ToString("D"), userId, StringComparison.Ordinal);

    /// <summary>Dono no banco; <c>null</c> se o usuário não tem conta (<see cref="TryAccount"/>).</summary>
    public static LedgerOwner? Owner(EscrowOwner owner) => owner.Type switch
    {
        EscrowOwnerType.Bot => LedgerOwner.Bot,
        _ => TryAccount(owner.UserId, out var id) ? LedgerOwner.User(id) : null,
    };

    public static EscrowOwner Owner(LedgerOwner owner) =>
        owner.IsBot ? EscrowOwner.Bot : EscrowOwner.User(owner.UserId!.Value.ToString("D"));

    public static EscrowEntry Entry(LedgerEscrow e) =>
        new(e.TableId, e.Seat, Tier(e.Tier), Owner(e.Owner), e.Stack, e.HandNumber);
}
