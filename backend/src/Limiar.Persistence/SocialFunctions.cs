namespace Limiar.Persistence;

// Mesmo SECURITY DEFINER, assinatura e ACL da migração anterior, inclusive na volta de versão.
internal static class SocialFunctions
{
    public static string FinalizeDeletion => PurchaseModel.SwapFinalize.Replace("UPDATE users SET status = 'deleted'", """
        DELETE FROM friend_codes WHERE user_id = p_user;
          DELETE FROM friendships WHERE first_user = p_user OR second_user = p_user;
          -- Ordena inclusive quando as duas contas são excluídas ao mesmo tempo.
          PERFORM 1 FROM friend_requests WHERE sender = p_user OR recipient = p_user ORDER BY id FOR UPDATE;
          DELETE FROM friend_requests WHERE sender = p_user;
          UPDATE friend_requests SET recipient = NULL, hidden = true WHERE recipient = p_user;
          PERFORM 1 FROM social_history WHERE owner = p_user OR peer = p_user ORDER BY owner, relation_id FOR UPDATE;
          DELETE FROM social_history WHERE owner = p_user OR peer = p_user;
          PERFORM 1 FROM user_blocks WHERE blocker = p_user OR blocked = p_user ORDER BY id FOR UPDATE;
          DELETE FROM user_blocks WHERE blocker = p_user OR blocked = p_user;

          -- Duas exclusões simultâneas podem ter denúncias em ambos os sentidos.
          PERFORM 1 FROM social_reports WHERE reporter = p_user OR subject = p_user ORDER BY id FOR UPDATE;
          UPDATE social_reports SET reporter = NULL WHERE reporter = p_user;
          UPDATE social_reports SET nickname = NULL, previous_nickname = NULL WHERE subject = p_user;

          UPDATE users SET nickname = NULL, nickname_next_change_at = NULL, rules_accepted_at = NULL,
                           previous_nickname = NULL, previous_nickname_until = NULL, status = 'deleted'
        """);

    public static string Purge => PurchaseModel.PurchasePurgePersonal.Replace("GET DIAGNOSTICS marks = ROW_COUNT;", """
        GET DIAGNOSTICS marks = ROW_COUNT;

          UPDATE users SET previous_nickname = NULL, previous_nickname_until = NULL WHERE id IN (
            SELECT id FROM users WHERE previous_nickname_until <= now() LIMIT p_batch FOR NO KEY UPDATE SKIP LOCKED);
          DELETE FROM social_history WHERE (owner, relation_id) IN (
            SELECT owner, relation_id FROM social_history WHERE expires_at <= now() ORDER BY expires_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM friend_requests WHERE id IN (
            SELECT id FROM friend_requests WHERE expires_at <= now() ORDER BY expires_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM social_reports WHERE id IN (
            SELECT id FROM social_reports WHERE created_at < now() - interval '4320 hours' ORDER BY created_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
        """);
}
