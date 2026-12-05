namespace Limiar.Server.Wallet;

/// <summary>
/// Buy-in (03 §4 passo 3, §5 regra 1): numa única operação atômica, debita a carteira (<c>table_buyin</c>)
/// ou a banca do tier (bot) e cria o escrow <c>(TableId, Seat)</c> com <c>stack = Amount</c>.
/// </summary>
public sealed record BuyInRequest(
    string TableId, int Seat, string Tier, EscrowOwner Owner, long Amount, string IdempotencyKey);

/// <summary>Recompra/top-up (01 §8): debita a carteira (ou a banca, para bot) e soma ao stack do escrow.</summary>
public sealed record TopUpRequest(string TableId, int Seat, long Amount, string IdempotencyKey);

/// <summary>
/// Cash-out (03 §5 regra 3): apaga o escrow e credita <c>Amount</c> ao dono (carteira, <c>table_cashout</c>; bot:
/// banca). <c>Amount</c> é o valor decidido pela mesa (<c>PlayerRemoved.CashOut</c>) e nunca passa do stack do
/// escrow. Amount 0 apaga o escrow sem lançamento (o ledger não aceita delta 0).
/// </summary>
public sealed record CashOutRequest(string TableId, int Seat, long Amount, string IdempotencyKey);

/// <summary>Resultado de uma operação de carteira. <c>Balance</c>: saldo do dono depois (bot: banca do tier).</summary>
public sealed record WalletResult(bool Ok, string? Code, long Balance)
{
    public static WalletResult Success(long balance) => new(true, null, balance);
    public static WalletResult Fail(string code, long balance) => new(false, code, balance);
}

/// <summary>
/// Carteira e banca (regra de ouro 5, 03 §5). Toda operação tem <c>IdempotencyKey</c>: repetir uma operação
/// que deu certo devolve o mesmo resultado sem mexer em nada (<c>chip_ledger.idempotency_key UNIQUE</c>).
/// O saldo de usuário nunca fica negativo (<c>CHECK balance ≥ 0</c>); a banca dos bots pode (02 §6).
/// Cada operação que mexe em carteira e escrow é uma transação só: ou as duas mudam, ou nenhuma.
/// M2: <see cref="InMemoryWalletService"/>; M4: PostgreSQL com a mesma interface (hub e Matchmaker não mudam).
/// Erros (<c>Limiar.Contracts.ErrorCodes</c>): <c>INSUFFICIENT_BALANCE</c>, <c>ALREADY_SEATED</c> (assento
/// com escrow ou usuário já com escrow), <c>NOT_SEATED</c> (sem escrow), <c>INVALID_AMOUNT</c>.
/// </summary>
public interface IWalletService
{
    ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default);

    /// <summary>Saldo da banca dos bots do tier (02 §6, <c>house_accounts</c>).</summary>
    ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default);

    ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default);

    ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default);

    /// <summary>Desfaz um <see cref="TopUpAsync"/> que a mesa recusou: tira do escrow e devolve ao dono.</summary>
    ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, CancellationToken ct = default);

    ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default);
}
