using Limiar.Contracts;

namespace Limiar.Server.Wallet;

/// <summary>Configuração da carteira em memória (dev/M2).</summary>
public sealed class InMemoryWalletOptions
{
    /// <summary>
    /// Saldo com que uma conta nasce no primeiro acesso (auth e bônus de cadastro reais só no M4). O
    /// <c>AddLimiarMatchmaking</c> usa o <c>signupBonus</c> de <c>economy.json</c> se não for configurado.
    /// </summary>
    public long InitialBalance { get; set; } = 2_000;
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
/// mesmo lock (<see cref="InMemoryEscrowStore.Gate"/>): cada operação é atômica, o saldo de usuário nunca
/// fica negativo e uma <c>IdempotencyKey</c> já aplicada devolve o resultado gravado sem efeito.
/// </summary>
public sealed class InMemoryWalletService(InMemoryEscrowStore escrow, InMemoryWalletOptions? options = null) : IWalletService
{
    private readonly InMemoryEscrowStore _escrow = escrow ?? throw new ArgumentNullException(nameof(escrow));
    private readonly long _initialBalance = Math.Max(0, (options ?? new()).InitialBalance);
    private readonly Dictionary<string, long> _balances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _house = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WalletResult> _applied = new(StringComparer.Ordinal);
    private readonly List<LedgerEntry> _ledger = [];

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
        lock (Gate)
        {
            if (_applied.TryGetValue(request.IdempotencyKey, out var done)) return Done(done);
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
            return Commit(key, after);
        }
    }

    public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        lock (Gate)
        {
            if (_applied.TryGetValue(request.IdempotencyKey, out var done)) return Done(done);
            if (_escrow.Find(request.TableId, request.Seat) is not { } e) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            if (request.Amount <= 0) return Fail(ErrorCodes.InvalidAmount, e.Owner, e.Tier);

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
            return Commit(request.IdempotencyKey, after);
        }
    }

    public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        var key = "revert:" + original.IdempotencyKey;
        lock (Gate)
        {
            if (_applied.TryGetValue(key, out var done)) return Done(done);
            if (_applied.GetValueOrDefault(original.IdempotencyKey) is not { Ok: true })
                return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.InvalidAmount, 0)); // nada a desfazer
            if (_escrow.Find(original.TableId, original.Seat) is not { } e) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            if (e.Stack < original.Amount) return Fail(ErrorCodes.InvalidAmount, e.Owner, e.Tier);

            var after = e.Owner.Type == EscrowOwnerType.User
                ? MoveUser(e.Owner.UserId!, original.Amount, LedgerReasons.TableCashOut, e.TableId, key)
                : MoveHouse(e.Tier, original.Amount, LedgerReasons.BotCashOut, e.TableId, key);
            _escrow.Replace(e with { Stack = e.Stack - original.Amount });
            return Commit(key, after);
        }
    }

    public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.IdempotencyKey);
        lock (Gate)
        {
            if (_applied.TryGetValue(request.IdempotencyKey, out var done)) return Done(done);
            if (_escrow.Find(request.TableId, request.Seat) is not { } e) return ValueTask.FromResult(WalletResult.Fail(ErrorCodes.NotSeated, 0));
            // A mesa só tira fichas do stack (fold/forfeit): cash-out acima do escrow criaria fichas (regra de ouro 6).
            if (request.Amount < 0 || request.Amount > e.Stack) return Fail(ErrorCodes.InvalidAmount, e.Owner, e.Tier);

            var after = e.Owner.Type == EscrowOwnerType.User
                ? MoveUser(e.Owner.UserId!, request.Amount, LedgerReasons.TableCashOut, e.TableId, request.IdempotencyKey)
                : MoveHouse(e.Tier, request.Amount, LedgerReasons.BotCashOut, e.TableId, request.IdempotencyKey);
            _escrow.Remove(e.TableId, e.Seat);
            return Commit(request.IdempotencyKey, after);
        }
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
        if (delta != 0) _ledger.Add(new LedgerEntry("user:" + userId, delta, after, reason, refId, key));
        return after;
    }

    private long MoveHouse(string tier, long delta, string reason, string refId, string key)
    {
        var after = _house.GetValueOrDefault(tier) + delta;
        _house[tier] = after;
        if (delta != 0) _ledger.Add(new LedgerEntry("house:" + tier, delta, after, reason, refId, key));
        return after;
    }

    private ValueTask<WalletResult> Commit(string key, long balance)
    {
        var result = WalletResult.Success(balance);
        _applied[key] = result;
        return ValueTask.FromResult(result);
    }

    private static ValueTask<WalletResult> Done(WalletResult result) => ValueTask.FromResult(result);

    private ValueTask<WalletResult> Fail(string code, EscrowOwner owner, string tier) =>
        ValueTask.FromResult(WalletResult.Fail(code,
            owner.Type == EscrowOwnerType.User ? Balance(owner.UserId!) : _house.GetValueOrDefault(tier)));
}
