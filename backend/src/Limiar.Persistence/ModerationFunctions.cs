namespace Limiar.Persistence;

/// <summary>
/// Moderação do social (03 §3.10.10). Quem decide é o PO, pelo psql, como <c>limiar_owner</c> (<c>docs/release/moderacao/*.sql</c>).
/// A api lê o efeito em <c>users</c> e consulta a recusa de um nick por uma função booleana.
/// </summary>
internal static class ModerationFunctions
{
    // O registro não se edita. Só o nick sai, na exclusão da conta, e a linha sai depois do prazo (limpeza diária).
    private static string Guard(string create, int hours) => $"""
        {create} FUNCTION limiar_moderation_guard() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          IF TG_OP = 'UPDATE' THEN
            IF NEW.nickname IS NULL AND to_jsonb(NEW) - 'nickname' = to_jsonb(OLD) - 'nickname' THEN RETURN NEW; END IF;
          ELSIF TG_OP = 'DELETE' THEN
            IF OLD.created_at < now() - interval '{hours} hours' THEN RETURN OLD; END IF;
          END IF;
          RAISE EXCEPTION 'social_moderation: o registro de decisoes nao se edita nem se apaga (%)', TG_OP USING ERRCODE = 'restrict_violation';
        END $$;
        """;

    public static string Up => Guard("CREATE", 4320) + """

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
    public static string Purge => SocialFunctions.Purge.Replace(ReportsPurge, ReportsPurge + DecisionsPurge);

    private const string DecisionsPurge = """

          DELETE FROM social_moderation WHERE id IN (
            SELECT m.id FROM social_moderation m LEFT JOIN users u ON u.id = m.subject
             WHERE m.created_at < now() - interval '4320 hours'
               AND NOT EXISTS (SELECT 1 FROM social_reports r WHERE r.id = m.report_id)
               AND NOT EXISTS (SELECT 1 FROM social_moderation d WHERE d.id = m.undoes)
               AND coalesce(greatest(u.social_suspended_until, u.nickname_locked_until), '-infinity') <= now()
             ORDER BY m.id LIMIT p_batch FOR UPDATE OF m SKIP LOCKED);
        """;

    private const string ReportsPurge =
        "SELECT id FROM social_reports WHERE created_at < now() - interval '4320 hours' ORDER BY created_at LIMIT p_batch FOR UPDATE SKIP LOCKED);";

    // ------------------------------------------------------------------ prazos do D-326 (03 §3.10.10)

    /// <summary>
    /// A decisão fica enquanto a suspensão durar e, no mínimo, 40 dias (960 h): 30 para contestar e 10 para responder. O caso (a
    /// denúncia e todas as linhas dela no registro) sai inteiro e numa transação só: denúncia decidida nunca reabre e decisão desfeita
    /// nunca volta a valer (MOD-16). Denúncia sem decisão em vigor fica, até os 180 dias.
    /// </summary>
    public static string DeadlinesUp => Guard("CREATE OR REPLACE", 960) + """

        CREATE VIEW social_moderation_expired AS
          SELECT m.report_id, m.subject FROM social_moderation m JOIN users u ON u.id = m.subject
           GROUP BY m.report_id, m.subject
          HAVING max(m.created_at) < now() - interval '960 hours'
             AND NOT bool_or(m.action = 'suspend_social' AND m.until > now() AND u.status <> 'deleted'
                             AND NOT EXISTS (SELECT 1 FROM social_moderation x WHERE x.undoes = m.id));

        CREATE FUNCTION limiar_purge_moderation(p_batch integer) RETURNS void
          LANGUAGE plpgsql SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE
          v_subjects uuid[];
          v_cases    uuid[];
          v_reports  uuid[];
        BEGIN
          -- A mesma trava de decidir, desfazer e excluir a conta: a linha dela. O que venceu é relido depois da trava.
          v_subjects := ARRAY(SELECT id FROM users WHERE id IN (SELECT subject FROM social_moderation_expired)
                               ORDER BY id LIMIT p_batch FOR NO KEY UPDATE SKIP LOCKED);
          v_cases := ARRAY(SELECT report_id FROM social_moderation_expired WHERE subject = ANY (v_subjects));
          -- Denúncia presa por outra transação: o caso inteiro espera a próxima limpeza.
          v_reports := ARRAY(SELECT id FROM social_reports WHERE id = ANY (v_cases) ORDER BY id FOR UPDATE SKIP LOCKED);
          v_cases := ARRAY(SELECT c FROM unnest(v_cases) c
                            WHERE c = ANY (v_reports) OR NOT EXISTS (SELECT 1 FROM social_reports r WHERE r.id = c));
          DELETE FROM social_reports WHERE id = ANY (v_cases) AND id IN (SELECT report_id FROM social_moderation_active);
          DELETE FROM social_moderation WHERE report_id = ANY (v_cases);
        END $$;
        REVOKE EXECUTE ON FUNCTION limiar_purge_moderation(integer) FROM PUBLIC;

        -- Apagar o nick não trava mais a escolha. A coluna fica, vazia, para a api anterior.
        UPDATE users SET nickname_locked_until = NULL, nickname_next_change_at = NULL WHERE nickname_locked_until IS NOT NULL;
        """;

    public const string ErasedNicknameUp = """
        CREATE FUNCTION public.limiar_nickname_was_erased(p_user uuid, p_nickname text) RETURNS boolean
          LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
          SELECT EXISTS (
            SELECT 1 FROM public.social_moderation_active m
             WHERE m.subject = p_user AND m.action = 'erase_nickname'
               AND lower(replace(m.nickname, '_', '') COLLATE "C") = lower(replace(p_nickname, '_', '') COLLATE "C")
          );
        $$;
        REVOKE EXECUTE ON FUNCTION public.limiar_nickname_was_erased(uuid, text) FROM PUBLIC;
        """;

    public static string DeadlinesPurge => RoomFunctions.Purge.Replace(DecisionsPurge, """

          PERFORM limiar_purge_moderation(p_batch);
        """);

    public static string DeadlinesDown => Guard("CREATE OR REPLACE", 4320) + """

        DROP FUNCTION public.limiar_nickname_was_erased(uuid, text);
        DROP FUNCTION limiar_purge_moderation(integer);
        DROP VIEW social_moderation_expired;
        -- A regra antiga exige prazo em todo nick apagado: já vencido, para não travar ninguém.
        ALTER TABLE social_moderation DISABLE TRIGGER social_moderation_append_only;
        UPDATE social_moderation SET until = created_at WHERE action = 'erase_nickname' AND until IS NULL;
        ALTER TABLE social_moderation ENABLE TRIGGER social_moderation_append_only;
        """;
}
