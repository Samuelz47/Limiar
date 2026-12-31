namespace Limiar.Persistence;

/// <summary>
/// Moderação do social (03 §3.10.10). Quem decide é o PO, pelo psql, como <c>limiar_owner</c> (<c>docs/release/moderacao/*.sql</c>).
/// O <c>limiar_app</c> não lê nem escreve nada daqui; a api só vê o efeito em <c>users</c>.
/// </summary>
internal static class ModerationFunctions
{
    public const string Up = """
        -- O registro não se edita. Só o nick sai, na exclusão da conta, e a linha sai depois de 180 dias (limpeza diária).
        CREATE FUNCTION limiar_moderation_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          IF TG_OP = 'UPDATE' THEN
            IF NEW.nickname IS NULL AND to_jsonb(NEW) - 'nickname' = to_jsonb(OLD) - 'nickname' THEN RETURN NEW; END IF;
          ELSIF TG_OP = 'DELETE' THEN
            IF OLD.created_at < now() - interval '4320 hours' THEN RETURN OLD; END IF;
          END IF;
          RAISE EXCEPTION 'social_moderation: o registro de decisoes nao se edita nem se apaga (%)', TG_OP USING ERRCODE = 'restrict_violation';
        END $$;
        CREATE TRIGGER social_moderation_append_only BEFORE UPDATE OR DELETE ON social_moderation
          FOR EACH ROW EXECUTE FUNCTION limiar_moderation_guard();
        CREATE TRIGGER social_moderation_no_truncate BEFORE TRUNCATE ON social_moderation
          FOR EACH STATEMENT EXECUTE FUNCTION limiar_moderation_guard();

        -- Decisão em vigor: a que ninguém desfez. Denúncia aberta: a que não tem nenhuma.
        CREATE VIEW social_moderation_active AS
          SELECT m.* FROM social_moderation m
           WHERE m.action <> 'undo' AND NOT EXISTS (SELECT 1 FROM social_moderation u WHERE u.undoes = m.id);
        CREATE VIEW social_reports_open AS
          SELECT r.* FROM social_reports r
           WHERE NOT EXISTS (SELECT 1 FROM social_moderation_active m WHERE m.report_id = r.id);
        """;

    public const string Down = """
        DROP VIEW social_reports_open;
        DROP VIEW social_moderation_active;
        DROP TRIGGER social_moderation_no_truncate ON social_moderation;
        DROP TRIGGER social_moderation_append_only ON social_moderation;
        DROP FUNCTION limiar_moderation_guard();
        """;

    public static string FinalizeDeletion => SocialFunctions.FinalizeDeletion.Replace("previous_nickname = NULL, previous_nickname_until = NULL, status = 'deleted'", """
        previous_nickname = NULL, previous_nickname_until = NULL,
                           social_suspended_until = NULL, nickname_locked_until = NULL, status = 'deleted'
        """).Replace("DELETE FROM friend_codes WHERE user_id = p_user;", """
        DELETE FROM friend_codes WHERE user_id = p_user;
          UPDATE social_moderation SET nickname = NULL WHERE subject = p_user AND nickname IS NOT NULL;
        """);

    // A denúncia sai antes, e a decisão só depois dela: senão a denúncia reabriria entre dois lotes (SEC-S1-57). Pelo mesmo motivo o
    // "desfazer" só sai depois da decisão que desfez, que sem ele voltaria a valer. A decisão fica enquanto a suspensão ou a trava da
    // conta valer: o motivo tem de existir para responder ao jogador.
    public static string Purge => SocialFunctions.Purge.Replace(ReportsPurge, ReportsPurge + """

          DELETE FROM social_moderation WHERE id IN (
            SELECT m.id FROM social_moderation m LEFT JOIN users u ON u.id = m.subject
             WHERE m.created_at < now() - interval '4320 hours'
               AND NOT EXISTS (SELECT 1 FROM social_reports r WHERE r.id = m.report_id)
               AND NOT EXISTS (SELECT 1 FROM social_moderation d WHERE d.id = m.undoes)
               AND coalesce(greatest(u.social_suspended_until, u.nickname_locked_until), '-infinity') <= now()
             ORDER BY m.id LIMIT p_batch FOR UPDATE OF m SKIP LOCKED);
        """);

    private const string ReportsPurge =
        "SELECT id FROM social_reports WHERE created_at < now() - interval '4320 hours' ORDER BY created_at LIMIT p_batch FOR UPDATE SKIP LOCKED);";
}
