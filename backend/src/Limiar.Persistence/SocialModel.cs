using Microsoft.EntityFrameworkCore;

namespace Limiar.Persistence;

internal static class SocialModel
{
    // Tipos internos: a projeção de cada lista é explícita no PgSocialStore.
    private sealed record FriendCode(Guid UserId, string Code, Guid Address);
    private sealed record FriendRequest(Guid Id, Guid Sender, Guid? Recipient, Guid Address, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, bool Hidden, bool Rotated);
    private sealed record Friendship(Guid Id, Guid FirstUser, Guid SecondUser, DateTimeOffset CreatedAt);
    private sealed record SocialHistory(Guid Owner, Guid Peer, Guid RelationId, bool Request, bool Refused, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
    private sealed record UserBlock(Guid Id, Guid Blocker, Guid Blocked, DateTimeOffset CreatedAt);
    private sealed record SocialReport(Guid Id, Guid? Reporter, Guid? Subject, string? Nickname, string? PreviousNickname, string Reason, DateTimeOffset CreatedAt);

    private sealed record SocialModeration(long Id, Guid ReportId, Guid? Subject, string Action, long? Undoes, int? Days,
        DateTimeOffset? Until, string? Nickname, string Operator, string Reason, DateTimeOffset CreatedAt);

    public static void Configure(ModelBuilder mb)
    {
        // Sem FK para a denúncia: ela sai aos 180 dias e a decisão pode durar mais (suspensão sem prazo).
        mb.Entity<SocialModeration>(e =>
        {
            e.ToTable("social_moderation", t =>
            {
                t.HasCheckConstraint("ck_moderation_action", "action IN ('no_action','erase_nickname','suspend_social','undo')");
                t.HasCheckConstraint("ck_moderation_undo", "(action = 'undo') = (undoes IS NOT NULL)");
                t.HasCheckConstraint("ck_moderation_until", "(action IN ('erase_nickname','suspend_social')) = (until IS NOT NULL)");
            });
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Nickname).HasMaxLength(16);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Subject).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.Undoes).IsUnique().HasDatabaseName("ux_moderation_undoes");
            e.HasIndex(x => x.ReportId).HasDatabaseName("ix_moderation_report");
            e.HasIndex(x => x.Subject).HasDatabaseName("ix_moderation_subject");
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_moderation_created");
        });
        mb.Entity<FriendCode>(e =>
        {
            e.ToTable("friend_codes", t => t.HasCheckConstraint("ck_friend_code", "code COLLATE \"C\" ~ '^[0-9A-HJKMNP-TV-Z]{10}$'"));
            e.HasKey(x => x.UserId);
            e.Property(x => x.UserId).ValueGeneratedNever();
            e.HasOne<User>().WithOne().HasForeignKey<FriendCode>(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.Property(x => x.Address).HasDefaultValueSql("gen_random_uuid()");
            e.HasIndex(x => x.Address).IsUnique().HasDatabaseName("ux_friend_codes_address");
            e.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_friend_codes_code");
        });
        mb.Entity<FriendRequest>(e =>
        {
            e.ToTable("friend_requests", t =>
            {
                t.HasCheckConstraint("ck_request_pair", "sender <> recipient");
                t.HasCheckConstraint("ck_request_receipt", "recipient IS NOT NULL OR hidden");
                t.HasCheckConstraint("ck_request_rotated", "hidden OR NOT rotated");
                t.HasCheckConstraint("ck_request_expiry", "expires_at > created_at");
            });
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Sender).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Recipient).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.Sender, x.Address }).IsUnique().HasDatabaseName("ux_requests_address");
            e.HasIndex(x => new { x.Sender, x.Recipient }).IsUnique().HasDatabaseName("ux_requests_pair");
            e.HasIndex(x => new { x.Recipient, x.Hidden }).HasDatabaseName("ix_requests_recipient");
            e.HasIndex(x => x.ExpiresAt).HasDatabaseName("ix_requests_expiry");
        });
        mb.Entity<Friendship>(e =>
        {
            e.ToTable("friendships", t => t.HasCheckConstraint("ck_friendship_pair", "first_user < second_user"));
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.FirstUser).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SecondUser).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.FirstUser, x.SecondUser }).IsUnique().HasDatabaseName("ux_friendships_pair");
            e.HasIndex(x => x.SecondUser).HasDatabaseName("ix_friendships_second");
        });
        mb.Entity<SocialHistory>(e =>
        {
            e.ToTable("social_history", t => t.HasCheckConstraint("ck_history_pair", "owner <> peer"));
            e.HasKey(x => new { x.Owner, x.RelationId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Owner).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Peer).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.Peer).HasDatabaseName("ix_history_peer");
            e.HasIndex(x => x.ExpiresAt).HasDatabaseName("ix_history_expiry");
            e.HasIndex(x => new { x.Owner, x.Peer }).HasFilter("refused").HasDatabaseName("ix_history_refused");
        });
        mb.Entity<UserBlock>(e =>
        {
            e.ToTable("user_blocks", t => t.HasCheckConstraint("ck_block_pair", "blocker <> blocked"));
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Blocker).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Blocked).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.Blocker, x.Blocked }).IsUnique().HasDatabaseName("ux_blocks_pair");
            e.HasIndex(x => x.Blocked).HasDatabaseName("ix_blocks_blocked");
        });
        mb.Entity<SocialReport>(e =>
        {
            e.ToTable("social_reports", t =>
            {
                t.HasCheckConstraint("ck_report_pair", "reporter <> subject");
                t.HasCheckConstraint("ck_report_reason", "reason IN ('offensive_name','harassment','other')");
                t.HasCheckConstraint("ck_report_anonymous", "subject IS NOT NULL OR nickname IS NULL AND previous_nickname IS NULL");
            });
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.Property(x => x.Nickname).HasMaxLength(20);
            e.Property(x => x.PreviousNickname).HasMaxLength(16);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Reporter).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Subject).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.Reporter, x.Subject, x.CreatedAt }).HasDatabaseName("ix_reports_pair");
            e.HasIndex(x => x.Subject).HasDatabaseName("ix_reports_subject");
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_reports_created");
        });
    }
}
