namespace Limiar.Persistence;

// Entidades espelham 1:1 o DDL de docs/03 §5. Sem lógica: o LedgerService vem na M4-T2.

public enum LedgerReason
{
    SignupGrant, DailyLogin, AdReward, TableBuyin, TableCashout, ShopPurchase, CrashRefund, AdminAdjust
}

public enum RewardKind { Login, Ad }

public enum CosmeticType { TableTheme, CardBack, Avatar }

public enum RoomTier { Rookie, Mid, High }

public sealed class User
{
    public Guid Id { get; set; }
    public string DisplayName { get; set; } = "";
    public byte[] DeviceHash { get; set; } = [];
    public string Status { get; set; } = "active";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    /// <summary>SHA-256(IP de cadastro ‖ pepper); IPv6 = o /64 (03 §3.7, D-050). Conta o limite de guests por IP.</summary>
    public byte[]? SignupIpHash { get; set; }
    /// <summary>SHA-256(rede /24 ou /64 ‖ pepper), para o job de multi-conta de 04 A5.</summary>
    public byte[]? SignupNetHash { get; set; }
}

public sealed class AuthIdentity
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public string Provider { get; set; } = "";
    public string ProviderSubject { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class RefreshToken
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public byte[] TokenHash { get; set; } = [];
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    /// <summary>Id do refresh emitido na rotação que revogou este (D-053, janela de tolerância do reuso).</summary>
    public long? ReplacedBy { get; set; }
    /// <summary>
    /// Por que foi revogado (D-053): <c>rotated</c> (apresentado e trocado), <c>replaced</c> (sucessor nunca usado, trocado
    /// pela repetição da rotação do predecessor), <c>reuse</c> (família derrubada por reuso) ou <c>banned</c>.
    /// </summary>
    public string? RevokedReason { get; set; }
}

public sealed class Wallet
{
    public Guid UserId { get; set; }
    public long Balance { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ChipLedgerEntry
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public long Delta { get; set; }
    public long BalanceAfter { get; set; }
    public LedgerReason Reason { get; set; }
    public string? RefId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class HouseAccount
{
    public RoomTier Tier { get; set; }
    public long Balance { get; set; }
}

public sealed class TableEscrow
{
    public string TableId { get; set; } = "";
    public short Seat { get; set; }
    public string OwnerType { get; set; } = "";
    public Guid? UserId { get; set; }
    public RoomTier Tier { get; set; }
    public long Stack { get; set; }
    public long HandNumber { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Cosmetic
{
    public short Id { get; set; }
    public string Sku { get; set; } = "";
    public CosmeticType Type { get; set; }
    public string Name { get; set; } = "";
    public string Rarity { get; set; } = "";
    public long Price { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class UserCosmetic
{
    public Guid UserId { get; set; }
    public short CosmeticId { get; set; }
    public DateTimeOffset AcquiredAt { get; set; }
}

public sealed class UserEquipped
{
    public Guid UserId { get; set; }
    public short TableThemeId { get; set; }
    public short CardBackId { get; set; }
    public short AvatarId { get; set; }
}

public sealed class DailyRewardLog
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public DateOnly RewardDate { get; set; }
    public RewardKind Kind { get; set; }
    public short Slot { get; set; }
    public long Amount { get; set; }
    public short? StreakDay { get; set; }
    public string? AdTransactionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AdSession
{
    public string Nonce { get; set; } = "";
    public Guid UserId { get; set; }
    public short Slot { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

public sealed class HandHistory
{
    public Guid HandId { get; set; }
    public string TableId { get; set; } = "";
    public RoomTier Tier { get; set; }
    public long HandNumber { get; set; }
    public short LimitValue { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    /// <summary>JSON bruto (jsonb). Só servidor.</summary>
    public string Summary { get; set; } = "{}";
}

public sealed class SecurityFlag
{
    public long Id { get; set; }
    public Guid? UserId { get; set; }
    public string Kind { get; set; } = "";
    /// <summary>JSON bruto (jsonb).</summary>
    public string Details { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}
