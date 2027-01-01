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

    // Sala de espera, convite e push (03 §3.11.4).
    private sealed record RoomEncounter(Guid Owner, Guid MemberId, Guid Peer, bool Entered, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
    private sealed record RoomInvite(Guid Id, Guid RoomId, Guid Host, Guid? Guest, bool Delivered, string? Outcome,
        DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ClosedAt);
    private sealed record RoomQuota(Guid UserId, DateTimeOffset Since, int Rooms, int Links);
    private sealed record SocialMute(Guid Owner, Guid Peer);
    private sealed record PushPreference(Guid UserId, bool InvitesEnabled, bool ShowNickname);
    private sealed record PushDevice(Guid Id, Guid UserId, string Platform, string Environment, string Token, byte[] TokenHash,
        byte[] DeviceHash, DateTimeOffset LastUsedAt);

    private static void ConfigureRooms(ModelBuilder mb)
    {
        mb.Entity<RoomEncounter>(e =>
        {
            e.ToTable("room_encounters", t => t.HasCheckConstraint("ck_encounter_pair", "owner <> peer"));
            e.HasKey(x => new { x.Owner, x.MemberId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Owner).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Peer).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.Owner, x.CreatedAt }).HasDatabaseName("ix_encounters_owner");
            e.HasIndex(x => x.Peer).HasDatabaseName("ix_encounters_peer");
            e.HasIndex(x => x.ExpiresAt).HasDatabaseName("ix_encounters_expiry");
        });
        // Uma linha por tentativa: é daqui que saem os limites, então reiniciar a api não os zera (SEC-S1-49).
        mb.Entity<RoomInvite>(e =>
        {
            e.ToTable("room_invites", t =>
            {
                t.HasCheckConstraint("ck_invite_pair", "host <> guest");
                t.HasCheckConstraint("ck_invite_delivered", "guest IS NOT NULL OR NOT delivered");
                t.HasCheckConstraint("ck_invite_outcome", "outcome IN ('accepted','declined','canceled')");
                t.HasCheckConstraint("ck_invite_closed", "(outcome IS NULL) = (closed_at IS NULL)");
            });
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Host).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Guest).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.Host, x.CreatedAt }).HasDatabaseName("ix_invites_host");
            e.HasIndex(x => new { x.Guest, x.ExpiresAt }).HasDatabaseName("ix_invites_guest");
            e.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_invites_created");
        });
        // Salas e links do dia de cada anfitrião, numa linha só (SEC-S1-85).
        mb.Entity<RoomQuota>(e =>
        {
            e.ToTable("room_quotas", t => t.HasCheckConstraint("ck_room_quota", "rooms >= 0 AND links >= 0"));
            e.HasKey(x => x.UserId);
            e.Property(x => x.UserId).ValueGeneratedNever();
            e.HasOne<User>().WithOne().HasForeignKey<RoomQuota>(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.Since).HasDatabaseName("ix_room_quotas_since");
        });
        mb.Entity<SocialMute>(e =>
        {
            e.ToTable("social_mutes", t => t.HasCheckConstraint("ck_mute_pair", "owner <> peer"));
            e.HasKey(x => new { x.Owner, x.Peer });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Owner).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.Peer).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.Peer).HasDatabaseName("ix_mutes_peer");
        });
        mb.Entity<PushPreference>(e =>
        {
            e.ToTable("push_preferences");
            e.HasKey(x => x.UserId);
            e.Property(x => x.UserId).ValueGeneratedNever();
            e.HasOne<User>().WithOne().HasForeignKey<PushPreference>(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });
        mb.Entity<PushDevice>(e =>
        {
            e.ToTable("push_devices", t =>
            {
                t.HasCheckConstraint("ck_push_platform", "platform IN ('android','ios')");
                t.HasCheckConstraint("ck_push_environment", "environment = 'production' OR environment = 'sandbox' AND platform = 'ios'");
                t.HasCheckConstraint("ck_push_token", "octet_length(token) BETWEEN 1 AND 4096 AND octet_length(token_hash) = 32");
            });
            e.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
            // Um dono por vez. Pelo hash: um token do Android pode não caber num índice.
            e.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("ux_push_token");
            e.HasIndex(x => x.UserId).HasDatabaseName("ix_push_user");
            e.HasIndex(x => x.LastUsedAt).HasDatabaseName("ix_push_last_used");
        });
    }

    public static void Configure(ModelBuilder mb)
    {
        ConfigureRooms(mb);
        // Sem FK para a denúncia: ela sai no máximo aos 180 dias e a decisão pode durar mais (suspensão sem prazo).
        mb.Entity<SocialModeration>(e =>
        {
            e.ToTable("social_moderation", t =>
            {
                t.HasCheckConstraint("ck_moderation_action", "action IN ('no_action','erase_nickname','suspend_social','undo')");
                t.HasCheckConstraint("ck_moderation_undo", "(action = 'undo') = (undoes IS NOT NULL)");
                t.HasCheckConstraint("ck_moderation_until", "(action <> 'suspend_social' OR until IS NOT NULL) AND (until IS NULL OR action IN ('erase_nickname','suspend_social'))");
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
