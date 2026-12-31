namespace Limiar.Persistence;

/// <summary>Exclusão e limpeza da sala, dos convites e do push (03 §3.11.4), nas mesmas funções do <c>limiar_owner</c>.</summary>
internal static class RoomFunctions
{
    // Ordem fixa nas tabelas com duas contas: duas exclusões simultâneas podem disputar as mesmas linhas.
    public static string FinalizeDeletion => ModerationFunctions.FinalizeDeletion.Replace("DELETE FROM friend_codes WHERE user_id = p_user;", """
        DELETE FROM friend_codes WHERE user_id = p_user;
          PERFORM 1 FROM room_encounters WHERE owner = p_user OR peer = p_user ORDER BY owner, member_id FOR UPDATE;
          DELETE FROM room_encounters WHERE owner = p_user OR peer = p_user;
          PERFORM 1 FROM room_invites WHERE host = p_user OR guest = p_user ORDER BY id FOR UPDATE;
          DELETE FROM room_invites WHERE host = p_user OR guest = p_user;
          PERFORM 1 FROM social_mutes WHERE owner = p_user OR peer = p_user ORDER BY owner, peer FOR UPDATE;
          DELETE FROM social_mutes WHERE owner = p_user OR peer = p_user;
          DELETE FROM room_quotas WHERE user_id = p_user;
          DELETE FROM push_preferences WHERE user_id = p_user;
          DELETE FROM push_devices WHERE user_id = p_user;
        """);

    // O convite fica 24 h porque os limites por par e por hora saem dele.
    public static string Purge => ModerationFunctions.Purge.Replace("DELETE FROM friend_requests WHERE id IN (", """
        DELETE FROM room_encounters WHERE (owner, member_id) IN (
            SELECT owner, member_id FROM room_encounters WHERE expires_at <= now() ORDER BY expires_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM room_invites WHERE id IN (
            SELECT id FROM room_invites WHERE created_at < now() - interval '24 hours' ORDER BY created_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM room_quotas WHERE user_id IN (
            SELECT user_id FROM room_quotas WHERE since < now() - interval '24 hours' ORDER BY since LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM push_devices WHERE id IN (
            SELECT id FROM push_devices WHERE last_used_at < now() - interval '1440 hours' ORDER BY last_used_at LIMIT p_batch FOR UPDATE SKIP LOCKED);
          DELETE FROM friend_requests WHERE id IN (
        """);
}
