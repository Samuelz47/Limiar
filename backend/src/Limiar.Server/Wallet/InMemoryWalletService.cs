using Limiar.Contracts;
using Limiar.Persistence;

namespace Limiar.Server.Wallet;

/// <summary>Configuração da carteira em memória (dev/M2).</summary>
public sealed class InMemoryWalletOptions
{
    /// <summary>
    /// Saldo com que uma conta nasce no primeiro acesso (auth e bônus de cadastro reais só no M4). O
    /// <c>AddLimiarMatchmaking</c> usa o <c>signupBonus</c> de <c>economy.json</c> se não for configurado.
    /// </summary>
    public long InitialBalance { get; set; } = 2_000;

    /// <summary>
    /// Conferência da entrada na mesa privada, no lugar do <see cref="IPrivateEntryGate"/>, que só roda no banco. Nula: recusa, como
    /// lá. Só os testes a preenchem.
    /// </summary>
    public Func<PrivateStart, PrivateEntryRefusal?>? CheckPrivateStart { get; set; }

    /// <summary>O mesmo para a recompra: mesa, conta e valor.</summary>
    public Func<string, string, long, PrivateEntryRefusal?>? CheckPrivateRebuy { get; set; }
}

/// <summary>Motivos de lançamento (03 §5 <c>ledger_reason</c>; os de banca seguem 02 §6).</summary>
public static class LedgerReasons
{
    public const string TableBuyIn = "table_buyin";
    public const string TableCashOut = "table_cashout";
    public const string BotBuyIn = "bot_buyin";
    public const string BotRebuy = "bot_rebuy";
    public const string BotCashOut = "bot_cashout";
}

/// <summary>Lançamento do ledger em memória. <c>Account</c> = <c>user:{id}</c> ou <c>house:{tier}</c>.</summary>
public sealed record LedgerEntry(
    string Account, long Delta, long BalanceAfter, string Reason, string RefId, string IdempotencyKey);

/// <summary>
/// <see cref="IWalletService"/> em memória (M2), thread-safe. Carteira, banca, ledger e escrow mudam sob o
/// mesmo lock (<see cref="InMemoryEscrowStore.Gate"/>): cada operação é atômica e o saldo de usuário nunca
/// fica negativo. Cada <c>IdempotencyKey</c> aplicada fica gravada com o conteúdo da operação e o desfecho dela:
/// repetir devolve o desfecho marcado <see cref="WalletResult.Replayed"/>, sem efeito; outro conteúdo com a mesma
/// chave dá <c>INVALID_AMOUNT</c> (o <c>UNIQUE</c> do <c>chip_ledger</c> no M4). O estorno de uma recompra troca o
/// desfecho da chave original pela recusa da mesa (SEC-T8-01).
/// </summary>
public sealed class InMemoryWalletService(InMemoryEscrowStore escrow, InMemoryWalletOptions? options = null) : IWalletService
{
    private readonly InMemoryEscrowStore _escrow = escrow ?? throw new ArgumentNullException(nameof(escrow));
    private readonly long _initialBalance = Math.Max(0, (options ?? new()).InitialBalance);
    private readonly InMemoryWalletOptions _options = options ?? new();
    private readonly Dictionary<string, long> _balances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _house = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Applied> _applied = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _tableNet = new(StringComparer.Ordinal);
    private readonly List<LedgerEntry> _ledger = [];

    /// <summary>Operação já aplicada: o conteúdo e a conta (dono do escrow) a que a chave ficou presa e o desfecho gravado.</summary>
    private sealed record Applied(string Content, WalletResult Result, EscrowOwner? Owner = null);

    private Lock Gate => _escrow.Gate;

    public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        lock (Gate) return ValueTask.FromResult(Balance(userId));
    }

    public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tier);
        lock (Gate) return ValueTask.FromResult(_house.GetValueOrDefault(tier));
    }

    public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        var content = Content(request);
        lock (Gate)
        {
            if (Replay(request.IdempotencyKey, content) is { } done) return Done(done);
            if (request.Amount <= 0) return Fail(ErrorCodes.InvalidAmount, request.Owner, request.Tier);
            if (_escrow.Find(request.TableId, request.Seat) is not null
                || (request.Owner.Type == EscrowOwnerType.User && _escrow.FindUser(request.Owner.UserId!) is not null))
                return Fail(ErrorCodes.AlreadySeated, request.Owner, request.Tier);

            var key = request.IdempotencyKey;
            var refId = request.TableId;
            long after;
            if (request.Owner.Type == EscrowOwnerType.User)
            {
                var user = request.Owner.UserId!;
                if (Balance(user) < request.Amount) return Fail(ErrorCodes.InsufficientBalance, request.Owner, request.Tier);
                after = MoveUser(user, -request.Amount, LedgerReasons.TableBuyIn, refId, key);
            }
            else
            {
                after = MoveHouse(request.Tier, -request.Amount, LedgerReasons.BotBuyIn, refId, key);
            }
            _escrow.Insert(new EscrowEntry(request.TableId, request.Seat, request.Tier, request.Owner, request.Amount, 0));
            return Commit(key, content, after);
        }
    }

    public ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        ArgumentOutOfRangeException.ThrowIfZero(start.Players.Count);
        BuyInRequest[] buyIns = [.. start.Players.Select((p, seat) => new BuyInRequest(
            start.TableId, seat, tier, EscrowOwner.User(p.Account.ToString("D")), amount, LedgerService.PrivateBuyInKey(start, seat)))];
        lock (Gate)
        {
            if (buyIns.Any(b => _applied.ContainsKey(b.IdempotencyKey) || _escrow.Find(b.TableId, b.Seat) is not null
                    || _escrow.FindUser(b.Owner.UserId!) is not null)
                || buyIns.DistinctBy(b => b.Owner).Count() != buyIns.Length)
                return ValueTask.FromResult<PrivateEntryRefusal?>(PrivateEntryRefusal.Group);
            var refusal = _options.CheckPrivateStart is { } check ? check(start) : PrivateEntryRefusal.Group;
            if (refusal is { Account: null }) return ValueTask.FromResult<PrivateEntryRefusal?>(refusal);
            foreach (var p in start.Players)
            {
                if (refusal?.Account == p.Account) return ValueTask.FromResult<PrivateEntryRefusal?>(refusal);
                if (Balance(p.Account.ToString("D")) < amount)
                    return ValueTask.FromResult<PrivateEntryRefusal?>(new(p.Account, PrivateEntryCodes.InsufficientBalance));
            }
            if (refusal is not null) return ValueTask.FromResult<PrivateEntryRefusal?>(PrivateEntryRefusal.Group);

            foreach (var b in buyIns)
            {
                var after = MoveUser(b.Owner.UserId!, -amount, LedgerReasons.TableBuyIn, b.TableId, b.IdempotencyKey);
                _escrow.Insert(new EscrowEntry(b.TableId, b.Seat, b.Tier, b.Owner, amount, 0));
                _applied[b.IdempotencyKey] = new Applied(Content(b), WalletResult.Success(after));
            }
            return ValueTask.FromResult<PrivateEntryRefusal?>(null);
        }
    }

    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        var content = Content(request);
        lock (Gate)
        {
            if (Replay(request.IdempotencyKey, content, request.TableId, request.Seat) is { } done) return Done(done);
            if (_escrow.Find(request.TableId, request.Seat) is not { } e) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            if (request.Amount <= 0) return Fail(ErrorCodes.InvalidAmount, e.Owner, e.Tier);
            if (request.PrivateTable)
            {
                var refusal = e.Owner.Type == EscrowOwnerType.Bot ? new PrivateEntryRefusal(null, PrivateEntryCodes.EntryNotAllowed)
                    : _options.CheckPrivateRebuy is { } check ? check(e.TableId, e.Owner.UserId!, request.Amount)
                    : new PrivateEntryRefusal(null, PrivateEntryCodes.EntryNotAllowed);
                if (refusal is not null)
                {
                    var code = refusal.Code == PrivateEntryCodes.StartFailed ? PrivateEntryCodes.EntryNotAllowed : refusal.Code;
                    return Fail(code, e.Owner, e.Tier);
                }
            }

            long after;
            if (e.Owner.Type == EscrowOwnerType.User)
            {
                if (Balance(e.Owner.UserId!) < request.Amount) return Fail(ErrorCodes.InsufficientBalance, e.Owner, e.Tier);
                after = MoveUser(e.Owner.UserId!, -request.Amount, LedgerReasons.TableBuyIn, e.TableId, request.IdempotencyKey);
            }
            else
            {
                after = MoveHouse(e.Tier, -request.Amount, LedgerReasons.BotRebuy, e.TableId, request.IdempotencyKey);
            }
            _escrow.Replace(e with { Stack = e.Stack + request.Amount });
            return Commit(request.IdempotencyKey, content, after, e.Owner);
        }
    }

    public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        lock (Gate) return ValueTask.FromResult(Replay(request.IdempotencyKey, Content(request), request.TableId, request.Seat));
    }

    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentException.ThrowIfNullOrWhiteSpace(original.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(refusalCode);
        var key = "revert:" + original.IdempotencyKey;
        var content = Content(original);
        lock (Gate)
        {
            if (Replay(key, content) is { } done) return Done(done);
            // Só se desfaz um débito feito com este mesmo conteúdo e ainda não estornado.
            if (!_applied.TryGetValue(original.IdempotencyKey, out var debit) || debit.Content != content || !debit.Result.Ok)
                return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.InvalidAmount, 0));
            if (_escrow.Find(original.TableId, original.Seat) is not { } e) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            if (debit.Owner is { } owner && owner != e.Owner) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.InvalidAmount, 0));
            if (e.Stack < original.Amount) return Fail(ErrorCodes.InvalidAmount, e.Owner, e.Tier);

            var after = e.Owner.Type == EscrowOwnerType.User
                ? MoveUser(e.Owner.UserId!, original.Amount, LedgerReasons.TableCashOut, e.TableId, key)
                : MoveHouse(e.Tier, original.Amount, LedgerReasons.BotCashOut, e.TableId, key);
            _escrow.Replace(e with { Stack = e.Stack - original.Amount });
            // A chave original deixa de ser "débito feito": repetir a recompra com ela devolve a recusa da mesa.
            _applied[original.IdempotencyKey] = debit with { Result = WalletResult.Fail(refusalCode, after) };
            return Commit(key, content, after);
        }
    }

    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        var content = Content(request);
        var reverts = request.CheckedReverts();
        lock (Gate)
        {
            if (Replay(request.IdempotencyKey, content) is { } done) return Done(done);
            if (reverts is not null && !Revertible(reverts)) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            if (_escrow.Find(request.TableId, request.Seat) is not { } e || (reverts is not null && e.Owner != reverts.Owner)
                || (request.RefundsTo is { } payee && e.Owner != payee))
                return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            // A mesa só tira fichas do stack (fold/forfeit): cash-out acima do escrow criaria fichas (regra de ouro 6).
            // O estorno devolve o buy-in inteiro: ninguém jogou com ele (P-137).
            // A devolução do escrow órfão paga o stack de agora, não o valor lido antes (SEC-R187-01).
            var amount = request.RefundsTo is null ? request.Amount : e.Stack;
            if (amount < 0 || amount > e.Stack || (reverts is not null && amount != e.Stack)) return Fail(ErrorCodes.InvalidAmount, e.Owner, e.Tier);

            var after = e.Owner.Type == EscrowOwnerType.User
                ? MoveUser(e.Owner.UserId!, amount, LedgerReasons.TableCashOut, e.TableId, request.IdempotencyKey)
                : MoveHouse(e.Tier, amount, LedgerReasons.BotCashOut, e.TableId, request.IdempotencyKey);
            _escrow.Remove(e.TableId, e.Seat);
            return Commit(request.IdempotencyKey, content, after);
        }
    }

    public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        lock (Gate) return ValueTask.FromResult(_tableNet.GetValueOrDefault(tableId));
    }

    public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        lock (Gate) return ValueTask.FromResult(new TableLedgerAudit(_tableNet.GetValueOrDefault(tableId), _escrow.TableStack(tableId)));
    }

    // ------------------------------------------------ só em memória (dev e testes)

    /// <summary>Define o saldo de uma conta (dev/testes; no M4 o saldo só muda pelo ledger).</summary>
    public void SetBalance(string userId, long balance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentOutOfRangeException.ThrowIfNegative(balance);
        lock (Gate) _balances[userId] = balance;
    }

    /// <summary>Σ saldos das carteiras já criadas.</summary>
    public long TotalUserBalance
    {
        get { lock (Gate) return _balances.Values.Sum(); }
    }

    /// <summary>Σ bancas (pode ser negativa).</summary>
    public long TotalHouseBalance
    {
        get { lock (Gate) return _house.Values.Sum(); }
    }

    public IReadOnlyList<LedgerEntry> Ledger
    {
        get { lock (Gate) return [.. _ledger]; }
    }

    // ------------------------------------------------ internos (com Gate tomado)

    /// <summary>
    /// O estorno tem um débito deste buy-in para desfazer? Sem nada gravado na chave, grava a recusa nela: um buy-in que
    /// chegue depois não debita (P-137, como o <c>RevertBuyInAsync</c> do PostgreSQL).
    /// </summary>
    private bool Revertible(BuyInRequest buyIn)
    {
        if (_applied.TryGetValue(buyIn.IdempotencyKey, out var debit))
            return debit.Content == Content(buyIn) && debit.Result.Ok;
        if (buyIn.Amount > 0)
            _applied[buyIn.IdempotencyKey] = new Applied(Content(buyIn), WalletResult.Fail(ErrorCodes.ServerDraining,
                buyIn.Owner.Type == EscrowOwnerType.User ? Balance(buyIn.Owner.UserId!) : _house.GetValueOrDefault(buyIn.Tier)));
        return false;
    }

    private long Balance(string userId)
    {
        if (!_balances.TryGetValue(userId, out var b))
            _balances[userId] = b = _initialBalance;
        return b;
    }

    private long MoveUser(string userId, long delta, string reason, string refId, string key)
    {
        var after = Balance(userId) + delta;
        if (after < 0) throw new InvalidOperationException("Saldo negativo (CHECK balance ≥ 0).");
        _balances[userId] = after;
        Record(new LedgerEntry("user:" + userId, delta, after, reason, refId, key));
        return after;
    }

    private long MoveHouse(string tier, long delta, string reason, string refId, string key)
    {
        var after = _house.GetValueOrDefault(tier) + delta;
        _house[tier] = after;
        Record(new LedgerEntry("house:" + tier, delta, after, reason, refId, key));
        return after;
    }

    /// <summary>Lança no ledger (delta 0 não lança) e soma no saldo de fichas da mesa (<c>refId</c>).</summary>
    private void Record(LedgerEntry entry)
    {
        if (entry.Delta == 0) return;
        _ledger.Add(entry);
        _tableNet[entry.RefId] = _tableNet.GetValueOrDefault(entry.RefId) - entry.Delta;
    }

    private ValueTask<WalletResult> Commit(string key, string content, long balance, EscrowOwner? owner = null)
    {
        var result = WalletResult.Success(balance);
        _applied[key] = new Applied(content, result, owner);
        return ValueTask.FromResult(result);
    }

    /// <summary>
    /// Chave já usada: o desfecho gravado (mesmo conteúdo e, na recompra, mesma conta que o dono atual do escrow) ou
    /// <c>INVALID_AMOUNT</c> sem saldo (outro conteúdo ou outra conta, SEC-T8-08 a/b), marcado como replay. Chave nova:
    /// <c>null</c>.
    /// </summary>
    private WalletResult? Replay(string key, string content, string? tableId = null, int seat = 0)
    {
        if (!_applied.TryGetValue(key, out var done)) return null;
        var owner = tableId is null ? null : _escrow.Find(tableId, seat)?.Owner;
        var same = done.Content == content && (done.Owner is null || owner is null || done.Owner == owner);
        return (same ? done.Result : WalletResult.Fail(ErrorCodes.InvalidAmount, 0)) with { Replayed = true };
    }

    private static string Content(BuyInRequest r) =>
        $"buyin|{r.TableId}|{r.Seat}|{r.Tier}|{r.Owner.Type}:{r.Owner.UserId}|{r.Amount}";

    private static string Content(TopUpRequest r) => $"topup|{r.TableId}|{r.Seat}|{r.Amount}";

    /// <summary>A devolução do escrow órfão não prende a chave ao valor: repetir devolve o desfecho, qualquer que tenha sido o pago.</summary>
    private static string Content(CashOutRequest r) =>
        r.RefundsTo is null ? $"cashout|{r.TableId}|{r.Seat}|{r.Amount}" : $"cashout|{r.TableId}|{r.Seat}|refund";

    private static ValueTask<WalletResult> Done(WalletResult result) => ValueTask.FromResult(result);

    private ValueTask<WalletResult> Fail(string code, EscrowOwner owner, string tier) =>
        ValueTask.FromResult(WalletResult.Fail(code,
            owner.Type == EscrowOwnerType.User ? Balance(owner.UserId!) : _house.GetValueOrDefault(tier)));
}
