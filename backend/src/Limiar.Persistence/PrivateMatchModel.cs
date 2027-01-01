using Microsoft.EntityFrameworkCore;

namespace Limiar.Persistence;

// Registro da partida privada (03 §3.12.8), guardado por 180 dias. Nada aqui tem nick, aparelho ou rede.

/// <summary>Quem jogou uma partida, com qual anfitrião e por qual caminho entrou na sala.</summary>
public sealed class PrivateTableEntry
{
    public string TableId { get; set; } = "";
    public Guid UserId { get; set; }
    public Guid HostUserId { get; set; }
    public string EntryVia { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Fichas que passaram entre duas contas num dia UTC.</summary>
public sealed class PrivatePairDaily
{
    public DateOnly DayUtc { get; set; }
    public Guid UserLow { get; set; }
    public Guid UserHigh { get; set; }
    public int Hands { get; set; }
    public long FlowLowToHigh { get; set; }
    public long FlowHighToLow { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Resultado de uma conta contra a banca num dia UTC.</summary>
public sealed class PrivateBotDaily
{
    public DateOnly DayUtc { get; set; }
    public Guid UserId { get; set; }
    public int Hands { get; set; }
    public long NetVsBots { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal static class PrivateMatchModel
{
    public static void Configure(ModelBuilder mb)
    {
        mb.Entity<HandHistory>(e =>
        {
            e.Property<bool>("IsPrivate").HasDefaultValue(false);
            e.HasIndex(x => x.EndedAt, "ix_hand_history_private").HasFilter("is_private");
        });
        // As saídas das últimas 24 h de uma conta (limite de perda, §3.12.3). Mantém o índice sem filtro da FK.
        mb.Entity<WalletOperation>(e =>
        {
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => new { x.UserId, x.CreatedAt })
                .HasFilter("kind IN ('cashout','crash')").HasDatabaseName("ix_wallet_operations_exits");
        });

        mb.Entity<PrivateTableEntry>(e =>
        {
            e.ToTable("private_table_entries", t => t.HasCheckConstraint("ck_private_entry_via", "entry_via IN ('host','link','invite')"));
            e.HasKey(x => new { x.TableId, x.UserId });
            e.Property(x => x.TableId).HasMaxLength(16);
            e.Property(x => x.EntryVia).HasMaxLength(6);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.HostUserId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_private_entries_time");
            e.HasIndex(x => new { x.UserId, x.CreatedAt }).HasDatabaseName("ix_private_entries_user");
            e.HasIndex(x => x.HostUserId).HasDatabaseName("ix_private_entries_host");
        });
        mb.Entity<PrivatePairDaily>(e =>
        {
            e.ToTable("private_pair_daily", t =>
            {
                t.HasCheckConstraint("ck_private_pair_order", "user_low < user_high");
                t.HasCheckConstraint("ck_private_pair_hands", "hands > 0");
                t.HasCheckConstraint("ck_private_pair_flow", "flow_low_to_high >= 0 AND flow_high_to_low >= 0");
            });
            e.HasKey(x => new { x.DayUtc, x.UserLow, x.UserHigh });
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserLow).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserHigh).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.UserLow).HasDatabaseName("ix_private_pair_low");
            e.HasIndex(x => x.UserHigh).HasDatabaseName("ix_private_pair_high");
        });
        mb.Entity<PrivateBotDaily>(e =>
        {
            e.ToTable("private_bot_daily", t => t.HasCheckConstraint("ck_private_bot_hands", "hands > 0"));
            e.HasKey(x => new { x.DayUtc, x.UserId });
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.UserId).HasDatabaseName("ix_private_bot_user");
        });
    }

    /// <summary>
    /// 180 dias em horas, para não depender do fuso da sessão. A exclusão da conta não apaga estas linhas: ficam até o prazo, só com o
    /// id aleatório, como no ledger.
    /// </summary>
    public static string Purge => ModerationFunctions.DeadlinesPurge.Replace("DELETE FROM friend_requests WHERE id IN (", """
        DELETE FROM private_table_entries WHERE (table_id, user_id) IN (
            SELECT table_id, user_id FROM private_table_entries WHERE created_at < now() - interval '4320 hours'
             ORDER BY created_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM private_pair_daily WHERE (day_utc, user_low, user_high) IN (
            SELECT day_utc, user_low, user_high FROM private_pair_daily WHERE day_utc <= (now() AT TIME ZONE 'UTC')::date - 180
             ORDER BY day_utc LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM private_bot_daily WHERE (day_utc, user_id) IN (
            SELECT day_utc, user_id FROM private_bot_daily WHERE day_utc <= (now() AT TIME ZONE 'UTC')::date - 180
             ORDER BY day_utc LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM friend_requests WHERE id IN (
        """);

    /// <summary>Ainda há linha vencida em alguma das três tabelas: a limpeza repete o lote.</summary>
    public const string MoreToPurge = """
        EXISTS (SELECT FROM private_table_entries WHERE created_at < now() - interval '4320 hours')
                    OR EXISTS (SELECT FROM private_pair_daily WHERE day_utc <= (now() AT TIME ZONE 'UTC')::date - 180)
                    OR EXISTS (SELECT FROM private_bot_daily WHERE day_utc <= (now() AT TIME ZONE 'UTC')::date - 180)
        """;
}
