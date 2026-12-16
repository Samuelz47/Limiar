namespace Limiar.Persistence;

// Tabelas da M4-T2 (docs/03 §5, D-049). Espelham o DDL 1:1, sem lógica: a lógica fica no LedgerService.

/// <summary>Lançamento da banca dos bots (<c>house_ledger</c>, 02 §6). Append-only, como o <c>chip_ledger</c>.</summary>
public sealed class HouseLedgerEntry
{
    public long Id { get; set; }
    public RoomTier Tier { get; set; }
    public long Delta { get; set; }
    public long BalanceAfter { get; set; }
    /// <summary><c>bot_buyin</c> | <c>bot_rebuy</c> | <c>bot_cashout</c> | <c>crash_refund</c> (CHECK no banco).</summary>
    public string Reason { get; set; } = "";
    public string RefId { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Conteúdo, conta e desfecho de uma chave de carteira/banca (<c>wallet_operations</c>, 03 §5 regra 5). Só
/// <c>outcome</c>, <c>balance_after</c> e <c>updated_at</c> mudam (estorno), e nunca há DELETE (trigger).
/// </summary>
public sealed class WalletOperation
{
    public string IdempotencyKey { get; set; } = "";
    /// <summary><c>buyin</c> | <c>topup</c> | <c>revert</c> | <c>cashout</c> | <c>crash</c>.</summary>
    public string Kind { get; set; } = "";
    public string OwnerType { get; set; } = "";
    public Guid? UserId { get; set; }
    public RoomTier Tier { get; set; }
    public string TableId { get; set; } = "";
    public short Seat { get; set; }
    public long Amount { get; set; }
    public long BalanceAfter { get; set; }
    /// <summary><c>null</c> = aplicada; código = recusa gravada pelo estorno.</summary>
    public string? Outcome { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
