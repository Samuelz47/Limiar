namespace Limiar.Persistence;

/// <summary>O que a consulta à loja diz do dinheiro (03 §3.9.4 e §3.9.5).</summary>
public enum StoreMoney
{
    Pending,
    /// <summary>Pendente que caiu, sem cobrança.</summary>
    Canceled,
    Paid,
    /// <summary>A loja ainda não decidiu: nada muda.</summary>
    Unsettled,
    Refunded,
}

/// <summary>
/// Uma transação como a <b>loja</b> a descreveu. Nada aqui vem do app. <c>TransactionId</c>: <c>orderId</c> (Google) ou
/// <c>transactionId</c> (Apple). <c>CheckedAt</c>: <c>signedDate</c> (Apple) ou o início da consulta (Google).
/// </summary>
public sealed record StorePurchase(string Store, string? TransactionId, string? Token, string Sku, StoreMoney Money, DateTimeOffset CheckedAt)
{
    public const string Google = "google";
    public const string Apple = "apple";

    public int Quantity { get; init; } = 1;
    /// <summary>O identificador que o app levou à cobrança (<c>obfuscatedAccountId</c> | <c>appAccountToken</c>).</summary>
    public Guid? IntentId { get; init; }
    public bool IsTest { get; init; }
    /// <summary>Código promocional, recompensa ou preço 0: ninguém pagou.</summary>
    public bool Free { get; init; }
    public long? PriceMicros { get; init; }
    public string? Currency { get; init; }
    public string? Country { get; init; }
    public DateTimeOffset? PaidAt { get; init; }
    /// <summary>Milésimos de %, se a loja devolveu só parte.</summary>
    public int? PartialRefund { get; init; }
    public bool Consumed { get; init; }
}

/// <summary>Os números do <c>economy.json</c> (<c>chipStore</c>, 02 §8.9).</summary>
public sealed record PurchaseLimits(
    IReadOnlyDictionary<string, long> Packs, int AbuseRefunds, TimeSpan AbuseWindow,
    TimeSpan GuardAccountAge, int GuardPurchases, TimeSpan GuardPer, TimeSpan OpenIntent,
    int NoQuestionsDays, long LargeDebt, long SandboxDaily);

public enum ChipPurchaseOutcome
{
    Credited, AlreadyCredited, Pending, Refunded, Rejected,
    /// <summary>SKU fora da tabela numa compra nova, ou loja indecisa: nada foi gravado; repetir depois.</summary>
    UnknownSku, Unsettled,
}

/// <summary>Resultado de aplicar uma consulta. <c>Balance</c> só vem quando a carteira mudou agora.</summary>
public sealed record ChipPurchaseResult(ChipPurchaseOutcome Outcome, long? Id = null, Guid? UserId = null, long Chips = 0, long DebtPaid = 0,
    long? Balance = null, string? Reason = null, bool NeedsConsume = false);

public enum OpenStatus { Opened, Disabled, NoAccount, Seated, Debt, Suspended, Limit }

public sealed record OpenResult(OpenStatus Status, Guid IntentId = default, DateTimeOffset ExpiresAt = default, long Debt = 0, DateTimeOffset? NextAvailableAt = null);

/// <summary>As travas 6 a 8 de 03 §3.9.3 de uma conta e dos aparelhos dela.</summary>
public sealed record PurchaseGates(long Debt, bool Suspended, bool Limited, DateTimeOffset? NextAvailableAt)
{
    public bool Closed => Debt > 0 || Suspended || Limited;
}

/// <summary>O que se faz uma vez só por compra (<c>alerts_due</c>/<c>alerts_sent</c>). Os valores estão no banco: não renumerar.</summary>
[Flags]
public enum PurchaseAlerts
{
    None = 0,
    NotCredited = 1,        // 4802
    LargeDebt = 2,          // 4804
    RefundStuck = 4,        // 4805
    RefundedTwice = 8,      // 4806
    TransferSuspect = 16,   // 4807
    NotConsumed = 32,       // 4808
    PartialRefund = 64,     // 4810
    GuardBypass = 128,      // 4812
    /// <summary>Não é alerta: o cálculo do repasse que a retirada ficou devendo.</summary>
    TransferCheck = 256,
}

public sealed record PurchaseAlert(long Id, PurchaseAlerts Due, string? Reason);

/// <summary>Compra que a varredura precisa consultar ou consumir.</summary>
public sealed record PurchaseRef(long Id, string Store, string? TransactionId, string? Token, string Sku);

/// <summary>Uma compra como os comandos do PO a mostram.</summary>
public sealed record PurchaseInfo(long Id, Guid? UserId, string Store, string? TransactionId, string Sku, long Chips, string State, string? RefundVia,
    long RefundDebited, long Debt, bool IsTest, DateTimeOffset CreatedAt, DateTimeOffset? CreditedAt, DateTimeOffset? RefundedAt, string? RejectReason)
{
    public DateTimeOffset? PurchasedAt { get; init; }
    public long? PriceMicros { get; init; }
    public string? Currency { get; init; }
    public DateTimeOffset? StoreRefundedAt { get; init; }
    public DateTimeOffset? ReleasedAt { get; init; }
    /// <summary>Recusa da Apple que pode ser erro nosso, ainda sem decisão (03 §3.9.9): <c>compra creditar</c> ou <c>compra liberar</c>.</summary>
    public bool InDoubt { get; init; }
    /// <summary>A 1ª conta cujo app apresentou a transação em dúvida; nula com <see cref="PresentedAt"/> = essa conta foi excluída.</summary>
    public Guid? PresentedBy { get; init; }
    /// <summary>Nulo: nenhum app a apresentou desde que isto é gravado (P-695).</summary>
    public DateTimeOffset? PresentedAt { get; init; }
    public bool PresentedByOthers { get; init; }
    /// <summary>Milésimos de %, se a loja devolveu só parte.</summary>
    public int? PartialRefund { get; init; }
    /// <summary>A conta errada da última troca (03 §3.9.9, P-662); nula com <see cref="SwappedAt"/> = essa conta foi excluída.</summary>
    public Guid? SwappedFrom { get; init; }
    public DateTimeOffset? SwappedAt { get; init; }
    /// <summary>O que a conta errada ainda deve.</summary>
    public long SwapDebt { get; init; }
}

/// <summary>O que a troca tirou da conta errada (P-662).</summary>
public sealed record AccountSwap(Guid From, long Debited, long Debt, bool Seated);

public enum RefundStatus { Ok, NotFound, WrongState, NoAccount, Seated, Spent, StoreRefunded, NothingToClear,
    // Compra em dúvida (03 §3.9.9)
    GoogleReturnsIt, TestPurchase, FinalRefusal, OtherAccount, AccountClosed, AlreadyReleased,
    // Troca de conta (P-662)
    NotManual, SwapPending }

/// <summary><c>Lowest</c>: menor valor contado desde o crédito (02 §8.6.1).</summary>
public sealed record RefundResult(RefundStatus Status, PurchaseInfo? Purchase = null, long Lowest = 0, bool WithinNoQuestions = false,
    int RecentRefunds = 0, long? Balance = null)
{
    public long DebtPaid { get; init; }
    /// <summary>O pagamento é anterior à conta indicada: backup perdido, ou recibo de outra pessoa.</summary>
    public bool PaidBeforeAccount { get; init; }
    /// <summary>Dívida da conta antes do crédito.</summary>
    public long DebtBefore { get; init; }
    /// <summary>Compras suspensas por reembolsos repetidos, na conta ou num aparelho dela (02 §8.7).</summary>
    public bool PurchasesSuspended { get; init; }
    public bool AccountBanned { get; init; }
    public AccountSwap? Swap { get; init; }
}

/// <summary>Quem fez e por quê, gravado com cada comando do PO.</summary>
public sealed record PurchaseOperator(string Name, string Reason);
