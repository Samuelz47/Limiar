using Limiar.Persistence;

namespace Limiar.Server.Wallet;

/// <summary>
/// Buy-in (03 §4 passo 3, §5 regra 1): numa única operação atômica, debita a carteira (<c>table_buyin</c>)
/// ou a banca do tier (bot) e cria o escrow <c>(TableId, Seat)</c> com <c>stack = Amount</c>.
/// </summary>
public sealed record BuyInRequest(
    string TableId, int Seat, string Tier, EscrowOwner Owner, long Amount, string IdempotencyKey);

/// <summary>Recompra/top-up (01 §8): debita a carteira (ou a banca, para bot) e soma ao stack do escrow.</summary>
public sealed record TopUpRequest(string TableId, int Seat, long Amount, string IdempotencyKey)
{
    /// <summary>
    /// Mesa privada (03 §3.12.3): o débito passa pela conferência única, na mesma transação, e a recusa dela volta em
    /// <see cref="WalletResult.Code"/> (<see cref="PrivateEntryCodes"/>) sem ficar na chave. Não faz parte do conteúdo da chave.
    /// </summary>
    public bool PrivateTable { get; init; }
}

/// <summary>
/// Cash-out (03 §5 regra 3): apaga o escrow e credita <c>Amount</c> ao dono (carteira, <c>table_cashout</c>; bot:
/// banca). <c>Amount</c> é o valor decidido pela mesa (<c>PlayerRemoved.CashOut</c>) e nunca passa do stack do
/// escrow. Amount 0 apaga o escrow sem lançamento (o ledger não aceita delta 0).
/// </summary>
public sealed record CashOutRequest(string TableId, int Seat, long Amount, string IdempotencyKey)
{
    /// <summary>
    /// Preenchido, é o <b>estorno</b> deste buy-in (P-137, SEC-FX-02): a carteira espera um commit dele em voo antes de ler o
    /// escrow e, se ele não gravou nada, grava <see cref="Limiar.Contracts.ErrorCodes.ServerDraining"/> na chave dele, para que
    /// um buy-in atrasado não debite nem crie escrow. Montado só por <see cref="RevertOf"/>.
    /// </summary>
    public BuyInRequest? Reverts { get; init; }

    /// <summary>
    /// Preenchido, é a <b>devolução do escrow órfão</b> deste dono (P-402): a carteira paga o stack inteiro que ler sob a trava e
    /// ignora <see cref="Amount"/>, que é só o valor visto antes dela (SEC-R187-01, P-418). Montado só por <see cref="RefundOf"/>.
    /// </summary>
    public EscrowOwner? RefundsTo { get; init; }

    /// <summary>A devolução de <paramref name="orphan"/>, com a chave do crash recovery (03 §5 regra 4).</summary>
    public static CashOutRequest RefundOf(EscrowEntry orphan)
    {
        ArgumentNullException.ThrowIfNull(orphan);
        return new(orphan.TableId, orphan.Seat, orphan.Stack,
            $"crash:{orphan.TableId}:{orphan.Seat}:{orphan.HandNumber}:{orphan.Owner.UserId ?? "bot"}") { RefundsTo = orphan.Owner };
    }

    /// <summary>O estorno de <paramref name="buyIn"/>: mesmo assento e valor, chave <c>revert:{chave}</c>.</summary>
    public static CashOutRequest RevertOf(BuyInRequest buyIn)
    {
        ArgumentNullException.ThrowIfNull(buyIn);
        return new(buyIn.TableId, buyIn.Seat, buyIn.Amount, RevertKey(buyIn)) { Reverts = buyIn };
    }

    /// <summary>
    /// O buy-in a estornar, ou <c>null</c> num cash-out comum. Um pedido que não é exatamente o de <see cref="RevertOf"/>
    /// (outra chave, assento ou valor) é erro de quem chama.
    /// </summary>
    internal BuyInRequest? CheckedReverts() =>
        Reverts is null || this == RevertOf(Reverts)
            ? Reverts
            : throw new ArgumentException($"Estorno {IdempotencyKey} não corresponde ao buy-in {Reverts.IdempotencyKey}.");

    private static string RevertKey(BuyInRequest buyIn) => "revert:" + buyIn.IdempotencyKey;
}

/// <summary>
/// Resultado de uma operação de carteira. <c>Balance</c>: saldo do dono depois (bot: banca do tier).
/// <c>Replayed</c>: a <c>IdempotencyKey</c> já tinha sido usada e nada mudou agora; o resultado é o desfecho gravado
/// da 1ª vez (ou <c>INVALID_AMOUNT</c>, se a mesma chave veio com outro conteúdo). Quem chama <b>nunca</b> repete o
/// efeito fora da carteira num replay (ex.: mandar a recompra à mesa de novo criaria fichas sem débito, SEC-T8-01).
/// </summary>
public sealed record WalletResult(bool Ok, string? Code, long Balance, bool Replayed = false)
{
    public static WalletResult Success(long balance) => new(true, null, balance);
    public static WalletResult Fail(string code, long balance) => new(false, code, balance);
}

/// <summary>
/// Carteira e banca (regra de ouro 5, 03 §5). Toda operação tem <c>IdempotencyKey</c>: repetir uma operação
/// que deu certo devolve o mesmo resultado, marcado <see cref="WalletResult.Replayed"/>, sem mexer em nada
/// (<c>chip_ledger.idempotency_key UNIQUE</c>). A chave fica presa ao conteúdo da 1ª operação (mesa, assento,
/// valor; buy-in: também dono e tier) e à conta (recompra: o dono do escrow tem de ser o da 1ª vez, SEC-T8-08 a): a
/// mesma chave com outro conteúdo ou de outra conta dá <c>INVALID_AMOUNT</c> sem efeito e sem saldo (SEC-T8-08 b).
/// O saldo de usuário nunca fica negativo (<c>CHECK balance ≥ 0</c>); a banca dos bots pode (02 §6).
/// Cada operação que mexe em carteira e escrow é uma transação só: ou as duas mudam, ou nenhuma.
/// M2: <see cref="InMemoryWalletService"/>; M4: <see cref="PgWalletService"/> (PostgreSQL, D-051), com a mesma suíte de
/// contrato (<c>WalletContractTests</c>).
/// Erros (<c>Limiar.Contracts.ErrorCodes</c>): <c>INSUFFICIENT_BALANCE</c>, <c>ALREADY_SEATED</c> (assento
/// com escrow ou usuário já com escrow), <c>NOT_SEATED</c> (sem escrow), <c>INVALID_AMOUNT</c>.
/// </summary>
public interface IWalletService
{
    ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default);

    /// <summary>Saldo da banca dos bots do tier (02 §6, <c>house_accounts</c>).</summary>
    ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default);

    ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default);

    /// <summary>
    /// Entrada do grupo na partida privada (03 §3.12.3): numa transação só, debita <paramref name="amount"/> de cada pessoa e cria o
    /// escrow do assento dela (a posição em <see cref="PrivateStart.Players"/>), com a chave
    /// <see cref="LedgerService.PrivateBuyInKey"/>. <c>null</c>: todos debitados; recusa: nada gravado. <b>Exceção é desfecho
    /// desconhecido e não se repete</b>: estorne cada assento. Uma carteira que não a implementa recusa o grupo.
    /// </summary>
    ValueTask<PrivateEntryRefusal?> BuyInGroupAsync(PrivateStart start, string tier, long amount, CancellationToken ct = default) =>
        ValueTask.FromResult<PrivateEntryRefusal?>(PrivateEntryRefusal.Group);

    ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default);

    /// <summary>
    /// Desfecho gravado da recompra com esta chave, sem efeito: <c>null</c> se a chave nunca foi usada; senão o
    /// resultado marcado <see cref="WalletResult.Replayed"/> (<c>Ok</c> = débito feito e não estornado; recusa = o
    /// código gravado por <see cref="RevertTopUpAsync"/>; <c>INVALID_AMOUNT</c> = chave com outro conteúdo).
    /// M4: <c>SELECT</c> no <c>chip_ledger</c> pela <c>idempotency_key</c>.
    /// </summary>
    ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default);

    /// <summary>
    /// Desfaz um <see cref="TopUpAsync"/> que a mesa recusou: tira do escrow e devolve ao dono. A chave original passa
    /// a guardar a recusa (<paramref name="refusalCode"/>): repetir a recompra com ela devolve essa recusa, sem débito.
    /// </summary>
    ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default);

    /// <summary>
    /// Cash-out (paga e apaga o escrow) ou, com <see cref="CashOutRequest.Reverts"/>, o estorno de um buy-in: espera o
    /// commit dele em voo; sem buy-in gravado, volta <c>NOT_SEATED</c> e a chave dele passa a guardar a recusa (P-137).
    /// Com <see cref="CashOutRequest.RefundsTo"/>, a devolução de um escrow órfão: paga o stack lido sob a trava (P-418).
    /// </summary>
    ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default);

    /// <summary>
    /// Fichas que entraram na mesa pelo ledger (<c>refId = tableId</c>): débitos de buy-in e recompra − estornos −
    /// cash-outs, de carteiras e bancas. Base do <c>INV-02-LEDGER</c> (SEC-T8-02): com a mesa parada, é igual ao livro
    /// de fichas dela (<c>TableCashBook.Expected</c>) mais o que foi debitado e a mesa ainda não publicou.
    /// </summary>
    ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default);

    /// <summary>
    /// Os dois lados da <c>INV-02-LEDGER</c> de uma mesa lidos juntos: <see cref="GetTableNetAsync"/> e Σ dos stacks em
    /// escrow da mesa. No PostgreSQL é uma consulta só por fim de mão (03 §5 regra 6, SEC-T8-08 d).
    /// </summary>
    ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default);
}

/// <summary>Ledger da mesa (débitos − estornos − cash-outs, <c>refId = tableId</c>) e Σ escrow da mesa.</summary>
public readonly record struct TableLedgerAudit(long LedgerNet, long EscrowTotal);
