using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Limiar.Persistence;

/// <summary>Modelo de docs/03 §5. Nomes snake_case, FKs sem cascade (o DDL não declara ON DELETE).</summary>
public sealed class LimiarDbContext(DbContextOptions<LimiarDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<AuthIdentity> AuthIdentities => Set<AuthIdentity>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<SignupMark> SignupMarks => Set<SignupMark>();
    public DbSet<Wallet> Wallets => Set<Wallet>();
    public DbSet<ChipLedgerEntry> ChipLedger => Set<ChipLedgerEntry>();
    public DbSet<HouseAccount> HouseAccounts => Set<HouseAccount>();
    public DbSet<TableEscrow> TableEscrow => Set<TableEscrow>();
    public DbSet<Cosmetic> Cosmetics => Set<Cosmetic>();
    public DbSet<UserCosmetic> UserCosmetics => Set<UserCosmetic>();
    public DbSet<UserEquipped> UserEquipped => Set<UserEquipped>();
    public DbSet<DailyRewardLog> DailyRewardsLog => Set<DailyRewardLog>();
    public DbSet<AdSession> AdSessions => Set<AdSession>();
    public DbSet<HandHistory> HandHistory => Set<HandHistory>();
    public DbSet<SecurityFlag> SecurityFlags => Set<SecurityFlag>();
    public DbSet<HouseLedgerEntry> HouseLedger => Set<HouseLedgerEntry>();
    public DbSet<WalletOperation> WalletOperations => Set<WalletOperation>();

    /// <summary>Mapeia os enums do PostgreSQL no data source (necessário para ler/gravar os tipos de §5).</summary>
    public static NpgsqlDataSource CreateDataSource(string connectionString)
    {
        var b = new NpgsqlDataSourceBuilder(connectionString);
        b.MapEnum<LedgerReason>("ledger_reason");
        b.MapEnum<RewardKind>("reward_kind");
        b.MapEnum<CosmeticType>("cosmetic_type");
        b.MapEnum<RoomTier>("room_tier");
        return b.Build();
    }

    public static DbContextOptions<LimiarDbContext> BuildOptions(NpgsqlDataSource dataSource) =>
        new DbContextOptionsBuilder<LimiarDbContext>()
            .UseNpgsql(dataSource, o => o
                .MapEnum<LedgerReason>("ledger_reason")
                .MapEnum<RewardKind>("reward_kind")
                .MapEnum<CosmeticType>("cosmetic_type")
                .MapEnum<RoomTier>("room_tier"))
            .Options;

    protected override void OnModelCreating(ModelBuilder mb)
    {
        // Nome e rótulos vêm do enum C# em snake_case (SignupGrant -> signup_grant): iguais aos de 03 §5, na mesma ordem.
        mb.HasPostgresEnum<LedgerReason>();
        mb.HasPostgresEnum<RewardKind>();
        mb.HasPostgresEnum<CosmeticType>();
        mb.HasPostgresEnum<RoomTier>();

        mb.Entity<User>(e =>
        {
            e.ToTable("users", t =>
            {
                t.HasCheckConstraint("ck_users_status", "status IN ('active','banned','deleting','deleted')");
                t.HasCheckConstraint("ck_users_deleted", "(status = 'deleted') = (deleted_at IS NOT NULL)");
                t.HasCheckConstraint("ck_users_device", "device_hash IS NOT NULL OR status = 'deleted'");
                t.HasCheckConstraint("ck_users_deletion_source", "deletion_source IN ('app','web')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.Property(x => x.DisplayName).HasMaxLength(20);
            e.Property(x => x.Nickname).HasMaxLength(16);
            e.Property(x => x.PreviousNickname).HasMaxLength(16);
            e.HasIndex(x => x.PreviousNicknameUntil).HasFilter("previous_nickname_until IS NOT NULL").HasDatabaseName("ix_users_previous_nickname");
            e.Property(x => x.DeviceHash).HasColumnType("bytea");
            e.Property(x => x.Status).HasMaxLength(12).HasDefaultValue("active");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.LastSeenAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.DeviceHash).HasDatabaseName("ix_users_device");
            e.Property(x => x.SignupIpHash).HasColumnType("bytea");
            e.Property(x => x.SignupNetHash).HasColumnType("bytea");
            e.HasIndex(x => new { x.SignupIpHash, x.CreatedAt }).HasFilter("signup_ip_hash IS NOT NULL").HasDatabaseName("ix_users_signup_ip");
            e.Property(x => x.DeletionSource).HasMaxLength(4);
            e.HasIndex(x => new { x.Status, x.DeletionScheduledAt }).HasFilter("status <> 'active' OR deletion_scheduled_at IS NOT NULL")
                .HasDatabaseName("ix_users_deletion");
        });

        mb.Entity<AuthIdentity>(e =>
        {
            e.ToTable("auth_identities");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.Provider).HasMaxLength(10);
            e.Property(x => x.ProviderSubject).HasMaxLength(255);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasAlternateKey(x => new { x.Provider, x.ProviderSubject }).HasName("auth_identities_provider_provider_subject_key");
            e.HasIndex(x => new { x.UserId, x.Provider }).IsUnique().HasDatabaseName("ux_auth_identities_user_provider");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens", t =>
            {
                t.HasCheckConstraint("refresh_tokens_revoked_reason_check",
                    "revoked_reason IS NULL OR revoked_reason IN ('rotated','replaced','reuse','banned','ended')");
                t.HasCheckConstraint("refresh_tokens_revoked_check", "(revoked_reason IS NULL) = (revoked_at IS NULL)");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.TokenHash).HasColumnType("bytea");
            e.Property(x => x.RevokedReason).HasMaxLength(8);
            e.Property(x => x.DeviceHash).HasColumnType("bytea");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasAlternateKey(x => x.TokenHash).HasName("refresh_tokens_token_hash_key");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<RefreshToken>().WithMany().HasForeignKey(x => x.ReplacedBy).OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("refresh_tokens_replaced_by_fkey");
            e.HasIndex(x => x.ReplacedBy).HasDatabaseName("ix_refresh_tokens_replaced_by");
        });

        mb.Entity<SignupMark>(e =>
        {
            e.ToTable("signup_marks", t => t.HasCheckConstraint("signup_marks_subject_hash_check", "octet_length(subject_hash) = 32"));
            e.HasKey(x => x.SubjectHash);
            e.Property(x => x.SubjectHash).HasColumnType("bytea");
            e.Property(x => x.Blocked).HasDefaultValue(false);
        });

        mb.Entity<Wallet>(e =>
        {
            e.ToTable("wallets", t => t.HasCheckConstraint("wallets_balance_check", "balance >= 0"));
            e.HasKey(x => x.UserId);
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithOne().HasForeignKey<Wallet>(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<ChipLedgerEntry>(e =>
        {
            e.ToTable("chip_ledger", t =>

            {
                t.HasCheckConstraint("chip_ledger_delta_check", "delta <> 0");
                t.HasCheckConstraint("chip_ledger_balance_after_check", "balance_after >= 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.RefId).HasMaxLength(64);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasAlternateKey(x => x.IdempotencyKey).HasName("chip_ledger_idempotency_key_key");
            e.HasIndex(x => new { x.UserId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_ledger_user_time");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<HouseAccount>(e =>
        {
            e.ToTable("house_accounts");
            e.HasKey(x => x.Tier);
            e.Property(x => x.Balance).HasDefaultValue(0L);
        });

        mb.Entity<TableEscrow>(e =>
        {
            e.ToTable("table_escrow", t =>
            {
                t.HasCheckConstraint("table_escrow_seat_check", "seat BETWEEN 0 AND 5");
                t.HasCheckConstraint("table_escrow_stack_check", "stack >= 0");
                t.HasCheckConstraint("table_escrow_owner_check", "(owner_type = 'user') = (user_id IS NOT NULL)");
            });
            e.HasKey(x => new { x.TableId, x.Seat });
            e.Property(x => x.TableId).HasMaxLength(16);
            e.Property(x => x.OwnerType).HasMaxLength(4);
            e.Property(x => x.HandNumber).HasDefaultValue(0L);
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.UserId).IsUnique().HasFilter("user_id IS NOT NULL").HasDatabaseName("ux_escrow_user");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<Cosmetic>(e =>
        {
            e.ToTable("cosmetics", t => t.HasCheckConstraint("cosmetics_price_check", "price >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.Sku).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.Rarity).HasMaxLength(10);
            // sentinela true: Active = false é gravado explicitamente; true deixa o DEFAULT do banco agir.
            e.Property(x => x.Active).HasDefaultValue(true).HasSentinel(true);
            e.HasAlternateKey(x => x.Sku).HasName("cosmetics_sku_key");
        });

        mb.Entity<UserCosmetic>(e =>
        {
            e.ToTable("user_cosmetics");
            e.HasKey(x => new { x.UserId, x.CosmeticId });
            e.Property(x => x.AcquiredAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<Cosmetic>().WithMany().HasForeignKey(x => x.CosmeticId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<UserEquipped>(e =>
        {
            e.ToTable("user_equipped");
            e.HasKey(x => x.UserId);
            e.HasOne<User>().WithOne().HasForeignKey<UserEquipped>(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<Cosmetic>().WithMany().HasForeignKey(x => x.TableThemeId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<Cosmetic>().WithMany().HasForeignKey(x => x.CardBackId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<Cosmetic>().WithMany().HasForeignKey(x => x.AvatarId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<DailyRewardLog>(e =>
        {
            e.ToTable("daily_rewards_log", t =>
            {
                t.HasCheckConstraint("daily_rewards_log_slot_check", "slot BETWEEN 1 AND 3");
                t.HasCheckConstraint("daily_rewards_log_check", "kind = 'ad' OR slot = 1");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.RewardDate).HasColumnType("date");
            e.Property(x => x.AdTransactionId).HasMaxLength(128);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasAlternateKey(x => new { x.UserId, x.RewardDate, x.Kind, x.Slot })
                .HasName("daily_rewards_log_user_id_reward_date_kind_slot_key");
            // Coluna anulável: o EF não aceita chave alternativa anulável; o índice único tem a mesma semântica (NULLs não colidem).
            e.HasIndex(x => x.AdTransactionId).IsUnique().HasDatabaseName("daily_rewards_log_ad_transaction_id_key");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<AdSession>(e =>
        {
            e.ToTable("ad_sessions");
            e.HasKey(x => x.Nonce);
            e.Property(x => x.Nonce).HasMaxLength(32);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        mb.Entity<HandHistory>(e =>
        {
            e.ToTable("hand_history");
            e.HasKey(x => x.HandId);
            e.Property(x => x.TableId).HasMaxLength(16);
            e.Property(x => x.Summary).HasColumnType("jsonb");
            e.HasIndex(x => x.EndedAt).HasDatabaseName("ix_hand_history_time");
        });

        mb.Entity<SecurityFlag>(e =>
        {
            e.ToTable("security_flags");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.Details).HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        LedgerModel.Configure(mb); // M4-T2 (D-051)

        SocialModel.Configure(mb);
        PrivateMatchModel.Configure(mb);
        ApplySnakeCaseAndPostgresNames(mb);
    }

    // Colunas em snake_case; PK/FK com os nomes padrão do PostgreSQL ({tabela}_pkey, {tabela}_{coluna}_fkey).
    private static void ApplySnakeCaseAndPostgresNames(ModelBuilder mb)
    {
        foreach (var et in mb.Model.GetEntityTypes())
        {
            var table = et.GetTableName()!;
            foreach (var p in et.GetProperties())
                p.SetColumnName(ToSnake(p.Name));
            et.FindPrimaryKey()!.SetName($"{table}_pkey");
            foreach (var fk in et.GetForeignKeys())
                fk.SetConstraintName($"{table}_{string.Join('_', fk.Properties.Select(p => ToSnake(p.Name)))}_fkey");
        }
    }

    private static string ToSnake(string name)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(name[i]));
        }
        return sb.ToString();
    }
}
