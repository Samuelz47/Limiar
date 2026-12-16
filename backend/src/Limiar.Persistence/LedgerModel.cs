using Microsoft.EntityFrameworkCore;

namespace Limiar.Persistence;

/// <summary>Modelo das tabelas e índices da M4-T2 (docs/03 §5, D-051). Chamado por <see cref="LimiarDbContext"/>.</summary>
internal static class LedgerModel
{
    public static void Configure(ModelBuilder mb)
    {
        // INV-02-LEDGER: Σ por mesa numa consulta só (regra 6, SEC-T8-08 d).
        mb.Entity<ChipLedgerEntry>().HasIndex(x => x.RefId).HasDatabaseName("ix_ledger_ref");

        mb.Entity<HouseLedgerEntry>(e =>
        {
            e.ToTable("house_ledger", t =>
            {
                t.HasCheckConstraint("house_ledger_delta_check", "delta <> 0");
                t.HasCheckConstraint("house_ledger_reason_check",
                    "reason IN ('bot_buyin','bot_rebuy','bot_cashout','crash_refund')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseSerialColumn();
            e.Property(x => x.Reason).HasMaxLength(12);
            e.Property(x => x.RefId).HasMaxLength(64);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasAlternateKey(x => x.IdempotencyKey).HasName("house_ledger_idempotency_key_key");
            e.HasIndex(x => x.RefId).HasDatabaseName("ix_house_ledger_ref");
        });

        mb.Entity<WalletOperation>(e =>
        {
            e.ToTable("wallet_operations", t =>
            {
                t.HasCheckConstraint("wallet_operations_kind_check", "kind IN ('buyin','topup','revert','cashout','crash')");
                t.HasCheckConstraint("wallet_operations_seat_check", "seat BETWEEN 0 AND 5");
                t.HasCheckConstraint("wallet_operations_amount_check", "amount >= 0");
                t.HasCheckConstraint("wallet_operations_owner_check", "(owner_type = 'user') = (user_id IS NOT NULL)");
            });
            e.HasKey(x => x.IdempotencyKey);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.Property(x => x.Kind).HasMaxLength(8);
            e.Property(x => x.OwnerType).HasMaxLength(4);
            e.Property(x => x.TableId).HasMaxLength(16);
            e.Property(x => x.Outcome).HasMaxLength(32);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            // SEC-M4L-02: o Matchmaker confere se um id de mesa novo já existe no banco (cash-out de 0 só deixa rastro aqui).
            e.HasIndex(x => x.TableId).HasDatabaseName("ix_wallet_operations_table");
        });
    }

    /// <summary>
    /// P-71 (D-051): append-only no banco, para qualquer papel. <c>chip_ledger</c>/<c>house_ledger</c>: UPDATE, DELETE e
    /// TRUNCATE lançam. <c>wallet_operations</c>: DELETE e TRUNCATE lançam; UPDATE só em <c>outcome</c>,
    /// <c>balance_after</c> e <c>updated_at</c> (o estorno grava a recusa na chave original, regra 5).
    /// </summary>
    public const string AppendOnlyUp = """
        CREATE FUNCTION limiar_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          RAISE EXCEPTION '% é append-only: % recusado', TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
        END $$;

        CREATE TRIGGER chip_ledger_append_only BEFORE UPDATE OR DELETE ON chip_ledger
          FOR EACH ROW EXECUTE FUNCTION limiar_append_only();
        CREATE TRIGGER chip_ledger_no_truncate BEFORE TRUNCATE ON chip_ledger
          FOR EACH STATEMENT EXECUTE FUNCTION limiar_append_only();
        CREATE TRIGGER house_ledger_append_only BEFORE UPDATE OR DELETE ON house_ledger
          FOR EACH ROW EXECUTE FUNCTION limiar_append_only();
        CREATE TRIGGER house_ledger_no_truncate BEFORE TRUNCATE ON house_ledger
          FOR EACH STATEMENT EXECUTE FUNCTION limiar_append_only();

        CREATE FUNCTION limiar_wallet_operations_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP = 'UPDATE'
             AND (NEW.idempotency_key, NEW.kind, NEW.owner_type, NEW.user_id, NEW.tier, NEW.table_id, NEW.seat,
                  NEW.amount, NEW.created_at)
                 IS NOT DISTINCT FROM
                 (OLD.idempotency_key, OLD.kind, OLD.owner_type, OLD.user_id, OLD.tier, OLD.table_id, OLD.seat,
                  OLD.amount, OLD.created_at)
          THEN
            RETURN NEW;
          END IF;
          RAISE EXCEPTION 'wallet_operations: só outcome/balance_after/updated_at mudam (% recusado)', TG_OP
            USING ERRCODE = 'restrict_violation';
        END $$;

        CREATE TRIGGER wallet_operations_guard BEFORE UPDATE OR DELETE ON wallet_operations
          FOR EACH ROW EXECUTE FUNCTION limiar_wallet_operations_guard();
        CREATE TRIGGER wallet_operations_no_truncate BEFORE TRUNCATE ON wallet_operations
          FOR EACH STATEMENT EXECUTE FUNCTION limiar_append_only();
        """;

    public const string AppendOnlyDown = """
        DROP TRIGGER IF EXISTS wallet_operations_no_truncate ON wallet_operations;
        DROP TRIGGER IF EXISTS wallet_operations_guard ON wallet_operations;
        DROP FUNCTION IF EXISTS limiar_wallet_operations_guard();
        DROP TRIGGER IF EXISTS house_ledger_no_truncate ON house_ledger;
        DROP TRIGGER IF EXISTS house_ledger_append_only ON house_ledger;
        DROP TRIGGER IF EXISTS chip_ledger_no_truncate ON chip_ledger;
        DROP TRIGGER IF EXISTS chip_ledger_append_only ON chip_ledger;
        DROP FUNCTION IF EXISTS limiar_append_only();
        """;
}
